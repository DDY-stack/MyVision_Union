# -*- coding: utf-8 -*-
"""
cocjiban.py —— COCJIBAN（极板）检测模块：薄封装，复用 GELIQI 的 PatchCore 引擎

与 PD 结构完全同构，唯一区别是「配准怎么裁」：
    - PD：jianjie 条带 matchTemplate 平移配准 -> 4 奶嘴框映射裁剪。
    - COCJIBAN：霍夫摆正 -> 长矩形定位 -> 检测区 offset + NCC 精修 -> 2 芯片块裁剪。

数据流（与 PD 一致）：
    配准参数（数据准备）：原图 --摆正+长矩形+精修--> 2 芯片块（落盘 OK/NG）
    训练：芯片块（OK/NG）--train_patchcore--> 模型目录
    推理：原图 --配准裁剪 2 芯片块--> 引擎打分 2 次 --> 原图级汇总（任一 NG -> 原图 NG）

引擎从头到尾只见「芯片块单图」，故 PatchCore 引擎一行不改，只多一层
「原图 -> 2 芯片 -> 汇总」的 COCJIBAN 专属薄壳。
"""
import os
import json
import time
import copy
import shutil

import numpy as np
import cv2

from .geliqi import train_patchcore, GeliqiModel, StoppedError
from .cocjiban_register import CocjibanRegister
from .align import imread_u, imwrite_u
from .train import ASCII_WORK


__all__ = ["train_cocjiban", "infer_cocjiban", "GeliqiModel", "StoppedError"]


def _bundle_register(cfg, model_dir):
    """把配准参数里的参考图复制进模型目录 reference/，并把 register 的
    reference_image 改成相对路径（reference/xxx），让模型目录整包可拷走、换机器可推理。
    """
    cfg = copy.deepcopy(cfg)
    reg = cfg.get("register")
    if not reg:
        return cfg
    src = reg.get("reference_image")
    if not src or not os.path.isfile(src):
        return cfg
    ref_dir = os.path.join(model_dir, "reference")
    os.makedirs(ref_dir, exist_ok=True)
    dst = os.path.join(ref_dir, os.path.basename(src))
    shutil.copy2(src, dst)
    reg["reference_image"] = "reference/" + os.path.basename(src)
    return cfg


def train_cocjiban(data_folder, model_dir, cfg, log=None, stop_event=None):
    """COCJIBAN 训练：复用 PatchCore 引擎，训练前把配准参数（参考图）打包进模型目录。
    """
    cfg = _bundle_register(cfg, model_dir)
    return train_patchcore(data_folder, model_dir, cfg, log=log,
                           stop_event=stop_event, module_key="cocjiban")


def _overlay_image(rectified, boxes_rect, box_scores, box_verdicts,
                   img_score, threshold, verdict, name):
    """摆正后图叠加图：在摆正图上画 2 个芯片框 + 每块分数/判定 + 整图判定。"""
    ov = rectified.copy()
    for i, (bx0, by0, bx1, by1) in enumerate(boxes_rect):
        s = box_scores[i]
        v = box_verdicts[i]
        color = (0, 0, 255) if v == "NG" else (0, 255, 0)
        cv2.rectangle(ov, (bx0, by0), (bx1, by1), color, 2)
        cv2.putText(ov, "#%d %.2f %s" % (i + 1, s if s is not None else -1.0, v),
                    (bx0, by0 - 6), cv2.FONT_HERSHEY_SIMPLEX, 0.5, color, 1, cv2.LINE_AA)
    color = (0, 0, 255) if verdict == "NG" else (0, 255, 0)
    cv2.putText(ov, "%s  %s  score=%.2f  thr=%.2f" % (name, verdict, img_score, threshold),
                (8, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.7, color, 2, cv2.LINE_AA)
    return ov


def _chips_montage(crops, scores, verdicts, tile_h=236):
    """2 个芯片块上下拼成一张，供单张推理右窗显示。"""
    tiles = []
    for i, crop in enumerate(crops):
        h, w = crop.shape[:2]
        tw = int(tile_h * w / h)
        ov = cv2.resize(crop, (tw, tile_h), interpolation=cv2.INTER_LINEAR)
        color = (0, 0, 255) if verdicts[i] == "NG" else (0, 255, 0)
        cv2.putText(ov, "#%d %.2f %s" % (i + 1, scores[i], verdicts[i]),
                    (6, 24), cv2.FONT_HERSHEY_SIMPLEX, 0.6, color, 2, cv2.LINE_AA)
        tiles.append(ov)
    if not tiles:
        return None
    W = max(t.shape[1] for t in tiles)
    tiles = [cv2.copyMakeBorder(t, 0, 0, 0, W - t.shape[1],
                                cv2.BORDER_CONSTANT, value=20) for t in tiles]
    return np.vstack(tiles)


def infer_cocjiban(image_paths, model, out_dir, log=None, min_score=0.55):
    """对一组原图推理（摆正 + 长矩形 + NCC 精修裁剪 2 芯片块 + PatchCore 打分 + 原图级汇总）。

    model 为 GeliqiModel(module_key="cocjiban")，其 config["cocjiban"]["register"] 内嵌配准参数。
    返回 (results, skipped)。
    results 每项含：file/score/verdict/box_scores/box_verdicts/threshold/
                   crop_path(摆正图叠加图)/overlay(2芯片块拼图)
    """
    def _log(m):
        if log:
            log(m)
        else:
            print(m)

    reg_cfg = dict(model.config["cocjiban"]["register"])
    ref = reg_cfg.get("reference_image", "")
    if ref and not os.path.isabs(ref):
        reg_cfg["reference_image"] = os.path.join(model.model_dir, ref)
    reg = CocjibanRegister(reg_cfg)
    os.makedirs(out_dir, exist_ok=True)
    H, W = model.target_size
    ascii_dir = os.path.join(ASCII_WORK, "coc_infer_%d" % int(time.time() * 1000))
    os.makedirs(ascii_dir, exist_ok=True)

    # 1. 配准裁剪所有原图 -> 2 芯片块，写 ASCII 临时目录
    items = []
    skipped = []
    for idx, p in enumerate(image_paths):
        name = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            skipped.append((name, "读图失败"))
            continue
        crops, rectified, boxes_rect, info = reg.align_and_crop(img)
        if crops is None:
            skipped.append((name, "配准失败(%s)" % info.get("reason", "未知")))
            continue
        item = {"name": name, "orig": p, "crops": crops, "rectified": rectified,
                "boxes_rect": boxes_rect, "stems": []}
        for i, c in enumerate(crops, 1):
            stem = "img_%05d_%d" % (idx, i)
            imwrite_u(os.path.join(ascii_dir, stem + ".png"), c)
            item["stems"].append(stem)
        items.append(item)

    if not items:
        _log("没有可推理的图（跳过 %d 张）" % len(skipped))
        return [], skipped

    # 2. 引擎批量推理所有芯片块
    _log("推理 %d 张原图（%d 个芯片块）..." % (len(items), len(items) * 2))
    from anomalib.data import PredictDataset
    ds = PredictDataset(path=ascii_dir, image_size=(H, W))
    preds = model.engine.predict(model=model.model, dataset=ds, return_predictions=True)
    pred_by_stem = {}
    for pr in preds:
        stem = os.path.splitext(os.path.basename(pr.image_path[0]))[0]
        score = float(np.asarray(pr.pred_score).ravel()[0])
        pred_by_stem[stem] = score

    # 3. 分组汇总 + 可视化
    results = []
    for m in items:
        box_scores, box_verdicts = [], []
        for stem in m["stems"]:
            if stem not in pred_by_stem:
                box_scores.append(None)
                box_verdicts.append("ERR")
                continue
            s = pred_by_stem[stem]
            box_scores.append(round(s, 4))
            box_verdicts.append("NG" if s >= model.threshold else "OK")

        valid = [s for s in box_scores if s is not None]
        img_score = max(valid) if valid else 0.0
        verdict = "NG" if img_score >= model.threshold else "OK"

        crop_path = os.path.join(out_dir, m["name"] + "_overlay.jpg")
        montage_path = os.path.join(out_dir, m["name"] + "_chips.jpg")
        ov = _overlay_image(m["rectified"], m["boxes_rect"], box_scores, box_verdicts,
                            img_score, model.threshold, verdict, m["name"])
        imwrite_u(crop_path, ov)
        pairs = [(c, s, v) for c, s, v in
                 zip(m["crops"], box_scores, box_verdicts) if s is not None]
        if pairs:
            montage = _chips_montage(
                [x[0] for x in pairs], [x[1] for x in pairs], [x[2] for x in pairs])
            imwrite_u(montage_path, montage)

        res = {
            "file": m["name"], "score": round(img_score, 4), "threshold": model.threshold,
            "verdict": verdict, "box_scores": box_scores, "box_verdicts": box_verdicts,
            "crop_path": crop_path, "overlay": montage_path,
        }
        results.append(res)
        _log("  %s score=%.2f -> %s（2 芯片块：%s）" % (
            m["name"], img_score, verdict,
            "/".join("%.2f" % (s if s is not None else -1) for s in box_scores)))

    results.sort(key=lambda r: -r["score"])
    with open(os.path.join(out_dir, "results.json"), "w", encoding="utf-8") as f:
        json.dump({"threshold": model.threshold, "results": results, "skipped": skipped},
                  f, ensure_ascii=False, indent=2)
    _log("完成：判 NG %d 张，OK %d 张，跳过 %d 张 -> %s" % (
        sum(1 for r in results if r["verdict"] == "NG"),
        sum(1 for r in results if r["verdict"] == "OK"),
        len(skipped), os.path.join(out_dir, "results.json")))
    return results, skipped
