# -*- coding: utf-8 -*-
"""
pd.py —— PD（奶嘴）检测模块：薄封装，复用 GELIQI 的 PatchCore 引擎

与 GELIQI / TOUJING 唯一区别是「数据怎么进引擎」：
    - GELIQI / BMJSZ：直接读单张待测图，无配准无抠图。
    - TOUJING：绝对位置框抠图（数据准备在训练前一次性做完，推理端读已抠好的图）。
    - PD：奶嘴在每张原图里位置漂移大，绝对框框不住，所以配准+裁剪必须在
      「推理端现场做」——原图 → jianjie 条带配准 → 4 奶嘴框映射裁剪 → 喂引擎。

训练端喂的是「奶嘴单图」，推理端喂的也是「奶嘴单图」，引擎从头到尾只见单图，
故 PatchCore 引擎一行不改，只多一层「原图 → 4 奶嘴 → 汇总」的 PD 专属薄壳。

数据流：
    配准参数（数据准备）：原图 --jianjie条带配准--> 4 奶嘴 ROI（落盘 OK/NG）
    训练：奶嘴 ROI（OK/NG）--train_patchcore--> 模型目录
    推理：原图 --配准裁剪 4 奶嘴--> 引擎打分 4 次 --> 原图级汇总（任一 NG -> 原图 NG）
"""
import os
import json
import time
import copy
import shutil

import numpy as np
import cv2

from .geliqi import train_patchcore, GeliqiModel, StoppedError
from .pd_register import PDRegister
from .align import imread_u, imwrite_u
from .train import ASCII_WORK


__all__ = ["train_pd", "infer_pd", "GeliqiModel", "StoppedError"]


def _bundle_register(cfg, model_dir):
    """把配准参数里的参考图复制进模型目录 reference/，并把 register 的
    reference_image 改成相对路径（reference/xxx），让模型目录整包可拷走、换机器可推理。

    返回深拷贝后的新 cfg，不污染调用方。register 缺失或参考图不存在时原样返回。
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


def train_pd(data_folder, model_dir, cfg, log=None, stop_event=None):
    """PD 训练：复用 PatchCore 引擎，训练前把配准参数（参考图）打包进模型目录。

    打包后模型 config.json 里 pd.register.reference_image 变成相对路径，
    推理端从模型目录一次读到「配准抠图参数 + 模型参数」，整包可拷走。
    """
    cfg = _bundle_register(cfg, model_dir)
    return train_patchcore(data_folder, model_dir, cfg, log=log,
                           stop_event=stop_event, module_key="pd")


def _overlay_image(img, reg, dx, dy, box_scores, box_verdicts,
                   img_score, threshold, verdict, name):
    """原图级叠加图：在原图上画 4 个奶嘴框 + 每颗分数/判定 + 整图判定。"""
    ov = img.copy()
    H, W = img.shape[:2]
    ROI = reg.roi_size
    for i, (bx0, by0, bx1, by1) in enumerate(reg.boxes):
        cx = int(round((bx0 + bx1) / 2.0 + dx))
        cy = int(round((by0 + by1) / 2.0 + dy))
        xa = max(0, cx - ROI // 2)
        ya = max(0, cy - ROI // 2)
        xb = min(W, cx + ROI // 2)
        yb = min(H, cy + ROI // 2)
        s = box_scores[i]
        v = box_verdicts[i]
        color = (0, 0, 255) if v == "NG" else (0, 255, 0)
        cv2.rectangle(ov, (xa, ya), (xb, yb), color, 2)
        cv2.putText(ov, "#%d %.2f %s" % (i + 1, s if s is not None else -1.0, v),
                    (xa, ya - 6), cv2.FONT_HERSHEY_SIMPLEX, 0.5, color, 1, cv2.LINE_AA)
    color = (0, 0, 255) if verdict == "NG" else (0, 255, 0)
    cv2.putText(ov, "%s  %s  score=%.2f  thr=%.2f" % (name, verdict, img_score, threshold),
                (8, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.7, color, 2, cv2.LINE_AA)
    return ov


def _nipples_montage(crops, scores, verdicts, tile=256):
    """4 个波导口原图裁剪（左上角框号/分数/判定）拼成 2×2，供单张推理右窗显示。"""
    tiles = []
    for i, crop in enumerate(crops):
        ov = cv2.resize(crop, (tile, tile), interpolation=cv2.INTER_LINEAR)
        color = (0, 0, 255) if verdicts[i] == "NG" else (0, 255, 0)
        cv2.putText(ov, "#%d %.2f %s" % (i + 1, scores[i], verdicts[i]),
                    (6, 24), cv2.FONT_HERSHEY_SIMPLEX, 0.6, color, 2, cv2.LINE_AA)
        tiles.append(ov)
    if len(tiles) < 4:
        return np.vstack(tiles)
    top = np.hstack([tiles[0], tiles[1]])
    bot = np.hstack([tiles[2], tiles[3]])
    return np.vstack([top, bot])


def infer_pd(image_paths, model, out_dir, log=None, min_score=0.5):
    """对一组原图推理（配准裁剪 4 奶嘴 + PatchCore 打分 + 原图级汇总）。

    model 为 GeliqiModel(module_key="pd")，其 config["pd"]["register"] 内嵌配准参数。
    返回 (results, skipped)。
    results 每项含：file/score/verdict/box_scores/box_verdicts/threshold/
                   crop_path(原图叠加图)/overlay(4奶嘴拼图)
    """
    def _log(m):
        if log:
            log(m)
        else:
            print(m)

    # 配准参数：训练时已把参考图打包进模型目录 reference/（相对路径），此处解析回绝对路径
    reg_cfg = dict(model.config["pd"]["register"])
    ref = reg_cfg.get("reference_image", "")
    if ref and not os.path.isabs(ref):
        reg_cfg["reference_image"] = os.path.join(model.model_dir, ref)
    reg = PDRegister(reg_cfg)
    os.makedirs(out_dir, exist_ok=True)
    H, W = model.target_size
    ascii_dir = os.path.join(ASCII_WORK, "pd_infer_%d" % int(time.time() * 1000))
    os.makedirs(ascii_dir, exist_ok=True)

    # 1. 配准裁剪所有原图 -> 4 奶嘴，写 ASCII 临时目录
    items = []
    skipped = []
    for idx, p in enumerate(image_paths):
        name = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            skipped.append((name, "读图失败"))
            continue
        crops, dx, dy, score = reg.align_and_crop(img)
        if crops is None or score < min_score:
            skipped.append((name, "配准失败 score=%.3f" % score))
            continue
        item = {"name": name, "orig": p, "img": img, "crops": crops,
                "dx": dx, "dy": dy, "stems": []}
        for i, c in enumerate(crops, 1):
            stem = "img_%05d_%d" % (idx, i)
            imwrite_u(os.path.join(ascii_dir, stem + ".png"), c)
            item["stems"].append(stem)
        items.append(item)

    if not items:
        _log("没有可推理的图（跳过 %d 张）" % len(skipped))
        return [], skipped

    # 2. 引擎批量推理所有奶嘴
    _log("推理 %d 张原图（%d 个波导口）..." % (len(items), len(items) * 4))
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
        montage_path = os.path.join(out_dir, m["name"] + "_nipples.jpg")
        ov = _overlay_image(m["img"], reg, m["dx"], m["dy"], box_scores, box_verdicts,
                            img_score, model.threshold, verdict, m["name"])
        imwrite_u(crop_path, ov)
        # 波导口拼图（推理失败 s=None 的颗跳过）
        pairs = [(c, s, v) for c, s, v in
                 zip(m["crops"], box_scores, box_verdicts) if s is not None]
        if pairs:
            montage = _nipples_montage(
                [x[0] for x in pairs], [x[1] for x in pairs], [x[2] for x in pairs])
            imwrite_u(montage_path, montage)

        res = {
            "file": m["name"], "score": round(img_score, 4), "threshold": model.threshold,
            "verdict": verdict, "box_scores": box_scores, "box_verdicts": box_verdicts,
            "crop_path": crop_path, "overlay": montage_path,
        }
        results.append(res)
        _log("  %s score=%.2f -> %s（4 个波导口：%s）" % (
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
