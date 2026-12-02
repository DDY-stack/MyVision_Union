# -*- coding: utf-8 -*-
"""
crop.py —— 绝对位置框批量抠图（TOUJING 等「原图 → 多张待测区」板块专用）

背景：
    在线软件能在一张原图上直接框工作区 ROI；离线软件拿的是整张原图，
    所以在 PatchCore 训练/推理前，要先按「绝对位置框」把原图批量抠成
    多张待测图落盘。

关键约定：
    - 框是「跨图固定」的绝对像素坐标：在一张原图上画一次，之后所有同型号
      原图都照同一位置抠，免逐张摆正/对齐。
    - 命名规则与矩形抠图工具一致：<原图名>_1、<原图名>_2、……（序号从 1 起）。
    - 读图/写图走 align.imread_u / imwrite_u，兼容中文路径。

框配置 json 结构：
    {"boxes": [{"x":0,"y":0,"w":500,"h":500}, ...]}
"""
import os
import json

from .align import imread_u, imwrite_u


IMG_EXTS = (".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff")


def load_boxes(path):
    """读框配置 json，返回 list[[x,y,w,h], ...]（int）。"""
    with open(path, encoding="utf-8") as f:
        d = json.load(f)
    boxes = []
    for b in d.get("boxes", []):
        boxes.append([int(b["x"]), int(b["y"]), int(b["w"]), int(b["h"])])
    return boxes


def save_boxes(path, boxes):
    """把 list[[x,y,w,h], ...] 写成框配置 json。"""
    d = {"boxes": [{"x": int(x), "y": int(y), "w": int(w), "h": int(h)}
                   for x, y, w, h in boxes]}
    with open(path, "w", encoding="utf-8") as f:
        json.dump(d, f, ensure_ascii=False, indent=2)


def _scan_images(folder):
    out = []
    if not os.path.isdir(folder):
        return out
    for f in os.listdir(folder):
        if f.lower().endswith(IMG_EXTS):
            out.append(os.path.join(folder, f))
    return sorted(out)


def crop_one(img_path, boxes, out_dir, log=None):
    """抠一张原图：按 boxes 批量抠出，命名 <stem>_<i>，落盘 out_dir。

    返回 (输出路径列表, 跳过框数)。
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    img = imread_u(img_path)
    if img is None:
        _log("  读图失败: %s" % img_path)
        return [], len(boxes)

    h, w = img.shape[:2]
    stem = os.path.splitext(os.path.basename(img_path))[0]
    ext = os.path.splitext(img_path)[1] or ".png"
    os.makedirs(out_dir, exist_ok=True)

    outs = []
    for i, (x, y, bw, bh) in enumerate(boxes, start=1):
        x2, y2 = x + bw, y + bh
        if x < 0 or y < 0 or x2 > w or y2 > h:
            _log("    #%d 框 (%d,%d,%d,%d) 超出原图 %dx%d，跳过"
                 % (i, x, y, bw, bh, w, h))
            continue
        outp = os.path.join(out_dir, "%s_%d%s" % (stem, i, ext))
        imwrite_u(outp, img[y:y2, x:x2])
        outs.append(outp)

    _log("  %s -> %d 张" % (os.path.basename(img_path), len(outs)))
    return outs, len(boxes) - len(outs)


def crop_batch(src_folder, boxes, out_dir, log=None):
    """批量抠图：src_folder 下所有原图按 boxes 抠出，落盘 out_dir。

    返回 (总输出数, 总跳过数)。
    """
    files = _scan_images(src_folder)
    n_out = n_skip = 0
    for p in files:
        outs, skip = crop_one(p, boxes, out_dir, log=log)
        n_out += len(outs)
        n_skip += skip
    return n_out, n_skip


def crop_batch_dataset(src_folder, boxes, out_dir, log=None):
    """按 OK/NG 子目录批量抠图（TOUJING 抠图 tab 专用）。

    src_folder 下应有 OK/、NG/ 两个已分好类的子目录，分别抠到
    out_dir/OK/、out_dir/NG/ —— 输出自动按类别分好目录。
    返回 (总输出数, 总跳过数)。
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    n_out = n_skip = 0
    found = False
    for label in ("OK", "NG"):
        src = os.path.join(src_folder, label)
        if not os.path.isdir(src):
            continue
        found = True
        dst = os.path.join(out_dir, label)
        o, s = crop_batch(src, boxes, dst, log=log)
        _log("[%s] 抠出 %d 张，跳过 %d 框" % (label, o, s))
        n_out += o
        n_skip += s
    if not found:
        _log("警告：%s 下没有找到 OK/ 或 NG/ 子目录" % src_folder)
    return n_out, n_skip
