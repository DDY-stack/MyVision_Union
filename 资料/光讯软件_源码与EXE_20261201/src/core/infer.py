# -*- coding: utf-8 -*-
"""
infer.py —— 检测推理

输入：产线原图（任意分辨率，统一参考图配准裁剪）
流程：原图 -> 配准裁剪 -> PaDiM 打分 -> 阈值判定 -> 热力图定位 -> 可视化

输出（out_dir/）：
    <原名>_overlay.jpg   每张图的叠加可视化（原图+热力图+缺陷框+判定）
    results.json         全部判定结果（分数/阈值/缺陷坐标）
"""
import os
import json
import time

import numpy as np
import cv2

from .align import Board, imread_u, imwrite_u
from .config import load_config
from .localize import localize_heatmap
from .train import ASCII_WORK, _build_preprocessor


class InferenceModel:
    """加载好的推理模型：config + 版型 + PaDiM + 阈值"""

    def __init__(self, model_dir, log=None):
        import torch
        from anomalib.models import Padim
        from anomalib.engine import Engine

        self.model_dir = model_dir
        self.config = load_config(os.path.join(model_dir, "config.json"))
        with open(os.path.join(model_dir, "threshold.json"), encoding="utf-8") as f:
            self.threshold_info = json.load(f)
        self.threshold = self.threshold_info.get("threshold", 0.3)
        with open(os.path.join(model_dir, "train_meta.json"), encoding="utf-8") as f:
            self.meta = json.load(f)
        b = self.config.get("board")
        if not b:
            raise RuntimeError("模型 config 缺少配准参数 board，无法推理")
        self.board = Board(b["name"], self._resolve(b.get("reference_image")),
                           self._resolve(b.get("reference_json")),
                           b.get("roi_label", "detect"), b.get("inset", 33))

        padim_cfg = self.config["padim"]
        self.target_size = padim_cfg["target_size"]
        self.pre = _build_preprocessor(self.target_size)
        self.model = Padim(
            backbone=padim_cfg["backbone"], layers=padim_cfg["layers"],
            n_features=padim_cfg["n_features"], pre_processor=self.pre,
        )
        self.model.load_state_dict(torch.load(os.path.join(model_dir, "padim.pt"), map_location="cpu"))
        self.model.eval()
        accel = "gpu" if torch.cuda.is_available() else "cpu"
        self.engine = Engine(
            default_root_dir=os.path.join(model_dir, "engine_infer"), accelerator=accel, devices=1,
            logger=False, enable_progress_bar=False, max_epochs=1,
        )

    def _resolve(self, p):
        """相对路径（训练时打包进模型目录的 reference/xxx）→ 相对模型目录的绝对路径。
        绝对路径原样返回，兼容旧的、未打包的模型目录。"""
        if not p:
            return p
        if os.path.isabs(p):
            return p
        return os.path.join(self.model_dir, p)


def _heatmap_img(amap, H, W):
    """纯热力图（BGR，无叠加），供「单张推理」右窗可视化"""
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
    label = "%s  %s  score=%.3f  thr=%.3f" % (name, verdict, score, threshold)
    cv2.putText(ov, label, (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, color, 2, cv2.LINE_AA)
    return ov


def infer_images(image_paths, model, out_dir, log=None, min_inliers=12):
    """对一组原图推理。返回 (results, skipped)。
    results: list[dict]，含 file/board/score/threshold/verdict/defects/error_px/overlay
    skipped: list[(name, 原因)]
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    os.makedirs(out_dir, exist_ok=True)
    ascii_dir = os.path.join(ASCII_WORK, "infer_%d" % int(time.time() * 1000))
    os.makedirs(ascii_dir, exist_ok=True)

    # 1. 配准裁剪（统一参考图，不分版型）
    board = model.board
    matched, skipped = [], []
    for idx, p in enumerate(image_paths):
        name = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            skipped.append((name, "读图失败"))
            continue
        crop, q = board.align(img)
        if crop is None or q["inliers"] < min_inliers:
            skipped.append((name, "配准失败(inliers=%d)" % q["inliers"]))
            continue
        ascii_stem = "img_%05d" % idx  # 唯一序号，避免原图重名（如不同目录下的 TIA1.bmp）
        ap = os.path.join(ascii_dir, ascii_stem + ".png")
        imwrite_u(ap, crop)
        matched.append({"name": name, "orig": p, "board": board, "crop": crop,
                        "quality": q, "ascii_stem": ascii_stem})
        _log("  配准 %s [%s] err=%.2fpx" % (name, board.name, q["error_px"]))

    if not matched:
        _log("没有可推理的图（共 %d 张被跳过）" % len(skipped))
        return [], skipped

    # 2. PaDiM 推理
    _log("推理 %d 张..." % len(matched))
    from anomalib.data import Folder
    data = Folder(
        name="infer", normal_dir=ascii_dir, abnormal_dir=ascii_dir, normal_test_dir=ascii_dir,
        train_batch_size=1, eval_batch_size=1, num_workers=0,
        test_split_mode="from_dir", val_split_mode="none", seed=42,
    )
    preds = model.engine.predict(model=model.model, datamodule=data, return_predictions=True)
    pred_by_stem = {}
    for pr in preds:
        stem = os.path.splitext(os.path.basename(pr.image_path[0]))[0]
        score = float(pr.pred_score[0].flatten()[0].item())
        amap = np.asarray(pr.anomaly_map.detach().cpu()).squeeze().astype("float32")
        pred_by_stem[stem] = (score, amap)

    # 3. 判定 + 定位 + 可视化
    results = []
    for m in matched:
        if m["ascii_stem"] not in pred_by_stem:
            skipped.append((m["name"], "推理无结果"))
            continue
        score, amap = pred_by_stem[m["ascii_stem"]]
        verdict = "NG" if score >= model.threshold else "OK"
        H, W = m["crop"].shape[:2]
        defects = localize_heatmap(amap, (H, W)) if verdict == "NG" else []
        # 分开存三张：裁剪原图 / 纯热力图 / 叠加图（供 UI 可视化 + 批量结果）
        crop_path = os.path.join(out_dir, m["name"] + "_crop.png")
        heat_path = os.path.join(out_dir, m["name"] + "_heatmap.jpg")
        imwrite_u(crop_path, m["crop"])
        imwrite_u(heat_path, _heatmap_img(amap, H, W))
        ov = _overlay(m["crop"], amap, defects, m["name"], score, model.threshold, verdict)
        ov_path = os.path.join(out_dir, m["name"] + "_overlay.jpg")
        imwrite_u(ov_path, ov)
        res = {
            "file": m["name"], "board": m["board"].name, "score": round(score, 4),
            "threshold": model.threshold, "verdict": verdict,
            "defects": defects, "error_px": m["quality"]["error_px"],
            "crop_path": crop_path, "heat_path": heat_path, "overlay": ov_path,
        }
        results.append(res)
        _log("  %s [%s] score=%.4f -> %s 缺陷%d个" % (m["name"], m["board"].name, score, verdict, len(defects)))

    results.sort(key=lambda r: -r["score"])
    with open(os.path.join(out_dir, "results.json"), "w", encoding="utf-8") as f:
        json.dump({"threshold": model.threshold, "results": results, "skipped": skipped},
                  f, ensure_ascii=False, indent=2)
    _log("完成：判 NG %d 张，OK %d 张，跳过 %d 张 -> %s" % (
        sum(1 for r in results if r["verdict"] == "NG"),
        sum(1 for r in results if r["verdict"] == "OK"),
        len(skipped), os.path.join(out_dir, "results.json")))
    return results, skipped
