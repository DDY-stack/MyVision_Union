# -*- coding: utf-8 -*-
"""
diff.py —— GUIGUANG 灰度差分法（模板构建 + 检测推理）

模板包目录结构（语言无关，与 GUIGUANG_模块接口规格.md 一致）：
    模板包目录/
    ├── template.png      # 模板图（多张 OK 中位数；短期单张）
    ├── board_mask.png    # 检测区 ROI（白色=检测区）
    ├── shield_mask.png   # 屏蔽区（白色=屏蔽，标一次固化，推理复用不重标）
    ├── align_ref.png     # 配准参考锚点（原图，推理时与当前原图做 SIFT 匹配算单应）
    └── params.json       # 阈值参数 {method,pct,min_area,open_k,max_aspect}

流程：
    模板构建：选多张 OK 原图 -> 各自配准到板坐标 -> 逐像素中位数合成 template.png
              -> ROI/shield 掩膜固化 -> 存模板包
    检测推理：读模板包 -> 原图配准 -> 灰度 abs 差 -> 套 mask -> 阈值+面积 -> 候选框 + OK/NG

配准复用 align.py 的 SIFT+单应（align_ref.png 作为参考图）。
"""
import os
import json
import time

import numpy as np
import cv2

from .align import imread_u, imwrite_u, Board, quad_from_poly


def _load_json(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def _imread_gray(path):
    """读灰度图（兼容中文路径），兼容 mask 是彩色/灰度 png 的情况"""
    if not os.path.exists(path):
        return None
    img = cv2.imdecode(np.fromfile(path, dtype=np.uint8), cv2.IMREAD_GRAYSCALE)
    return img


# ---------------------------------------------------------------------------
# 模板构建
# ---------------------------------------------------------------------------

def build_template(ok_images, ref_image, ref_json, roi_label, shield_polys,
                   out_dir, params=None, inset=None, align_ref=None, log=None, min_inliers=12):
    """从多张 OK 图合成差分模板包。

    参数：
        ok_images:  list[str]，多张正常原图路径（至少 1 张；多张取逐像素中位数）
        ref_image:  str，配准参考原图（提供 SIFT 特征点，通常取其中一张或单独的参考图）
        ref_json:   str，参考图对应的标注 json（含 ROI label）
        roi_label:  str，标注 json 里检测区的 label 名（如 "detect"）
        shield_polys: list[list[[x,y],...]]，屏蔽区多边形（板坐标，可空）
        out_dir:    str，模板包输出目录
        params:     dict，阈值参数 {pct,min_area,open_k,max_aspect}，缺省用默认
        inset:      dict{top,bottom,left,right} 四边隔离带（板坐标 px，金线等边缘结构裁掉）
        align_ref:  str，若 None 则用 ref_image 作为 align_ref.png 的锚点
        log:        可选回调 log(msg)

    坐标约定：shield_polys 和 inset 都在【完整板坐标】（摆正后、裁剪前）上，
    与 align_preview(原图, roi) 的输出坐标系一致（右窗可视化就是这张图）。
    隔离带走"裁剪"（把边缘金线整条裁掉），shield 走"mask 置灰"（局部屏蔽）。

    返回 out_dir；失败抛异常。
    """
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    params = dict({
        "method": "diff", "pct": 99.7, "min_area": 60, "open_k": 3, "max_aspect": 0,
    }, **(params or {}))
    if inset is None:
        inset = {"top": 0, "bottom": 0, "left": 0, "right": 0}
    inset = {k: int(inset.get(k, 0)) for k in ("top", "bottom", "left", "right")}
    if min(inset.values()) < 0:
        raise ValueError("四边隔离带必须是非负像素")
    if not ok_images:
        raise ValueError("请至少选择一张 OK 图片")

    board = Board("GUIGUANG_diff", ref_image, ref_json, roi_label)
    _log("配准板坐标：%d×%d，隔离带 上%d 下%d 左%d 右%d" % (
        board.W, board.H, inset["top"], inset["bottom"], inset["left"], inset["right"]))

    # 1. 多张 OK 各自配准到完整板坐标
    aligned = []
    for p in ok_images:
        img = imread_u(p)
        if img is None:
            raise RuntimeError("读图失败：%s" % p)
        full = board._warp_full(img, min_inliers=min_inliers)
        aligned.append(full)
        _log("  配准 OK %s" % os.path.basename(p))

    # 2. 逐像素中位数合成模板（完整板坐标）
    template_full = (np.median(np.stack(aligned), axis=0).astype(np.uint8)
                     if len(aligned) > 1 else aligned[0])
    _log("模板合成：%d 张 OK -> 逐像素中位数" % len(aligned))

    # 3. ROI mask（完整板坐标，检测区=白）
    Hf, Wf = template_full.shape[:2]
    board_mask_full = board._roi_mask(Hf, Wf)

    # 4. shield mask（完整板坐标，屏蔽区=白）
    shield_mask_full = np.zeros((Hf, Wf), np.uint8)
    for poly in shield_polys:
        pts = np.array(poly, dtype=np.int32).reshape(-1, 1, 2)
        cv2.fillPoly(shield_mask_full, [pts], 255)
    if shield_polys:
        _log("屏蔽区：%d 个多边形已固化" % len(shield_polys))

    # 5. 按隔离带裁剪（把边缘金线整条裁掉）
    t, b, l, r = inset["top"], inset["bottom"], inset["left"], inset["right"]
    crop_h = Hf - t - b
    crop_w = Wf - l - r
    if crop_w <= 0 or crop_h <= 0:
        raise RuntimeError("隔离带过大，裁剪后尺寸非法（%d×%d）" % (crop_w, crop_h))
    template = template_full[t:Hf - b, l:Wf - r]
    board_mask = board_mask_full[t:Hf - b, l:Wf - r]
    shield_mask = shield_mask_full[t:Hf - b, l:Wf - r]
    if not np.any((board_mask > 0) & (shield_mask == 0)):
        raise ValueError("模板有效检测区为空，请核对 ROI、四边隔离带和屏蔽区")
    H, W = template.shape[:2]
    _log("裁剪后检测区：%d×%d" % (W, H))

    # 6. 写模板包
    os.makedirs(out_dir, exist_ok=True)
    imwrite_u(os.path.join(out_dir, "template.png"), template)
    imwrite_u(os.path.join(out_dir, "board_mask.png"), board_mask)
    imwrite_u(os.path.join(out_dir, "shield_mask.png"), shield_mask)
    # align_ref：推理时配准锚点，存【完整板坐标摆正图】（参考原图经 ROI 摆正后）。
    # 这样推理端用 SIFT 把被测原图配准到它，再按 inset 裁剪，口径与构建端一致。
    if align_ref:
        anchor_img = imread_u(align_ref)
        if anchor_img is None:
            raise RuntimeError("配准锚点图读不了：%s" % align_ref)
    else:
        # 用参考原图自身摆正后作为锚点
        ref_img = imread_u(ref_image)
        if ref_img is None:
            raise RuntimeError("参考图读不了：%s" % ref_image)
        anchor_img = board._warp_full(ref_img)
    imwrite_u(os.path.join(out_dir, "align_ref.png"), anchor_img)
    with open(os.path.join(out_dir, "params.json"), "w", encoding="utf-8") as f:
        json.dump(params, f, ensure_ascii=False, indent=2)
    # 记构建信息
    meta = {
        "ok_images": [os.path.basename(p) for p in ok_images],
        "ref_image": os.path.basename(ref_image),
        "ref_json": os.path.basename(ref_json),
        "roi_label": roi_label,
        "board_size": [Wf, Hf],
        "crop_size": [W, H],
        "inset": inset,
        "n_shield": len(shield_polys),
        "built_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    with open(os.path.join(out_dir, "build_meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)

    _log("模板包已保存 -> %s" % out_dir)
    return out_dir


# ---------------------------------------------------------------------------
# 检测推理
# ---------------------------------------------------------------------------

class DiffTemplate:
    """加载好的差分模板包：模板图 + mask + 配准锚点(板坐标摆正图) + 阈值参数"""

    def __init__(self, template_dir, log=None):
        self.dir = template_dir
        self.template = imread_u(os.path.join(template_dir, "template.png"))
        if self.template is None:
            raise RuntimeError("模板包缺 template.png：%s" % template_dir)
        mask_path = os.path.join(template_dir, "board_mask.png")
        shield_path = os.path.join(template_dir, "shield_mask.png")
        self.board_mask = _imread_gray(mask_path)
        self.shield_mask = _imread_gray(shield_path)
        align_ref = os.path.join(template_dir, "align_ref.png")
        if not os.path.exists(align_ref):
            raise RuntimeError("模板包缺 align_ref.png：%s" % template_dir)
        self.align_ref = align_ref
        self.params = _load_json(os.path.join(template_dir, "params.json"))

        # 早期未裁边的模板没有 build_meta.json。
        self.inset = {"top": 0, "bottom": 0, "left": 0, "right": 0}
        meta_path = os.path.join(template_dir, "build_meta.json")
        meta = {}
        if os.path.exists(meta_path):
            meta = _load_json(meta_path)
            if meta.get("inset"):
                self.inset = {k: int(meta["inset"].get(k, 0)) for k in self.inset}

        H, W = self.template.shape[:2]
        # 老模板允许省略全板掩膜及空屏蔽；损坏的文件或已声明的屏蔽区须报错。
        if self.board_mask is None and not os.path.exists(mask_path):
            self.board_mask = np.full((H, W), 255, np.uint8)
        if self.shield_mask is None and not os.path.exists(shield_path) and not meta.get("n_shield"):
            self.shield_mask = np.zeros((H, W), np.uint8)
        if any(mask is None or mask.shape != (H, W) for mask in (self.board_mask, self.shield_mask)):
            raise ValueError("差分模板的板掩膜或屏蔽掩膜缺失，或与模板图尺寸不符")
        self.valid = (self.board_mask > 0) & (self.shield_mask == 0)
        if not np.any(self.valid):
            raise ValueError("模板有效检测区为空，请核对 ROI、屏蔽区并重建模板")
        ref = imread_u(self.align_ref)
        if ref is None:
            raise ValueError("无法读取差分模板配准锚点 align_ref.png")
        self.anchor_gray = cv2.cvtColor(ref, cv2.COLOR_BGR2GRAY)
        self.template_gray = cv2.cvtColor(self.template, cv2.COLOR_BGR2GRAY)
        h, w = self.anchor_gray.shape
        crop_h = h - self.inset["top"] - self.inset["bottom"]
        crop_w = w - self.inset["left"] - self.inset["right"]
        if min(self.inset.values()) < 0 or min(crop_h, crop_w) < 1:
            raise ValueError("摆正锚点与模板裁剪尺寸不匹配，请核对 build_meta.json 和隔离带")
        self.resize_crop = (crop_h, crop_w) != (H, W)
        if self.resize_crop and meta.get("inset") is not None:
            raise ValueError("摆正锚点与模板裁剪尺寸不匹配，请核对 build_meta.json 和隔离带")
        self.H, self.W = H, W

    def _align(self, img, min_inliers=12):
        """把原图配准到模板坐标。返回 (裁剪后检测区图, quality)。

        流程：原图 --SIFT单应--> 完整板坐标（对齐 align_ref.png）--inset裁剪--> 检测区。
        align_ref.png 是【完整板坐标摆正图】，所以 warp 目标尺寸 = align_ref 的尺寸。
        """
        g_cur = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
        Hm, ni, err = _match_to_ref(self.anchor_gray, g_cur, min_inliers=min_inliers)
        if Hm is None or not np.isfinite(Hm).all() or abs(np.linalg.det(Hm)) < 1e-15:
            return None, {"inliers": ni, "error_px": err}
        Hf, Wf = self.anchor_gray.shape
        board = cv2.warpPerspective(img, Hm, (Wf, Hf), flags=cv2.INTER_CUBIC,
                                    borderMode=cv2.BORDER_REPLICATE)
        t, b, l, r = (self.inset["top"], self.inset["bottom"],
                      self.inset["left"], self.inset["right"])
        crop = board[t:Hf - b, l:Wf - r]
        # 缺陷标记位于裁边后的板图，加回隔离带后逆投影至输入图。
        offset = np.array([[1., 0, l], [0, 1., t], [0, 0, 1.]])
        if self.resize_crop:
            # 未记录隔离带的老模板沿用整板缩放，标记回投也使用相同的像素中心约定。
            sy, sx = crop.shape[0] / self.H, crop.shape[1] / self.W
            offset = offset @ np.array([[sx, 0, (sx-1)/2], [0, sy, (sy-1)/2], [0, 0, 1.]])
            crop = cv2.resize(crop, (self.W, self.H), interpolation=cv2.INTER_LINEAR)
        return crop, {"inliers": ni, "error_px": round(err, 3) if err >= 0 else -1.0,
                      "crop_to_input": np.linalg.inv(Hm) @ offset}


def _match_to_ref(g_ref, g_cur, ratio=0.75, min_inliers=12, work=1800):
    """SIFT+RANSAC 单应：把当前图配准到参考图坐标。返回 (H, inliers, median_err)"""
    s_ref = work / max(g_ref.shape)
    s_cur = work / max(g_cur.shape)
    r_small = cv2.resize(g_ref, (int(round(g_ref.shape[1] * s_ref)),
                                 int(round(g_ref.shape[0] * s_ref))), interpolation=cv2.INTER_AREA)
    c_small = cv2.resize(g_cur, (int(round(g_cur.shape[1] * s_cur)),
                                 int(round(g_cur.shape[0] * s_cur))), interpolation=cv2.INTER_AREA)
    sift = cv2.SIFT_create(nfeatures=20000)
    k1, d1 = sift.detectAndCompute(r_small, None)
    k2, d2 = sift.detectAndCompute(c_small, None)
    if d1 is None or d2 is None or len(k1) < 4 or len(k2) < 4:
        return None, 0, -1.0
    knn = cv2.BFMatcher(cv2.NORM_L2).knnMatch(d2, d1, k=2)
    good = [m[0] for m in knn if len(m) == 2 and m[0].distance < ratio * m[1].distance]
    if len(good) < min_inliers:
        return None, len(good), -1.0
    src = np.float32([k2[m.queryIdx].pt for m in good]).reshape(-1, 1, 2)
    dst = np.float32([k1[m.trainIdx].pt for m in good]).reshape(-1, 1, 2)
    Hs, mask = cv2.findHomography(src, dst, cv2.RANSAC, 2.5, maxIters=8000, confidence=0.999)
    if Hs is None:
        return None, len(good), -1.0
    ni = int(mask.sum()) if mask is not None else 0
    if ni < min_inliers:
        return None, ni, -1.0
    inl = mask.ravel().astype(bool)
    src_i = src[inl].reshape(-1, 2)
    dst_i = dst[inl].reshape(-1, 2)
    ones = np.ones((src_i.shape[0], 1))
    proj = (Hs @ np.hstack([src_i, ones]).T).T
    proj = proj[:, :2] / proj[:, 2:3]
    err = np.linalg.norm(proj - dst_i, axis=1)
    med = float(np.median(err)) / s_ref
    Sc = np.diag([s_cur, s_cur, 1.0])
    Sr = np.diag([1.0 / s_ref, 1.0 / s_ref, 1.0])
    Hm = Sr @ Hs @ Sc
    return Hm, ni, med


def measure_diff(template, board, params):
    """对已配准的板图进行灰度差分。在线检测与离线结果导出共用。"""
    valid = template.valid
    d = cv2.absdiff(cv2.cvtColor(board, cv2.COLOR_BGR2GRAY), template.template_gray)
    pct = params.get("pct", 99.7)
    min_area = params.get("min_area", 60)
    open_k = params.get("open_k", 3)
    max_aspect = params.get("max_aspect", 0)

    thr = np.percentile(d[valid], pct)
    m = (d > thr).astype(np.uint8) * 255
    m = cv2.bitwise_and(m, m, mask=valid.astype(np.uint8))
    if open_k > min(m.shape):
        raise ValueError("开运算核超过检测区短边")
    if open_k > 0:
        k = np.ones((open_k, open_k), np.uint8)
        m = cv2.morphologyEx(m, cv2.MORPH_OPEN, k)

    n, _, st, _ = cv2.connectedComponentsWithStats(m, connectivity=8)
    defects = []
    for i in range(1, n):
        x, y, w, h, area = st[i]
        if area < min_area:
            continue
        if max_aspect > 0:
            aspect = max(w, h) / max(min(w, h), 1)
            if aspect > max_aspect:
                continue
        defects.append({"x": int(x), "y": int(y), "w": int(w), "h": int(h),
                        "area": int(area), "cx": int(x + w // 2), "cy": int(y + h // 2)})

    # 分数：用差分峰值（屏蔽区外的最大差分值，归一化到阈值分位）
    return d, float(thr), float(d[valid].max()), defects


def diff_detect(template, image_path, out_dir, min_inliers=12, log=None):
    """检测一张原图，同时导出差分图、摆正图和缺陷框。"""
    name = os.path.splitext(os.path.basename(image_path))[0]
    img = imread_u(image_path)
    if img is None:
        return None, None
    board, q = template._align(img, min_inliers)
    if board is None:
        return None, None
    d, _, peak, defects = measure_diff(template, board, template.params)
    valid = template.valid
    verdict = "NG" if defects else "OK"

    # 可视化
    H, W = board.shape[:2]
    lo, hi = 0.0, float(np.percentile(d[valid], 99.9)) if valid.any() else 1.0
    heat = cv2.applyColorMap(np.clip((d - lo) / max(hi - lo, 1e-6) * 255, 0, 255).astype(np.uint8),
                             cv2.COLORMAP_JET)
    if template.shield_mask is not None:
        heat[template.shield_mask > 0] = (60, 60, 60)
    ov = board.copy()
    for dd in defects:
        cv2.rectangle(heat, (dd["x"], dd["y"]), (dd["x"] + dd["w"], dd["y"] + dd["h"]), (255, 255, 255), 2)
        cv2.rectangle(ov, (dd["x"], dd["y"]), (dd["x"] + dd["w"], dd["y"] + dd["h"]), (0, 0, 255), 2)
    label = "%s  %s  %d 缺陷" % (name, verdict, len(defects))
    cv2.putText(ov, label, (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6,
                (0, 0, 255) if verdict == "NG" else (0, 255, 0), 2, cv2.LINE_AA)

    crop_path = os.path.join(out_dir, name + "_crop.png")
    heat_path = os.path.join(out_dir, name + "_heatmap.jpg")
    ov_path = os.path.join(out_dir, name + "_overlay.jpg")
    imwrite_u(crop_path, board)
    imwrite_u(heat_path, heat)
    imwrite_u(ov_path, ov)

    return {
        "file": name, "n_defects": len(defects), "verdict": verdict,
        "score": round(peak, 4), "defects": defects, "error_px": q["error_px"],
        "crop_path": crop_path, "heat_path": heat_path, "overlay": ov_path,
    }, board


def infer_diff(template_dir, image_paths, out_dir, min_inliers=12, log=None):
    """批量差分推理。返回 (results, skipped)。"""
    def _log(msg):
        if log:
            log(msg)
        else:
            print(msg)

    os.makedirs(out_dir, exist_ok=True)
    tmpl = DiffTemplate(template_dir, log=log)
    results, skipped = [], []
    for p in image_paths:
        name = os.path.splitext(os.path.basename(p))[0]
        r, board = diff_detect(tmpl, p, out_dir, min_inliers, log)
        if r is None:
            skipped.append((name, "配准失败或读图失败"))
            _log("  跳过 %s" % name)
            continue
        results.append(r)
        _log("  %s -> %s 缺陷%d个 err=%.2fpx" % (name, r["verdict"], r["n_defects"], r["error_px"]))

    results.sort(key=lambda r: -r["n_defects"])
    with open(os.path.join(out_dir, "results.json"), "w", encoding="utf-8") as f:
        json.dump({"template_dir": template_dir, "results": results, "skipped": skipped},
                  f, ensure_ascii=False, indent=2)
    _log("完成：NG %d 张，OK %d 张，跳过 %d 张 -> %s" % (
        sum(1 for r in results if r["verdict"] == "NG"),
        sum(1 for r in results if r["verdict"] == "OK"),
        len(skipped), os.path.join(out_dir, "results.json")))
    return results, skipped
