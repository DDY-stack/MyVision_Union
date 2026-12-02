# -*- coding: utf-8 -*-
"""
train.py —— PaDiM 模型训练 + 阈值标定

输入：B 文件夹（配准裁剪后的标准图，OK/NG）+ config
输出：模型目录 model_dir/
      ├── padim.pt         （PaDiM 模型权重）
      ├── threshold.json   （标定出的阈值 + 分数分布）
      └── config.json      （完整 config，推理时复用配准参数）

说明：
- PaDiM 不是迭代训练（一次前向建正常流形），无 epoch 概念。
- anomalib 拒中文路径，训练数据先复制到 ASCII 工作目录。
"""
import os
import json
import time
import copy
import shutil
import tempfile

import numpy as np

from .align import imread_u, imwrite_u


def _ascii_work_root():
    """找一个纯 ASCII、可写的临时工作根目录（anomalib 拒绝中文路径）。

    优先用系统临时目录；若用户名含中文导致 temp 路径非 ASCII，
    回退到各盘符根目录。打包发到现场后无需改任何路径。
    """
    cand = tempfile.gettempdir()
    try:
        cand.encode("ascii")
        return cand
    except UnicodeEncodeError:
        pass
    for d in ("C:/", "D:/", "E:/", "F:/"):
        if os.path.isdir(d):
            return d
    return os.path.abspath("/")


ASCII_WORK = os.path.join(_ascii_work_root(), "guangxun_work")


def _build_preprocessor(target_size):
    import torch
    from anomalib.pre_processing import PreProcessor
    from torchvision.transforms.v2 import Compose, Resize, Normalize
    H, W = target_size
    return PreProcessor(transform=Compose([
        Resize((H, W), antialias=True),
        Normalize(mean=[0.485, 0.456, 0.406], std=[0.229, 0.224, 0.225]),
    ]))


def _copy_to_ascii(b_folder, work_dir):
    """把 B/OK、NG 复制到 ASCII 工作目录，返回 (ok_dir, ng_dir)。

    容错：如果用户把「数据集文件夹」多填了一层（直接填了 OK 目录），
    自动识别其父目录，避免 OK\\OK 之类报错。
    """
    b_folder = os.path.abspath(b_folder)
    # 若用户填的是 OK/NG 目录本身，回退到父目录
    if os.path.basename(b_folder).upper() in ("OK", "NG"):
        b_folder = os.path.dirname(b_folder)
    src_ok = os.path.join(b_folder, "OK")
    src_ng = os.path.join(b_folder, "NG")
    if not os.path.isdir(src_ok):
        raise RuntimeError(
            "数据集文件夹下找不到「OK」正常集子目录：%s\n"
            "请填配准裁剪输出的 B 文件夹（它下面应有 OK/ 和 NG/ 两个子目录），"
            "而不是 OK 或 NG 本身。" % b_folder)
    ok_dir = os.path.join(work_dir, "OK")
    ng_dir = os.path.join(work_dir, "NG")
    shutil.copytree(src_ok, ok_dir, dirs_exist_ok=True)
    if os.path.isdir(src_ng):
        shutil.copytree(src_ng, ng_dir, dirs_exist_ok=True)
    else:
        os.makedirs(ng_dir, exist_ok=True)
    return ok_dir, ng_dir


def _bundle_board(config, model_dir):
    """把配准参数（参考图 + 标注 json）复制进模型目录，并把 config 里 board 的
    两个路径改成相对路径（reference/xxx），让模型目录「整包可拷走、换机器可推理」。

    返回深拷贝后的新 config，不污染调用方。board 缺失或文件不存在时原样返回。
    """
    cfg = copy.deepcopy(config)
    board = cfg.get("board")
    if not board:
        return cfg
    ref_dir = os.path.join(model_dir, "reference")
    os.makedirs(ref_dir, exist_ok=True)
    for key in ("reference_image", "reference_json"):
        src = board.get(key)
        if not src or not os.path.isfile(src):
            continue
        dst = os.path.join(ref_dir, os.path.basename(src))
        shutil.copy2(src, dst)
        board[key] = "reference/" + os.path.basename(src)
    return cfg


def train_padim(b_folder, config, model_dir, log=None):
    """训练 PaDiM 并标定阈值。log: 可选回调 log(msg)。
    返回 model_dir；失败抛异常。"""
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    _log("正在加载训练库（torch/anomalib），首次加载约 10~30 秒，请稍候…")
    import torch
    from anomalib.data import Folder
    from anomalib.models import Padim
    from anomalib.engine import Engine
    from sklearn.metrics import roc_auc_score

    padim_cfg = config["padim"]
    target_size = padim_cfg["target_size"]
    detect_cfg = config["detect"]

    # 1. 数据复制到 ASCII
    work_dir = os.path.join(ASCII_WORK, "train_%d" % int(time.time()))
    os.makedirs(work_dir, exist_ok=True)
    ok_dir, ng_dir = _copy_to_ascii(b_folder, work_dir)
    n_ok = len([f for f in os.listdir(ok_dir) if f.lower().endswith((".png", ".bmp", ".jpg"))])
    n_ng = len([f for f in os.listdir(ng_dir) if f.lower().endswith((".png", ".bmp", ".jpg"))])
    _log("数据集：OK=%d NG=%d" % (n_ok, n_ng))
    if n_ok == 0:
        raise RuntimeError("正常集为空，无法训练")

    # 2. 建 datamodule + 模型
    _log("输入尺寸 %dx%d，backbone=%s" % (target_size[1], target_size[0], padim_cfg["backbone"]))
    pre = _build_preprocessor(target_size)
    data = Folder(
        name="tia", normal_dir=ok_dir, abnormal_dir=ng_dir, normal_test_dir=ok_dir,
        train_batch_size=1, eval_batch_size=1, num_workers=0, normal_split_ratio=0.2,
        test_split_mode="from_dir", val_split_mode="from_train", seed=42,
    )
    model = Padim(
        backbone=padim_cfg["backbone"], layers=padim_cfg["layers"],
        n_features=padim_cfg["n_features"], pre_processor=pre,
    )
    accel = "gpu" if torch.cuda.is_available() else "cpu"
    engine = Engine(
        default_root_dir=os.path.join(work_dir, "engine"), accelerator=accel, devices=1,
        logger=False, enable_progress_bar=False, max_epochs=1,
    )

    # 3. 训练
    _log("开始训练（%s）..." % accel)
    t0 = time.time()
    engine.fit(model=model, datamodule=data)
    _log("训练完成，耗时 %.1fs" % (time.time() - t0))

    # 4. 推理收集分数，标定阈值
    _log("标定阈值...")
    preds = engine.predict(model=model, datamodule=data, return_predictions=True)
    ok_scores, ng_scores = [], []
    for p in preds:
        label = int(bool(p.gt_label[0].item()))
        score = float(p.pred_score[0].flatten()[0].item())
        (ng_scores if label == 1 else ok_scores).append(score)

    threshold_info = {"n_ok": len(ok_scores), "n_ng": len(ng_scores)}
    if ok_scores:
        threshold_info["ok_max"] = round(max(ok_scores), 4)
        threshold_info["ok_mean"] = round(float(np.mean(ok_scores)), 4)
    if ng_scores:
        threshold_info["ng_min"] = round(min(ng_scores), 4)
        threshold_info["ng_mean"] = round(float(np.mean(ng_scores)), 4)

    if ok_scores and ng_scores:
        ok_max, ng_min = max(ok_scores), min(ng_scores)
        threshold = ok_max + detect_cfg.get("threshold_ratio", 0.3) * (ng_min - ok_max)
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["auto"] = True
        _log("OK最高=%.4f NG最低=%.4f -> 阈值=%.4f" % (ok_max, ng_min, threshold))
        # AUROC（参考）：分数全 0 / 含 NaN 时 AUROC 无定义，跳过并警告
        y = np.array([0] * len(ok_scores) + [1] * len(ng_scores))
        s = np.array(ok_scores + ng_scores, dtype=float)
        if len(set(y)) > 1 and np.isfinite(s).all() and s.max() > s.min():
            try:
                threshold_info["auroc"] = round(float(roc_auc_score(y, s)), 4)
            except ValueError:
                threshold_info["auroc"] = None
                _log("警告：AUROC 无法计算（分数分布退化），跳过")
        else:
            threshold_info["auroc"] = None
            _log("警告：所有分数相同/含 NaN，AUROC 无定义，跳过（通常因 OK/NG 数据乱分配或过少）")
    else:
        # 没有 NG：阈值不可靠，用 OK 99 分位兜底并警告
        threshold = float(np.percentile(ok_scores, 99)) * 1.2 if ok_scores else detect_cfg["threshold"]
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["auto"] = False
        threshold_info["warning"] = "无 NG 集，阈值由 OK 99分位兜底，不可靠，建议补充 NG 后重新训练"
        _log("警告：无 NG 集，阈值不可靠，建议补充 NG")

    # 5. 保存模型目录
    os.makedirs(model_dir, exist_ok=True)
    torch.save(model.state_dict(), os.path.join(model_dir, "padim.pt"))
    with open(os.path.join(model_dir, "threshold.json"), "w", encoding="utf-8") as f:
        json.dump(threshold_info, f, ensure_ascii=False, indent=2)
    # 打包配准参数（参考图 + 标注 json）进模型目录，config 里改用相对路径
    cfg_out = _bundle_board(config, model_dir)
    with open(os.path.join(model_dir, "config.json"), "w", encoding="utf-8") as f:
        json.dump(cfg_out, f, ensure_ascii=False, indent=2)
    # 记录训练信息
    meta = {
        "b_folder": b_folder, "n_ok": n_ok, "n_ng": n_ng,
        "target_size": target_size, "trained_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    with open(os.path.join(model_dir, "train_meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)

    _log("模型已保存 -> %s" % model_dir)
    return model_dir
