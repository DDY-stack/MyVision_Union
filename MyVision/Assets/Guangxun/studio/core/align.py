# -*- coding: utf-8 -*-
"""
align.py —— 配准裁剪核心

把「任意分辨率的产线原图」通过 SIFT+RANSAC 单应配准到统一板坐标，
再按 ROI + 隔离带裁出标准检测区。产出尺寸固定，与产线原始分辨率无关。

用法：
    board = Board(name, ref_img, ref_json, roi_label, inset=33)
    crop, q = board.align(img)          # 配准+裁剪一张图
    ni, err = board.try_align_score(img)  # 只打分（用于版型自动识别）
"""
import os
import json
import numpy as np
import cv2

cv2.setNumThreads(8)


def imread_u(p):
    """读图（兼容中文路径）"""
    return cv2.imdecode(np.fromfile(p, dtype=np.uint8), cv2.IMREAD_COLOR)


def imwrite_u(p, img):
    """写图（兼容中文路径）"""
    ext = os.path.splitext(p)[1] or ".png"
    cv2.imencode(ext, img)[1].tofile(p)


def _order_quad(pts):
    """4 个角点按 左上/右上/右下/左下 排序（供透视变换用）"""
    pts = np.array(pts, dtype=np.float32).reshape(-1, 2)
    quad = np.zeros((4, 2), dtype=np.float32)
    s = pts.sum(axis=1)
    quad[0] = pts[np.argmin(s)]       # 左上：x+y 最小
    quad[2] = pts[np.argmax(s)]       # 右下：x+y 最大
    d = np.diff(pts, axis=1).ravel()
    quad[1] = pts[np.argmin(d)]       # 右上：y-x 最小
    quad[3] = pts[np.argmax(d)]       # 左下：y-x 最大
    return quad


def quad_from_poly(poly):
    """工作区多边形 -> 最小外接旋转矩形 4 角点(有序) + 摆正后尺寸(W,H)。

    芯片在画面里通常是斜放的，这里取多边形的最小外接旋转矩形，
    得到 4 个有序角点，配合 getPerspectiveTransform 就能把斜芯片摆正。
    若多边形恰好是轴对齐矩形，结果与旧逻辑一致（向后兼容）。
    """
    poly = np.array(poly, dtype=np.float32).reshape(-1, 2)
    if len(poly) < 3:
        raise RuntimeError("工作区至少需要 3 个顶点")
    if len(poly) == 3:
        x0, y0 = poly[:, 0].min(), poly[:, 1].min()
        x1, y1 = poly[:, 0].max(), poly[:, 1].max()
        quad = np.array([[x0, y0], [x1, y0], [x1, y1], [x0, y1]], np.float32)
        return quad, int(round(x1 - x0)), int(round(y1 - y0))
    box = cv2.boxPoints(cv2.minAreaRect(poly))
    quad = _order_quad(box)
    (tl, tr, br, bl) = quad
    w = max(np.hypot(br[0] - bl[0], br[1] - bl[1]), np.hypot(tr[0] - tl[0], tr[1] - tl[1]))
    h = max(np.hypot(tr[0] - br[0], tr[1] - br[1]), np.hypot(tl[0] - bl[0], tl[1] - bl[1]))
    return quad, int(round(w)), int(round(h))


def align_preview(img, poly):
    """UI 预览用：把原图按工作区多边形摆正。返回 (board_img, quad, W, H)"""
    quad, W, H = quad_from_poly(poly)
    dst = np.array([[0, 0], [W - 1, 0], [W - 1, H - 1], [0, H - 1]], np.float32)
    Mb = cv2.getPerspectiveTransform(quad, dst)
    board = cv2.warpPerspective(img, Mb, (W, H), flags=cv2.INTER_CUBIC, borderMode=cv2.BORDER_REPLICATE)
    return board, quad, W, H


class Board:
    """一个版型的配准参数：参考图 + 检测区 ROI + 隔离带"""

    def __init__(self, name, reference_image, reference_json, roi_label="detect", inset=33, work=1800):
        self.name = name
        self.inset = self._normalize_inset(inset)
        self.work = int(work)
        self.reference_image = reference_image
        self.reference_json = reference_json
        self.roi_label = roi_label
        self.ref_gray, self.quad_ref, self.W, self.H = self._load_board()
        self.crop_w = self.W - self.inset["left"] - self.inset["right"]
        self.crop_h = self.H - self.inset["top"] - self.inset["bottom"]

    @staticmethod
    def _normalize_inset(inset):
        """隔离带：dict{top,bottom,left,right} 或 int（四边统一）→ 四边 dict"""
        if isinstance(inset, dict):
            return {k: int(inset.get(k, 0)) for k in ("top", "bottom", "left", "right")}
        v = int(inset)
        return {"top": v, "bottom": v, "left": v, "right": v}

    def _load_board(self):
        with open(self.reference_json, encoding="utf-8") as f:
            d = json.load(f)
        poly = None
        for sh in d.get("shapes", []):
            if sh.get("label") == self.roi_label:
                poly = np.array(sh["points"], dtype=np.float32)
        if poly is None:
            raise RuntimeError("标注里找不到 label=%r 的 ROI：%s" % (self.roi_label, self.reference_json))
        self.roi_polygon = poly
        quad_ref, W, H = quad_from_poly(poly)
        ref = imread_u(self.reference_image)
        if ref is None:
            raise RuntimeError("参考图读不了：%s" % self.reference_image)
        rg = cv2.cvtColor(ref, cv2.COLOR_BGR2GRAY)
        return rg, quad_ref, W, H

    def _match_homography(self, g_ref, g_cur, ratio=0.75, min_inliers=12):
        sift = cv2.SIFT_create(nfeatures=20000)
        k1, d1 = sift.detectAndCompute(g_ref, None)
        k2, d2 = sift.detectAndCompute(g_cur, None)
        if d1 is None or d2 is None or len(k1) < 4 or len(k2) < 4:
            return None, 0, 0, -1.0
        knn = cv2.BFMatcher(cv2.NORM_L2).knnMatch(d2, d1, k=2)
        good = [m[0] for m in knn if len(m) == 2 and m[0].distance < ratio * m[1].distance]
        if len(good) < min_inliers:
            return None, len(good), 0, -1.0
        src = np.float32([k2[m.queryIdx].pt for m in good]).reshape(-1, 1, 2)
        dst = np.float32([k1[m.trainIdx].pt for m in good]).reshape(-1, 1, 2)
        H, mask = cv2.findHomography(src, dst, cv2.RANSAC, 2.5, maxIters=8000, confidence=0.999)
        if H is None:
            return None, len(good), 0, -1.0
        ni = int(mask.sum()) if mask is not None else 0
        if ni < min_inliers:
            return None, len(good), ni, -1.0
        inl = mask.ravel().astype(bool)
        src_i = src[inl].reshape(-1, 2)
        dst_i = dst[inl].reshape(-1, 2)
        ones = np.ones((src_i.shape[0], 1))
        proj = (H @ np.hstack([src_i, ones]).T).T
        proj = proj[:, :2] / proj[:, 2:3]
        err = np.linalg.norm(proj - dst_i, axis=1)
        return H, len(good), ni, float(np.median(err))

    def _homography_at_scale(self, g, min_inliers=12):
        """在缩略图尺度上求单应，返回 (Hm_full, ngood, ni, med_full)"""
        H0, W0 = g.shape
        s_ref = self.work / max(self.ref_gray.shape)
        s_cur = self.work / max(H0, W0)
        r_small = cv2.resize(self.ref_gray,
                             (int(round(self.ref_gray.shape[1] * s_ref)), int(round(self.ref_gray.shape[0] * s_ref))),
                             interpolation=cv2.INTER_AREA)
        c_small = cv2.resize(g, (int(round(W0 * s_cur)), int(round(H0 * s_cur))), interpolation=cv2.INTER_AREA)
        Hs, ngood, ni, med = self._match_homography(r_small, c_small, min_inliers=min_inliers)
        if Hs is None:
            return None, ngood, ni, -1.0
        Sc = np.diag([s_cur, s_cur, 1.0])
        Sr = np.diag([1.0 / s_ref, 1.0 / s_ref, 1.0])
        Hm = Sr @ Hs @ Sc
        return Hm, ngood, ni, med / s_ref

    def _reference_to_board(self):
        dst = np.array([[0, 0], [self.W - 1, 0], [self.W - 1, self.H - 1], [0, self.H - 1]], np.float32)
        return cv2.getPerspectiveTransform(self.quad_ref, dst)

    def _warp_full(self, img, min_inliers=12):
        """一次配准输出完整摆正图，主参考图可直接应用参考到板坐标矩阵。"""
        gray = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
        matrix = self._reference_to_board()
        if not np.array_equal(gray, self.ref_gray):
            match, _, count, _ = self._homography_at_scale(gray, min_inliers=min_inliers)
            if match is None:
                raise RuntimeError(f"构建模板时配准失败，内点 {count}，要求至少 {min_inliers}")
            matrix = matrix @ match
        return cv2.warpPerspective(img, matrix, (self.W, self.H), flags=cv2.INTER_CUBIC,
                                   borderMode=cv2.BORDER_REPLICATE)

    def _roi_mask(self, H, W):
        """生成 ROI 掩膜（板坐标，检测区=255，其余=0），基于参考图标注的 ROI 多边形。"""
        mask = np.zeros((H, W), np.uint8)
        # 标注顶点在参考原图上，须按与摆正图相同的单应变换映射；保留非矩形 ROI。
        pts = cv2.perspectiveTransform(self.roi_polygon[None], self._reference_to_board())
        pts = np.rint(pts).astype(np.int32).reshape(-1, 1, 2)
        cv2.fillPoly(mask, [pts], 255)
        return mask

    def _warp_and_crop(self, img, Hm):
        M = self._reference_to_board() @ Hm
        board = cv2.warpPerspective(img, M, (self.W, self.H), flags=cv2.INTER_CUBIC, borderMode=cv2.BORDER_REPLICATE)
        crop = board[self.inset["top"]:self.H - self.inset["bottom"],
                     self.inset["left"]:self.W - self.inset["right"]]
        return crop

    def try_align_score(self, img):
        """只配准打分（不裁剪），用于版型自动识别。返回 (inliers, error_px)"""
        g = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
        Hm, ngood, ni, med = self._homography_at_scale(g)
        if Hm is None:
            return 0, float("inf")
        return ni, med

    def align(self, img):
        """配准 + 裁剪一张原图。返回 (crop, quality)；失败返回 (None, quality)。
        quality = {'good':匹配数, 'inliers':内点数, 'error_px':重投影误差}"""
        g = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
        Hm, ngood, ni, med = self._homography_at_scale(g)
        q = {"good": ngood, "inliers": ni, "error_px": round(med, 3) if med >= 0 else -1.0}
        if Hm is None:
            return None, q
        crop = self._warp_and_crop(img, Hm)
        return crop, q


def detect_board(img, boards):
    """版型自动识别：对每个版型试配准，选内点数最多（并列则误差小）的那个。返回 (board, score) 或 (None, 0)"""
    best_board, best_score, best_err = None, 0, float("inf")
    for b in boards:
        ni, err = b.try_align_score(img)
        if ni > best_score or (ni == best_score and err < best_err):
            best_board, best_score, best_err = b, ni, err
    return best_board, best_score
