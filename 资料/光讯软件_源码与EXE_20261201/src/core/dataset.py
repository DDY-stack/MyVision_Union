# -*- coding: utf-8 -*-
"""
dataset.py —— 数据集建立（A 文件夹 -> B 文件夹）

单版型：一次处理一个版型（版型由「加载参考图 + 标 ROI」确定的 Board 决定）。
A 文件夹结构（人工分好，都是当前版型的图）：
    A/
      OK/*.bmp|png
      NG/*.bmp|png

B 文件夹结构（配准裁剪后，按版型分目录）：
    B/
      <版型名>/OK/*.png
      <版型名>/NG/*.png
      report.json     （配准质量报告）

流程：扫描 A -> 用 board 配准裁剪 -> 写 B/<board.name>/OK、NG -> 出质量报告
"""
import os
import json
import glob

from .align import Board, imread_u, imwrite_u


IMG_EXTS = (".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff")


def _scan_images(folder):
    """扫描文件夹下所有图片，返回文件路径列表"""
    out = []
    for ext in IMG_EXTS:
        out += glob.glob(os.path.join(folder, "*" + ext))
        out += glob.glob(os.path.join(folder, "*" + ext.upper()))
    return sorted(set(out))


def build_dataset(a_folder, b_folder, board, log=None, min_inliers=12):
    """A -> B（单版型）。board 是 Board 对象（来自参考图标注）。
    返回 (report, n_ok, n_ng, n_fail)

    log: 可选回调 log(msg)，用于 GUI 进度显示。
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    report = {"a_folder": a_folder, "b_folder": b_folder, "board": board.name, "rows": []}
    n_ok = n_ng = n_fail = 0

    for label in ("OK", "NG"):
        src_dir = os.path.join(a_folder, label)
        if not os.path.isdir(src_dir):
            _log("跳过：A 下没有 %s 子文件夹" % label)
            continue
        files = _scan_images(src_dir)
        _log("[%s] 发现 %d 张图" % (label, len(files)))
        for p in files:
            name = os.path.splitext(os.path.basename(p))[0]
            img = imread_u(p)
            if img is None:
                n_fail += 1
                report["rows"].append({"file": name, "label": label, "status": "读图失败"})
                _log("  读图失败: %s" % name)
                continue
            crop, q = board.align(img)
            if crop is None or q["inliers"] < min_inliers:
                n_fail += 1
                report["rows"].append({"file": name, "label": label, "status": "配准失败", **q})
                _log("  配准失败: %s (inliers=%d)" % (name, q["inliers"]))
                continue
            out_dir = os.path.join(b_folder, label)
            os.makedirs(out_dir, exist_ok=True)
            outp = os.path.join(out_dir, name + ".png")
            imwrite_u(outp, crop)
            if label == "OK":
                n_ok += 1
            else:
                n_ng += 1
            report["rows"].append({
                "file": name, "label": label, "status": "ok", "output": outp,
                "crop_size": [int(crop.shape[1]), int(crop.shape[0])], **q,
            })
            _log("  %s [%s] err=%.2fpx -> %s" % (name, label, q["error_px"], outp))

    report["summary"] = {"ok": n_ok, "ng": n_ng, "fail": n_fail}
    os.makedirs(b_folder, exist_ok=True)
    with open(os.path.join(b_folder, "report.json"), "w", encoding="utf-8") as f:
        json.dump(report, f, ensure_ascii=False, indent=2)
    _log("完成：OK=%d NG=%d 失败=%d，报告 -> %s" % (n_ok, n_ng, n_fail, os.path.join(b_folder, "report.json")))
    return report, n_ok, n_ng, n_fail
