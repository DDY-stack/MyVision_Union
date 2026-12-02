# -*- coding: utf-8 -*-
"""
cocjiban_register.py —— COCJIBAN（极板）配准 + 裁剪核心

COCJIBAN 极板无夹具，整板会「平移 + 旋转」漂移，且**上下两个长矩形不严格平行**
（实测相对角度 0.2°~1°）。若用一个全局角度摆正整张图，只能让其中一个矩形精确
水平，另一个会残留 0.2°~0.5° 角度，在 843px 宽的芯片框上产生 7~15px 垂直偏差。
所以对齐在线端 HALCON 的做法：**每个长矩形分别检测角度、分别绕自身质心摆正**。

流程（每张图）：
    1. detect_rects：R 通道 Otsu -> 闭运算连通域分离上下两个长矩形，
       对每个矩形区域单独做霍夫长边检测，得到各自 (中心 cx,cy + 角度 theta)。
    2. rectify_rect：绕矩形质心旋转 theta 摆正整图，再裁剪出该矩形区域小图
       （含 margin 边距），得到 (crop, 质心在 crop 中的坐标)。
    3. 检测区中心 = 质心 + 标定偏移（offset，在各自摆正图坐标系），
       再用整块检测区灰度模板做 NCC(±search) 精修，补偿贴片偏差 δ。

对标 pd_register.py 的 PDRegister：一个 CocjibanRegister 实例 = 一套配准参数
（参考图 + 2 检测区框（各自摆正图坐标）+ NCC 搜索窗/阈值/边距）。
"""
import os

import numpy as np
import cv2

from .align import imread_u, imwrite_u

cv2.setNumThreads(8)

IMG_EXTS = (".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff")

# 摆正后裁剪矩形小图的边距（px），UI 与核心共用。
# 四元组 (top, bottom, left, right)。bottom 取小值(30)是为了不把「下芯片顶部游离的
# 键合点排」裁进上窗口——键合点排在矩形 bbox 下方约 46px 处，bottom=30 < 46 即排除，
# 避免标注时上下窗口内容串扰。上/左/右仍用 120 覆盖 NCC 搜索窗(±100px)余量。
MARGIN = (120, 30, 120, 120)


def scan_images(folder):
    out = []
    if not os.path.isdir(folder):
        return out
    for f in os.listdir(folder):
        if f.lower().endswith(IMG_EXTS):
            out.append(os.path.join(folder, f))
    return sorted(out)


def board_binary(img):
    """R 通道 Otsu 二值化：金板在 R 通道亮、背景暗，Otsu 把金板整体提出。"""
    B, G, R = cv2.split(img)
    _, binimg = cv2.threshold(R, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
    return binimg


def long_edge_angle(binimg, min_len=800):
    """霍夫直线检长边，返回长度加权中位角度（度）。检不到返回 None。

    min_len 是绝对像素阈值（当前视野长边约 1800px）；视野变宽导致长边跌破该值时
    需要下调，这是「离线端缺 shape model 尺度鲁棒性」的已知短板（见交接说明）。
    """
    k = np.ones((3, 3), np.uint8)
    boundary = cv2.dilate(binimg, k) - binimg
    lines = cv2.HoughLinesP(boundary, 1, np.pi / 720, threshold=200,
                            minLineLength=min_len, maxLineGap=50)
    if lines is None:
        return None
    # 兼容不同 cv2/numpy 版本返回 shape：(N,1,4) 或 (N,4)
    lines = lines.reshape(-1, 4)
    angs, lens = [], []
    for x1, y1, x2, y2 in lines:
        angs.append(np.degrees(np.arctan2(y2 - y1, x2 - x1)))
        lens.append(np.hypot(x2 - x1, y2 - y1))
    angs, lens = np.array(angs), np.array(lens)
    m = np.abs(angs) < 30
    angs, lens = angs[m], lens[m]
    if len(angs) == 0:
        return None
    order = np.argsort(angs)
    cw = np.cumsum(lens[order])
    return float(angs[order][cw.searchsorted(cw[-1] / 2)])


def detect_rects(img):
    """检测两个长矩形的中心 + 各自长边角度（原图坐标），按 y 升序（上矩形在前）。

    返回 [(cx, cy, theta, x, y, w, h), ...]；少于 2 个返回空列表。
    (cx,cy) 为连通域质心，(x,y,w,h) 为闭运算连通域外接框，theta 为该矩形长边角度。
    """
    binimg = board_binary(img)
    k = cv2.getStructuringElement(cv2.MORPH_RECT, (15, 15))
    closed = cv2.morphologyEx(binimg, cv2.MORPH_CLOSE, k)
    n, lab, stats, cent = cv2.connectedComponentsWithStats(closed, 8)
    cands = sorted([(int(stats[i, 4]), i) for i in range(1, n)], reverse=True)[:2]
    rects = []
    for area, i in cands:
        cx, cy = float(cent[i][0]), float(cent[i][1])
        x, y, w, h = int(stats[i, 0]), int(stats[i, 1]), int(stats[i, 2]), int(stats[i, 3])
        # 该矩形区域单独测长边角度（而非全局折中）
        sub = binimg[y:y + h, x:x + w]
        theta = long_edge_angle(sub)
        if theta is None:
            theta = long_edge_angle(binimg) or 0.0
        rects.append((cx, cy, theta, x, y, w, h))
    rects.sort(key=lambda r: r[1])
    return rects


def _margins(margin):
    """把 margin 规整成 (top, bottom, left, right)。int 视为四边对称，list/tuple 按序拆。"""
    if isinstance(margin, (int, float)):
        m = int(margin)
        return (m, m, m, m)
    mt, mb, ml, mr = margin
    return (int(mt), int(mb), int(ml), int(mr))


def rectify_rect(img, rect, margin=MARGIN):
    """绕矩形质心摆正 + 裁剪出该矩形区域小图。

    margin 可为 int（四边对称）或 (top, bottom, left, right)（非对称）。
    返回 (crop, center_in_crop)：crop 为摆正后裁剪出的矩形小图（含边距），
    center_in_crop 为矩形质心在 crop 中的坐标 (x, y)。
    """
    mt, mb, ml, mr = _margins(margin)
    cx, cy, theta, x, y, w, h = rect
    H, W = img.shape[:2]
    M = cv2.getRotationMatrix2D((cx, cy), theta, 1.0)
    # 旋转后整图范围（扩展画布，保证矩形不丢）
    corners = np.array([[0, 0], [W, 0], [W, H], [0, H]], dtype=np.float32)
    ct = cv2.transform(corners.reshape(-1, 1, 2), M).reshape(-1, 2)
    minx, miny = ct[:, 0].min(), ct[:, 1].min()
    nW = int(ct[:, 0].max() - minx)
    nH = int(ct[:, 1].max() - miny)
    M2 = M.copy()
    M2[0, 2] -= minx
    M2[1, 2] -= miny
    rec = cv2.warpAffine(img, M2, (nW, nH), flags=cv2.INTER_CUBIC, borderValue=0)
    # 质心在新图坐标
    cnew = cv2.transform(np.array([[cx, cy]], dtype=np.float32).reshape(-1, 1, 2), M2).reshape(2)
    rcx, rcy = float(cnew[0]), float(cnew[1])
    # 裁剪矩形区域（摆正后长边水平，宽高约 w,h，加非对称边距）
    x0 = max(0, int(rcx - w / 2 - ml))
    y0 = max(0, int(rcy - h / 2 - mt))
    x1 = min(nW, int(rcx + w / 2 + mr))
    y1 = min(nH, int(rcy + h / 2 + mb))
    crop = rec[y0:y1, x0:x1]
    center_in_crop = (rcx - x0, rcy - y0)
    return crop, center_in_crop


def rectify_matrix(img_shape, theta):
    """旋转摆正矩阵 + 摆正后画布尺寸（绕图中心旋转，含边框扩展，不裁内容）。
    保留兼容旧脚本（全局摆正）；新流程用 rectify_rect 分别摆正。"""
    H, W = img_shape[:2]
    center = (W / 2, H / 2)
    M = cv2.getRotationMatrix2D(center, theta, 1.0)
    cos, sin = abs(M[0, 0]), abs(M[0, 1])
    nW = int(W * cos + H * sin)
    nH = int(W * sin + H * cos)
    M[0, 2] += nW / 2 - center[0]
    M[1, 2] += nH / 2 - center[1]
    return M, (nW, nH)


def rectify(img, M, size):
    return cv2.warpAffine(img, M, size, flags=cv2.INTER_CUBIC, borderValue=0)


def detect_rects_center(binimg, topk=2):
    """闭运算后连通域找面积最大的 topk 个连通块（金板上下两个长矩形），
    返回 [(cx, cy, w, h), ...] 按 y 升序（上矩形在前）。保留兼容旧脚本。"""
    k = cv2.getStructuringElement(cv2.MORPH_RECT, (15, 15))
    closed = cv2.morphologyEx(binimg, cv2.MORPH_CLOSE, k)
    n, lab, stats, cent = cv2.connectedComponentsWithStats(closed, 8)
    cands = sorted([(int(stats[i, 4]), i) for i in range(1, n)], reverse=True)[:topk]
    rects = []
    for area, i in cands:
        cx, cy = cent[i]
        x, y, w, h = int(stats[i, 0]), int(stats[i, 1]), int(stats[i, 2]), int(stats[i, 3])
        rects.append((cx, cy, w, h))
    rects.sort(key=lambda r: r[1])
    return rects


class CocjibanRegister:
    """COCJIBAN 配准参数：参考图 + 2 个检测区框（各自摆正图坐标）。

    cfg = config["cocjiban"]["register"]：
        reference_image  参考图绝对路径
        boxes            [[x0,y0,x1,y1], ...] 2 个芯片检测区框（分别在上下矩形摆正图里）
        search           NCC 精修搜索半窗（px），默认 100
        score_th         低于此分不精修、保持固定偏移，默认 0.55
        margin           摆正后裁剪矩形小图边距，int 或 [上,下,左,右]，默认 MARGIN

    注意：boxes 是「各自摆正图」坐标（UI 分别摆正两个矩形后，各画 1 个框），
    offset = 框中心 - 该矩形质心（都在同一张摆正小图坐标系里）。
    """

    def __init__(self, cfg):
        self.reference_image = cfg["reference_image"]
        boxes = [[int(v) for v in b] for b in cfg["boxes"]]
        if len(boxes) < 2:
            raise RuntimeError("需要标 2 个检测区框（上芯片 detect_area1 / 下芯片 detect_area2）")
        # 约定顺序：[上芯片框, 下芯片框]，与 detect_rects 返回的上/下矩形一一对应。
        # 两个框分别在两张独立摆正小图里，y 坐标不可比，故不能按 y 排序。
        self.boxes = boxes
        self.search = int(cfg.get("search", 100))
        self.score_th = float(cfg.get("score_th", 0.55))
        self.margin = _margins(cfg.get("margin", MARGIN))

        ref = imread_u(self.reference_image)
        if ref is None:
            raise RuntimeError("参考图读不了：%s" % self.reference_image)
        self._calibrate(ref)

    def _calibrate(self, ref):
        """在参考图上标定：两个矩形各自角度 + offsets/sizes/tpls（检测区几何 + NCC 模板）。"""
        rects = detect_rects(ref)
        if len(rects) < 2:
            raise RuntimeError("参考图找不到两个长矩形（金板），无法标定")
        self.thetas = [r[2] for r in rects]
        self.offsets = []
        self.sizes = []
        self.tpls = []
        for i, b in enumerate(self.boxes):
            crop, center = rectify_rect(ref, rects[i], self.margin)
            g = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY).astype(np.float32)
            g = cv2.normalize(g, None, 0, 1, cv2.NORM_MINMAX)
            x0, y0, x1, y1 = b
            bx, by = (x0 + x1) / 2.0, (y0 + y1) / 2.0
            bw, bh = x1 - x0, y1 - y0
            self.offsets.append((bx - center[0], by - center[1]))
            self.sizes.append((bw, bh))
            self.tpls.append(g[y0:y0 + bh, x0:x0 + bw])

    def align_and_crop(self, img, *, require_full_boxes=False):
        """配准 + 裁剪一张原图（每个矩形分别摆正）。

        返回 (crops, montage, boxes_montage, info)；
        失败返回 (None, None, None, info)。
          crops:          list[np.ndarray]，2 个芯片块（尺寸 = sizes[i]）
          montage:        2 个摆正后矩形小图上下拼接的合成图（供叠加可视化）
          boxes_montage:  2 个框在 montage 坐标系里的坐标（含 NCC 精修偏移）
          info:           {"theta": [上角度, 下角度], "scores", "dxy"}；
                          require_full_boxes 时检查完整取样范围并返回原图 input_boxes。
        """
        rects = detect_rects(img)
        if len(rects) < 2:
            return None, None, None, {"reason": "长矩形<2", "theta": None}
        crops, rect_crops, boxes, scores, dxys = [], [], [], [], []
        input_boxes = []
        for i, (w, h) in enumerate(self.sizes):
            crop, center = rectify_rect(img, rects[i], self.margin)
            g = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY).astype(np.float32)
            g = cv2.normalize(g, None, 0, 1, cv2.NORM_MINMAX)
            tpl = self.tpls[i]
            cxc = center[0] + self.offsets[i][0]
            cyc = center[1] + self.offsets[i][1]
            bx0 = int(cxc - w / 2)
            by0 = int(cyc - h / 2)
            # NCC 精修（±search 半窗），补偿贴片偏差 δ
            x0 = max(0, bx0 - self.search)
            y0 = max(0, by0 - self.search)
            x1 = min(g.shape[1], bx0 + w + self.search)
            y1 = min(g.shape[0], by0 + h + self.search)
            roi = g[y0:y1, x0:x1]
            dx, dy, score = 0.0, 0.0, -1.0
            if roi.shape[0] >= h and roi.shape[1] >= w:
                res = cv2.matchTemplate(roi, tpl, cv2.TM_CCOEFF_NORMED)
                _, score, _, loc = cv2.minMaxLoc(res)
                dx = (x0 + loc[0]) - bx0
                dy = (y0 + loc[1]) - by0
            if score < self.score_th:
                dx, dy = 0.0, 0.0  # 低分不精修，保持固定偏移
            cx2, cy2 = cxc + dx, cyc + dy
            x0c, y0c = int(round(cx2 - w / 2)), int(round(cy2 - h / 2))
            if require_full_boxes:
                if not (0 <= x0c and x0c + w <= crop.shape[1] and
                        0 <= y0c and y0c + h <= crop.shape[0]):
                    return None, None, None, {"reason": f"芯片 {i + 1} 子区超出摆正裁图边界"}
                corners = np.array([[x0c, y0c], [x0c+w-1, y0c],
                                    [x0c+w-1, y0c+h-1], [x0c, y0c+h-1]], dtype=np.float64)
                cx, cy, theta = rects[i][:3]
                inverse_rotation = cv2.getRotationMatrix2D((0, 0), -theta, 1)[:, :2]
                polygon = (corners - center) @ inverse_rotation.T + [cx, cy]
                # rectify_rect rotates onto an expanded canvas with black padding.
                # A box can fit that canvas yet require pixels outside the original image.
                limit = np.array([img.shape[1] - 1, img.shape[0] - 1])
                tolerance = 1e-4  # rectify_rect stores the projected center as float32.
                if not np.all((polygon >= -tolerance) & (polygon <= limit + tolerance)):
                    return None, None, None, {"reason": f"芯片 {i + 1} 子区超出输入图像边界"}
                input_boxes.append(np.clip(polygon, 0, limit))
            x0c, y0c = max(0, x0c), max(0, y0c)
            patch = crop[y0c:y0c + h, x0c:x0c + w]
            if patch.shape[:2] != (h, w):
                patch = cv2.resize(patch, (w, h), interpolation=cv2.INTER_CUBIC)
            crops.append(patch)
            rect_crops.append(crop)
            boxes.append([x0c, y0c, x0c + w, y0c + h])
            scores.append(score)
            dxys.append((dx, dy))
        montage, boxes_m = self._montage(rect_crops, boxes)
        info = {"theta": [r[2] for r in rects], "scores": scores, "dxy": dxys}
        if require_full_boxes:
            info["input_boxes"] = input_boxes
        return crops, montage, boxes_m, info

    @staticmethod
    def _montage(rect_crops, boxes):
        """上下拼接两个摆正图，框坐标转成 montage 坐标。"""
        sep = 8
        W = max(c.shape[1] for c in rect_crops)
        H = sum(c.shape[0] for c in rect_crops) + sep * (len(rect_crops) - 1)
        canvas = np.full((H, W, 3), 30, np.uint8)
        y = 0
        boxes_m = []
        for c, b in zip(rect_crops, boxes):
            canvas[y:y + c.shape[0], :c.shape[1]] = c
            boxes_m.append([b[0], b[1] + y, b[2], b[3] + y])
            y += c.shape[0] + sep
        return canvas, boxes_m


def _crop_folder(reg, folder, out_dir, log):
    """裁剪单个文件夹：folder 下每张原图 -> 2 芯片块，落盘 out_dir。

    返回 (n_out, n_ok, n_fail)。
    """
    files = scan_images(folder)
    os.makedirs(out_dir, exist_ok=True)
    n_out = n_ok = n_fail = 0
    for p in files:
        stem = os.path.splitext(os.path.basename(p))[0]
        img = imread_u(p)
        if img is None:
            log("  读图失败: %s" % stem)
            n_fail += 1
            continue
        crops, _, _, info = reg.align_and_crop(img)
        if crops is None:
            log("  %s 配准失败（%s）" % (stem, info.get("reason", "未知")))
            n_fail += 1
            continue
        for i, c in enumerate(crops, 1):
            imwrite_u(os.path.join(out_dir, "%s_area%d.png" % (stem, i)), c)
            n_out += 1
        th = info["theta"]
        s = info["scores"]
        log("  %s theta=[%.2f°, %.2f°] NCC=[%.3f, %.3f]" % (stem, th[0], th[1], s[0], s[1]))
        n_ok += 1
    return n_out, n_ok, n_fail


def batch_crop(reg, src_folder, out_dir, log=None):
    """批量配准裁剪：src_folder 每张原图 -> 2 芯片块，落盘 out_dir。

    - 若 src_folder 下存在 OK/NG 子目录，则分级处理：OK 裁进 out_dir/OK，
      NG 裁进 out_dir/NG。
    - 否则处理 src_folder 下所有图片，落盘 out_dir 根。
    返回 (n_out, n_ok, n_fail)。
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
            n2, ok2, fail2 = _crop_folder(reg, sub, os.path.join(out_dir, tag), _log)
            n_out += n2
            n_ok += ok2
            n_fail += fail2
        _log("批量配准裁剪完成：%d 张成功，%d 张失败，共裁出 %d 个芯片块 -> %s（OK/NG 分级）"
             % (n_ok, n_fail, n_out, out_dir))
        return n_out, n_ok, n_fail
    n_out, n_ok, n_fail = _crop_folder(reg, src_folder, out_dir, _log)
    _log("批量配准裁剪完成：%d 张成功，%d 张失败，共裁出 %d 个芯片块 -> %s"
         % (n_ok, n_fail, n_out, out_dir))
    return n_out, n_ok, n_fail
