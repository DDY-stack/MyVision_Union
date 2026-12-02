# -*- coding: utf-8 -*-
"""
geliqi.py —— GELIQI（隔离器）检测：PatchCore 无监督，无需配准裁剪

与 TIA/GUIGUANG 的 PaDiM 不同，GELIQI 直接读原图训练/推理：
- 训练：选 OK/NG 上级文件夹，固定输入 256×256（与验证软件一致），epoch 固定 1，
  OK 集全量训练（PatchCore 是 memory-bank 方法，全量 coreset 更完整、分离度更好），
  训练后自动标定阈值。
- 推理：加载模型 -> 单张/批量打分 -> 阈值判定 -> 热力图定位。

分数口径：直接用 PatchCore 的 raw anomaly score（最近邻距离加权），
阈值用 OK/NG 的 raw 分数做 F1 最优标定。**不依赖 anomalib 的 min-max 归一化**，
因为它需要验证集拟合 min/max，数据量小时极不稳定（曾导致全判 NG）。

模型目录结构：
    model_dir/
      patchcore.pt     （PatchCore 权重，含 coreset memory bank）
      threshold.json   （标定阈值 + raw 分数分布）
      config.json      （完整 config，推理复用 backbone/target_size）
      train_meta.json  （训练元信息）
"""
import os
import json
import time

import numpy as np
import cv2

from .align import imread_u, imwrite_u
from .config import load_config
from .localize import localize_heatmap
from .train import ASCII_WORK, _build_preprocessor


IMG_EXTS = (".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff")


class StoppedError(Exception):
    """训练被用户停止"""


def _scan_images(folder):
    out = []
    if not os.path.isdir(folder):
        return out
    for f in os.listdir(folder):
        if f.lower().endswith(IMG_EXTS):
            out.append(os.path.join(folder, f))
    return sorted(out)


def _check_stop(stop_event):
    if stop_event is not None and stop_event.is_set():
        raise StoppedError("训练已停止")


def _copy_as_png(files, dst_dir, stem_prefix):
    """把一组图片转存成 png 到 ASCII 目录（anomalib 拒中文路径，统一 png）"""
    os.makedirs(dst_dir, exist_ok=True)
    n = 0
    for i, p in enumerate(files):
        img = imread_u(p)
        if img is None:
            continue
        imwrite_u(os.path.join(dst_dir, "%s_%04d.png" % (stem_prefix, i)), img)
        n += 1
    return n


def _f1_threshold(ok_scores, ng_scores):
    """在 raw 分数上扫描 F1 最优阈值（score >= thr 判 NG）。

    返回 (threshold, best_f1)。候选阈值取相邻分数的中点，避免过拟合到样本点。
    """
    all_s = sorted(ok_scores + ng_scores)
    if not all_s:
        return 0.5, 0.0
    candidates = [(all_s[0] - 1e-6), (all_s[-1] + 1e-6)]
    for i in range(len(all_s) - 1):
        candidates.append((all_s[i] + all_s[i + 1]) / 2.0)

    best_thr, best_f1 = candidates[0], -1.0
    for thr in candidates:
        tp = sum(1 for s in ng_scores if s >= thr)
        fn = len(ng_scores) - tp
        fp = sum(1 for s in ok_scores if s >= thr)
        tn = len(ok_scores) - fp
        prec = tp / (tp + fp) if (tp + fp) else 0.0
        rec = tp / (tp + fn) if (tp + fn) else 0.0
        f1 = 2 * prec * rec / (prec + rec) if (prec + rec) else 0.0
        if f1 > best_f1:
            best_f1, best_thr = f1, thr
    return best_thr, best_f1


def _raw_scores(model, engine, ascii_dir, log):
    """用「关闭归一化」的 post_processor 对 ascii_dir 里的图推理，返回 (stem -> raw score)。

    因为模型 post_processor 默认会做 min-max 归一化，这里临时换成 raw 版。
    """
    from anomalib.post_processing import PostProcessor
    from anomalib.data import PredictDataset

    saved_pp = model.post_processor
    model.post_processor = PostProcessor(enable_normalization=False, enable_thresholding=False)
    try:
        ds = PredictDataset(path=ascii_dir, image_size=(256, 256))
        preds = engine.predict(model=model, dataset=ds, return_predictions=True)
    finally:
        model.post_processor = saved_pp

    scores = {}
    for pr in preds:
        stem = os.path.splitext(os.path.basename(pr.image_path[0]))[0]
        scores[stem] = float(np.asarray(pr.pred_score).ravel()[0])
    return scores


def train_patchcore(data_folder, model_dir, cfg, log=None, stop_event=None, module_key="geliqi"):
    """训练 PatchCore 并标定阈值。

    cfg 为板块配置分片 {"patchcore": {...}, "detect": {...}}。
    module_key 是板块名（"geliqi" / "toujing"），决定模型 config.json 里存哪个
    分片键；引擎本身与板块无关，仅「数据」不同，故可被多个板块共享复用。
    返回 model_dir；失败/停止抛异常。
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    ok_src = os.path.join(data_folder, "OK")
    ng_src = os.path.join(data_folder, "NG")
    if not os.path.isdir(ok_src):
        raise RuntimeError("数据集文件夹下找不到「OK」子目录：%s" % data_folder)

    ok_files = _scan_images(ok_src)
    ng_files = _scan_images(ng_src)
    _log("数据集：OK=%d NG=%d" % (len(ok_files), len(ng_files)))
    if not ok_files:
        raise RuntimeError("OK 集为空，无法训练")
    _check_stop(stop_event)

    target_size = cfg["patchcore"].get("target_size", [256, 256])
    H, W = target_size
    _log("输入尺寸 %d×%d（固定，与验证一致）" % (W, H))

    # 全量训练：PatchCore 是 memory-bank 方法，训练集越大 coreset 越完整。
    # 实测 OK 18 张时若切成 90%（16 张）训练，会因缺失关键样本导致部分 OK
    # 分数飙升（30→56），分离度反而变差；全量训练与验证软件（develop-proj）一致。
    ok_train = list(ok_files)

    # 复制到 ASCII 工作目录
    work_dir = os.path.join(ASCII_WORK, "gel_train_%d" % int(time.time() * 1000))
    ok_train_dir = os.path.join(work_dir, "OK")
    ng_dir = os.path.join(work_dir, "NG")
    n_ok_train = _copy_as_png(ok_train, ok_train_dir, "ok")
    n_ng = _copy_as_png(ng_files, ng_dir, "ng")
    _log("训练 OK %d 张，NG %d 张（全量，与验证软件一致）" % (n_ok_train, n_ng))
    _check_stop(stop_event)

    _log("加载训练库（torch/anomalib），首次约 10~30 秒…")
    import torch
    from anomalib.data import Folder
    from anomalib.models import Patchcore
    from anomalib.engine import Engine

    pc_cfg = cfg["patchcore"]
    detect_cfg = cfg["detect"]

    pre = _build_preprocessor(target_size)
    # NG=0（纯 OK 训练）时的关键处理：
    #   anomalib 的 make_folder_dataset 只要传了 abnormal_dir（哪怕目录是空的），就会对它
    #   调 _prepare_files_labels，而它在 0 张图时直接 raise "Found 0 ... ABNORMAL images"。
    #   所以 NG=0 时 abnormal_dir 必须传 None 绕开空目录检查。
    #   传 None 后 test 集为空，若 test_split_mode 仍是 "from_dir"，_create_test_split 会因
    #   test 无 normal 而从训练集抽走一半样本当测试，破坏「OK 全量训练」的 coreset，故改成
    #   "none"（test/val 均为空集，不参与阈值；阈值下面用 raw 分数自标定，不依赖它）。
    # val_split_mode="same_as_test"：val=test 深拷贝，避免 label_aware 单样本除零。
    has_ng = n_ng > 0
    data = Folder(
        name="geliqi", normal_dir=ok_train_dir,
        abnormal_dir=(ng_dir if has_ng else None),
        train_batch_size=8, eval_batch_size=8, num_workers=0,
        test_split_mode=("from_dir" if has_ng else "none"),
        val_split_mode="same_as_test", seed=42,
    )
    model = Patchcore(
        backbone=pc_cfg.get("backbone", "wide_resnet50_2"),
        layers=pc_cfg.get("layers", ["layer2", "layer3"]),
        coreset_sampling_ratio=pc_cfg.get("coreset_sampling_ratio", 0.1),
        num_neighbors=pc_cfg.get("num_neighbors", 9),
        pre_processor=pre,
    )
    accel = "gpu" if torch.cuda.is_available() else "cpu"
    engine = Engine(
        default_root_dir=os.path.join(work_dir, "engine"), accelerator=accel, devices=1,
        logger=False, enable_progress_bar=False, max_epochs=1,
    )

    _log("开始训练（%s，epoch 固定 1）..." % accel)
    t0 = time.time()
    engine.fit(model=model, datamodule=data)
    _log("训练完成，耗时 %.1fs" % (time.time() - t0))
    _check_stop(stop_event)

    # ---- 阈值标定（raw 分数 + F1 最优）----
    _log("标定阈值（raw 分数 + F1 最优）...")
    ok_scores = _raw_scores(model, engine, ok_train_dir, _log)
    # NG 为空时跳过对空目录的推理（PredictDataset 会读不到图，也省一次空跑）
    ng_scores = _raw_scores(model, engine, ng_dir, _log) if ng_files else {}
    ok_list = sorted(ok_scores.values())
    ng_list = sorted(ng_scores.values())

    threshold_info = {"n_ok": len(ok_list), "n_ng": len(ng_list)}
    if ok_list:
        threshold_info["ok_min"] = round(ok_list[0], 4)
        threshold_info["ok_max"] = round(ok_list[-1], 4)
        threshold_info["ok_mean"] = round(float(np.mean(ok_list)), 4)
    if ng_list:
        threshold_info["ng_min"] = round(ng_list[0], 4)
        threshold_info["ng_max"] = round(ng_list[-1], 4)
        threshold_info["ng_mean"] = round(float(np.mean(ng_list)), 4)

    if ok_list and ng_list:
        threshold, best_f1 = _f1_threshold(ok_list, ng_list)
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["f1"] = round(best_f1, 4)
        threshold_info["auto"] = True
        # AUROC 参考
        from sklearn.metrics import roc_auc_score
        y = np.array([0] * len(ok_list) + [1] * len(ng_list))
        s = np.array(ok_list + ng_list, dtype=float)
        threshold_info["auroc"] = round(float(roc_auc_score(y, s)), 4) if len(set(y)) > 1 else None
        _log("OK raw: min=%.2f max=%.2f | NG raw: min=%.2f max=%.2f -> 阈值=%.2f (F1=%.3f, AUROC=%.3f)" % (
            ok_list[0], ok_list[-1], ng_list[0], ng_list[-1], threshold, best_f1,
            threshold_info["auroc"] or 0.0))
    elif ng_list:
        # 无 OK（异常情况）：阈值取 NG 最低分（对齐验证软件「无 normal 时取异常最低分」）
        threshold = ng_list[0]
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["auto"] = False
        threshold_info["warning"] = "无 OK 训练分数，阈值取 NG 最低分，不可靠"
        _log("警告：无 OK 分数，阈值取 NG 最低分 %.2f" % threshold)
    elif ok_list:
        # 只有 OK、没有 NG：阈值不可靠，用 OK 99 分位 × 1.2 兜底（与 TIA/PaDiM 一致）
        threshold = float(np.percentile(ok_list, 99)) * 1.2
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["auto"] = False
        threshold_info["warning"] = "无 NG 集，阈值由 OK 99分位×1.2 兜底，不可靠，建议补充 NG 后重新训练"
        _log("警告：无 NG 集，阈值由 OK 99分位兜底 %.2f，建议补充 NG" % threshold)
    else:
        threshold = float(detect_cfg.get("threshold", 0.5))
        threshold_info["threshold"] = round(threshold, 4)
        threshold_info["auto"] = False
        threshold_info["warning"] = "无任何分数，用默认阈值，不可靠"
        _log("警告：无任何分数，阈值不可靠")
    _check_stop(stop_event)

    # ---- 保存模型目录 ----
    os.makedirs(model_dir, exist_ok=True)
    torch.save(model.state_dict(), os.path.join(model_dir, "patchcore.pt"))

    full_cfg = {
        "version": "2.0",
        "active_module": module_key,
        module_key: {
            # 保留分片里的额外键（如 PD 的 register 配准参数），推理端据此现场配准裁剪
            **cfg,
            "patchcore": dict(pc_cfg, target_size=target_size),
            "detect": dict(detect_cfg, threshold=threshold_info["threshold"]),
        },
    }
    with open(os.path.join(model_dir, "config.json"), "w", encoding="utf-8") as f:
        json.dump(full_cfg, f, ensure_ascii=False, indent=2)
    with open(os.path.join(model_dir, "threshold.json"), "w", encoding="utf-8") as f:
        json.dump(threshold_info, f, ensure_ascii=False, indent=2)
    meta = {
        "data_folder": data_folder, "n_ok": len(ok_files), "n_ng": len(ng_files),
        "target_size": target_size, "trained_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    with open(os.path.join(model_dir, "train_meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)

    _log("模型已保存 -> %s" % model_dir)
    return model_dir


class GeliqiModel:
    """加载好的 PatchCore 推理模型：config + PatchCore + raw 阈值。

    板块无关：module_key 决定从 config.json 读哪个板块分片（geliqi/toujing），
    引擎完全一致，故 TOUJING 等板块可直接复用。
    """

    def __init__(self, model_dir, log=None, module_key="geliqi"):
        import torch
        from anomalib.models import Patchcore
        from anomalib.engine import Engine
        from anomalib.post_processing import PostProcessor

        self.model_dir = model_dir
        self.module_key = module_key
        self.config = load_config(os.path.join(model_dir, "config.json"))
        with open(os.path.join(model_dir, "threshold.json"), encoding="utf-8") as f:
            self.threshold_info = json.load(f)
        self.threshold = self.threshold_info.get("threshold", 0.5)

        gcfg = self.config[module_key]
        pc_cfg = gcfg["patchcore"]
        self.target_size = pc_cfg["target_size"]
        self.pre = _build_preprocessor(self.target_size)
        self.model = Patchcore(
            backbone=pc_cfg.get("backbone", "wide_resnet50_2"),
            layers=pc_cfg.get("layers", ["layer2", "layer3"]),
            coreset_sampling_ratio=pc_cfg.get("coreset_sampling_ratio", 0.1),
            num_neighbors=pc_cfg.get("num_neighbors", 9),
            pre_processor=self.pre,
        )
        self.model.load_state_dict(torch.load(os.path.join(model_dir, "patchcore.pt"), map_location="cpu"))
        self.model.eval()
        # 推理统一用 raw score 判定，关闭 anomalib 的 min-max 归一化
        self.model.post_processor = PostProcessor(enable_normalization=False, enable_thresholding=False)
        accel = "gpu" if torch.cuda.is_available() else "cpu"
        self.engine = Engine(
            default_root_dir=os.path.join(model_dir, "engine_infer"), accelerator=accel, devices=1,
            logger=False, enable_progress_bar=False, max_epochs=1,
        )


def _heatmap_img(amap, H, W):
    """纯热力图（BGR），供单张推理可视化"""
    hm = cv2.resize(amap, (W, H), interpolation=cv2.INTER_LINEAR)
    lo, hi = np.percentile(hm, [5, 99.5])
    norm = np.clip((hm - lo) / (hi - lo + 1e-8), 0, 1)
    return cv2.applyColorMap((norm * 255).astype(np.uint8), cv2.COLORMAP_JET)


def _overlay(crop, amap, defects, name, score, threshold, verdict):
    """生成叠加可视化图（BGR）"""
    H, W = crop.shape[:2]
    cmap = _heatmap_img(amap, H, W)
    ov = cv2.addWeighted(crop, 0.55, cmap, 0.45, 0)
    color = (0, 0, 255) if verdict == "NG" else (0, 255, 0)
    for d in defects:
        cv2.circle(ov, (d["x"], d["y"]), 8, color, 2)
        cv2.putText(ov, "%.2f" % d["peak"], (d["x"] - 14, d["y"] - 10),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.5, color, 1, cv2.LINE_AA)
    label = "%s  %s  score=%.2f  thr=%.2f" % (name, verdict, score, threshold)
    cv2.putText(ov, label, (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, color, 2, cv2.LINE_AA)
    return ov


def infer_geliqi(image_paths, model, out_dir, log=None):
    """对一组原图推理（无需配准）。返回 (results, skipped)。"""
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    os.makedirs(out_dir, exist_ok=True)
    H, W = model.target_size
    ascii_dir = os.path.join(ASCII_WORK, "gel_infer_%d" % int(time.time() * 1000))
    os.makedirs(ascii_dir, exist_ok=True)

    # 读原图（保留原尺寸），打分由 pre_processor 统一 resize 到 256，与标定口径一致
    items = []
    for idx, p in enumerate(image_paths):
        name = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            _log("  读图失败: %s" % name)
            continue
        ascii_stem = "img_%05d" % idx
        imwrite_u(os.path.join(ascii_dir, ascii_stem + ".png"), img)
        items.append({"name": name, "orig": p, "img": img, "ascii_stem": ascii_stem})

    if not items:
        _log("没有可推理的图")
        return [], []

    _log("推理 %d 张..." % len(items))
    from anomalib.data import PredictDataset
    ds = PredictDataset(path=ascii_dir, image_size=(H, W))
    preds = model.engine.predict(model=model.model, dataset=ds, return_predictions=True)
    pred_by_stem = {}
    for pr in preds:
        stem = os.path.splitext(os.path.basename(pr.image_path[0]))[0]
        score = float(np.asarray(pr.pred_score).ravel()[0])
        amap = np.asarray(pr.anomaly_map.detach().cpu()).squeeze().astype("float32")
        pred_by_stem[stem] = (score, amap)

    results = []
    skipped = []
    for m in items:
        if m["ascii_stem"] not in pred_by_stem:
            skipped.append((m["name"], "推理无结果"))
            continue
        score, amap = pred_by_stem[m["ascii_stem"]]
        verdict = "NG" if score >= model.threshold else "OK"
        img = m["img"]
        oh, ow = img.shape[:2]
        # 热力图/缺陷都在原图坐标系：256×256 的 amap 放大回原图
        amap_full = cv2.resize(amap, (ow, oh), interpolation=cv2.INTER_LINEAR)
        defects = localize_heatmap(amap_full, (oh, ow)) if verdict == "NG" else []
        crop_path = os.path.join(out_dir, m["name"] + "_crop.png")
        heat_path = os.path.join(out_dir, m["name"] + "_heatmap.jpg")
        imwrite_u(crop_path, img)
        imwrite_u(heat_path, _heatmap_img(amap_full, oh, ow))
        ov = _overlay(img, amap_full, defects, m["name"], score, model.threshold, verdict)
        ov_path = os.path.join(out_dir, m["name"] + "_overlay.jpg")
        imwrite_u(ov_path, ov)
        res = {
            "file": m["name"], "score": round(score, 4), "threshold": model.threshold,
            "verdict": verdict, "defects": defects,
            "crop_path": crop_path, "heat_path": heat_path, "overlay": ov_path,
        }
        results.append(res)
        _log("  %s score=%.2f -> %s 缺陷%d个" % (m["name"], score, verdict, len(defects)))

    results.sort(key=lambda r: -r["score"])
    with open(os.path.join(out_dir, "results.json"), "w", encoding="utf-8") as f:
        json.dump({"threshold": model.threshold, "results": results, "skipped": skipped},
                  f, ensure_ascii=False, indent=2)
    _log("完成：判 NG %d 张，OK %d 张 -> %s" % (
        sum(1 for r in results if r["verdict"] == "NG"),
        sum(1 for r in results if r["verdict"] == "OK"),
        os.path.join(out_dir, "results.json")))
    return results, skipped
