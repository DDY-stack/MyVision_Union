# -*- coding: utf-8 -*-
"""
pd_register.py —— PD（奶嘴）配准 + 裁剪核心

配准：jianjie_detect 条带 matchTemplate(TM_CCOEFF_NORMED) 平移配准（不是 SIFT 单应），
      CLAHE 增强灰度图扛偏暗/曝光差异，条带靠大范围整体纹理匹配，不依赖奶嘴清晰度。
裁剪：参考图标注的 4 个奶嘴框 + 平移 (dx, dy)，围绕框中心裁 roi_size×roi_size。

对标 align.py 的 Board：一个 PDRegister 实例 = 一套配准参数
（参考图 + jianjie 条带 bbox + 4 奶嘴框 + roi_size + clahe）。
"""
import os
import json

import numpy as np
import cv2

from .align import imread_u, imwrite_u

cv2.setNumThreads(8)

IMG_EXTS = (".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff")


def scan_images(folder):
    out = []
    if not os.path.isdir(folder):
        return out
    for f in os.listdir(folder):
        if f.lower().endswith(IMG_EXTS):
            out.append(os.path.join(folder, f))
    return sorted(out)


class PDRegister:
    """PD 配准参数：参考图 + jianjie 条带 bbox + 4 奶嘴框。

    cfg = config["pd"]["register"]：
        reference_image  参考图绝对路径
        jianjie_bbox     [x0, y0, x1, y1] 条带框（参考图坐标）
        boxes            [[x0,y0,x1,y1], ...] 4 个奶嘴框（参考图坐标）
        roi_size         裁剪出的奶嘴 ROI 边长（px）
        clahe            {"clipLimit": 3.0, "tileGridSize": [16,16]}
    """

    def __init__(self, cfg):
        self.reference_image = cfg["reference_image"]
        self.jianjie_bbox = [int(v) for v in cfg["jianjie_bbox"]]
        self.boxes = [[int(v) for v in b] for b in cfg["boxes"]]
        self.roi_size = int(cfg.get("roi_size", 180))
        self.clahe = cfg.get("clahe", {"clipLimit": 3.0, "tileGridSize": [16, 16]})

        ref = imread_u(self.reference_image)
        if ref is None:
            raise RuntimeError("参考图读不了：%s" % self.reference_image)
        self.ref = ref
        self.ref_g = self._clahe_gray(ref)
        x0, y0, x1, y1 = self.jianjie_bbox
        self.tpl = self.ref_g[y0:y1, x0:x1]

    def _clahe_gray(self, img):
        g = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
        cl = cv2.createCLAHE(clipLimit=self.clahe["clipLimit"],
                             tileGridSize=tuple(self.clahe["tileGridSize"]))
        return cl.apply(g)

    def align(self, img):
        """配准一张原图，返回 (dx, dy, score)。模板比图大时返回 (None, None, 0.0)。"""
        g = self._clahe_gray(img)
        H, W = g.shape
        th, tw = self.tpl.shape
        if th > H or tw > W:
            return None, None, 0.0
        res = cv2.matchTemplate(g, self.tpl, cv2.TM_CCOEFF_NORMED)
        _, maxv, _, maxl = cv2.minMaxLoc(res)
        x0, y0 = self.jianjie_bbox[0], self.jianjie_bbox[1]
        return maxl[0] - x0, maxl[1] - y0, float(maxv)

    def align_and_crop(self, img):
        """配准 + 裁剪 4 奶嘴 ROI。返回 (crops, dx, dy, score)。
        crops: list[np.ndarray]（roi_size×roi_size）；配准失败返回 (None, dx, dy, score)。"""
        dx, dy, score = self.align(img)
        if dx is None:
            return None, dx, dy, score
        H, W = img.shape[:2]
        ROI = self.roi_size
        crops = []
        for (bx0, by0, bx1, by1) in self.boxes:
            cx = (bx0 + bx1) / 2.0 + dx
            cy = (by0 + by1) / 2.0 + dy
            xa = max(0, int(round(cx - ROI / 2.0)))
            ya = max(0, int(round(cy - ROI / 2.0)))
            xb = min(W, int(round(cx + ROI / 2.0)))
            yb = min(H, int(round(cy + ROI / 2.0)))
            crops.append(img[ya:yb, xa:xb])
        return crops, dx, dy, score


def _crop_folder(reg, folder, out_dir, log, min_score):
    """裁剪单个文件夹：folder 下每张原图 -> 4 波导口 ROI，落盘 out_dir。

    返回 (n_out, n_ok, n_fail, meta)。
    """
    files = scan_images(folder)
    os.makedirs(out_dir, exist_ok=True)
    meta = {}
    n_out = n_ok = n_fail = 0
    for p in files:
        stem = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            log("  读图失败: %s" % stem)
            n_fail += 1
            continue
        crops, dx, dy, score = reg.align_and_crop(img)
        if crops is None or score < min_score:
            log("  %s 配准失败 dx=%s dy=%s score=%.3f" % (stem, dx, dy, score))
            meta[os.path.basename(p)] = {"dx": dx, "dy": dy,
                                         "score": round(score, 4), "ok": False}
            n_fail += 1
            continue
        for i, c in enumerate(crops, 1):
            imwrite_u(os.path.join(out_dir, "%s_box%d.bmp" % (stem, i)), c)
            n_out += 1
        meta[os.path.basename(p)] = {"dx": int(dx), "dy": int(dy),
                                     "score": round(score, 4), "ok": True}
        n_ok += 1
        log("  %s dx=%d dy=%d score=%.3f" % (stem, dx, dy, score))

    with open(os.path.join(out_dir, "meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)
    return n_out, n_ok, n_fail, meta


def batch_crop(reg, src_folder, out_dir, log=None, min_score=0.5):
    """批量配准裁剪：src_folder 每张原图 -> 4 波导口 ROI，落盘 out_dir。

    - 若 src_folder 下存在 OK/NG 子目录，则分级处理：OK 的原图裁进 out_dir/OK，
      NG 的原图裁进 out_dir/NG（子目录名固定 OK、NG）。
    - 否则按旧行为处理 src_folder 下所有图片，落盘 out_dir 根。
    返回 (n_out, n_ok, n_fail, meta)。
    """
    def _log(m):
        if log:
            log(m)

    ok_sub = os.path.join(src_folder, "OK")
    ng_sub = os.path.join(src_folder, "NG")
    if os.path.isdir(ok_sub) or os.path.isdir(ng_sub):
        n_out = n_ok = n_fail = 0
        for tag, sub in (("OK", ok_sub), ("NG", ng_sub)):
            if not os.path.isdir(sub):
                continue
            _log("处理 %s 子目录..." % tag)
            n2, ok2, fail2, _ = _crop_folder(
                reg, sub, os.path.join(out_dir, tag), _log, min_score)
            n_out += n2
            n_ok += ok2
            n_fail += fail2
        _log("批量配准裁剪完成：%d 张成功，%d 张失败，共裁出 %d 个波导口 -> %s（OK/NG 分级）"
             % (n_ok, n_fail, n_out, out_dir))
        return n_out, n_ok, n_fail, {}
    n_out, n_ok, n_fail, meta = _crop_folder(reg, src_folder, out_dir, _log, min_score)
    _log("批量配准裁剪完成：%d 张成功，%d 张失败，共裁出 %d 个波导口 -> %s"
         % (n_ok, n_fail, n_out, out_dir))
    return n_out, n_ok, n_fail, meta
