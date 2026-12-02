"""AN1 银胶推理。标定数据随对应元件模板离线携带。"""
import hashlib
from collections import Counter
from pathlib import Path

import cv2
import numpy as np

DEFAULT_AREA = 200
MIN_AREA = 100
MAX_AREA = 800


def profile_path(template_path):
    return Path(template_path).with_suffix(".silver.npz")


def half(im):
    return cv2.resize(im, None, fx=.5, fy=.5, interpolation=cv2.INTER_AREA)


def pcb_blobs(aligned, mask, envelope):
    obs = half(aligned)
    val = obs.min(axis=2).astype(np.int16)
    peak = obs.max(axis=2)
    evidence = ((mask > 0) & (val >= 132) & (val >= .64 * peak) &
                (val - envelope.astype(np.int16) >= 42)).astype(np.uint8)
    # Join close flecks but count only original foreground pixels.
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    blobs = cv2.morphologyEx(evidence, cv2.MORPH_CLOSE, kernel)
    n, labels, stats, _ = cv2.connectedComponentsWithStats(blobs)
    counts = np.bincount(labels.ravel(), weights=evidence.ravel(), minlength=n)
    items = []
    for i in range(1, n):
        x, y, w, h, _ = stats[i]
        if counts[i] >= 70 and min(w, h) >= 6 and counts[i] / (w*h) >= .08:
            items.append(dict(box=[int(v*2) for v in (x, y, x+w, y+h)],
                              area_px=int(counts[i])*4))
    return sorted(items, key=lambda item: -item["area_px"])


def line_score(img, poly):
    # Rectify each marked band into an upright strip (long axis down).
    q = np.float32(poly)
    if np.linalg.norm(q[1]-q[0]) > np.linalg.norm(q[3]-q[0]):
        q = q[[1,2,3,0]]
    width = round(float(np.linalg.norm(q[1]-q[0])))
    height = round(float(np.linalg.norm(q[3]-q[0])))
    border = 24
    dst = np.float32([[border,0],[border+width-1,0],[border+width-1,height-1],[border,height-1]])
    H = cv2.getPerspectiveTransform(q,dst)
    patch = cv2.warpPerspective(img,H,(width+2*border,height))
    lum = cv2.GaussianBlur(patch.min(2),(5,5),1.2)
    # Transverse top-hat suppresses broad bright metal; small lateral tolerance permits waviness.
    background = cv2.morphologyEx(lum,cv2.MORPH_OPEN,np.ones((1,31),np.uint8))
    contrast = cv2.dilate(cv2.subtract(lum,background),np.ones((1,9),np.uint8))
    contrast = contrast[:,border:border+width]
    # A streak must stay bright across multiple successive sections, even between pins.
    section = 12
    count = height//section
    blocks = np.median(contrast[:count*section].reshape(count,section,width),axis=1)
    # Min of the middle four sections (allow one interruption or one low endpoint).
    best_score = -1
    best_point = (0, 0)
    for idx in range(count-4):
        rank = np.sort(blocks[idx:idx+5],axis=0)[1]
        col = int(np.argmax(rank))
        if rank[col] > best_score:
            best_score = float(rank[col])
            best_point = (col + border, idx * section)
    col, y = best_point
    points = np.float32([[[col, y], [col, min(height-1, y+section*5-1)]]])
    segment = cv2.perspectiveTransform(points, np.linalg.inv(H))[0].round().astype(int)
    return best_score, segment.tolist()


def local_difference(reference, observed, polygons):
    # Align the package as a whole. Permit translation and small in-plane rotation.
    def gray(image):
        return cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)

    warp = np.eye(2, 3, dtype=np.float32)
    corr, warp = cv2.findTransformECC(gray(reference), gray(observed), warp,
                                      cv2.MOTION_EUCLIDEAN,
                                      (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 80, 1e-5))
    h, w = reference.shape[:2]
    obs = cv2.warpAffine(observed, warp, (w, h), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP)
    base = cv2.GaussianBlur(reference.min(axis=2), (3, 3), 0)
    val = cv2.GaussianBlur(obs.min(axis=2), (3, 3), 0)
    # A normal lead or metal face can shift a few pixels even after local alignment.
    envelope = cv2.dilate(base, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7)))
    excess = val.astype(np.int16) - envelope.astype(np.int16)
    evidence = ((excess >= 24) & (val >= 64)).astype(np.uint8)
    measures = []
    for poly in polygons:
        band = np.zeros_like(base)
        cv2.fillConvexPoly(band, poly, 1)
        part = evidence & band
        # Count the actual excess pixels inside each linked neighborhood.
        joined = cv2.dilate(part, np.ones((5, 5), np.uint8))
        n, ids = cv2.connectedComponents(joined)
        sizes = np.bincount(ids[part > 0], minlength=n)
        area = int(sizes[1:].max(initial=0))
        outline = []
        if area:
            # Map the strongest linked cluster from the clean crop back to the observed crop.
            pixels = cv2.findNonZero(np.uint8((ids == sizes[1:].argmax()+1) & (part > 0)))
            hull = cv2.convexHull(pixels).astype(np.float32)
            outline = cv2.transform(hull, warp)[:, 0].round().astype(int)
        measures.append((area, outline))
    return float(corr), measures


def extent(points):
    arr = np.asarray(points)
    return [*arr.min(axis=0).tolist(), *(arr.max(axis=0) + 1).tolist()]


class SilverProfile:
    def __init__(self, template_path):
        with np.load(profile_path(template_path), allow_pickle=False) as data:
            if data["version"].item() != 1:
                raise ValueError("未知的银胶标定版本")
            self.key = data["template_sha256"].item()
            if hashlib.sha256(Path(template_path).read_bytes()).hexdigest() != self.key:
                raise ValueError("银胶标定与当前元件模板不匹配")
            self.mask = data["pcb_mask"]
            self.envelope = data["pcb_envelope"]
            self.polygons = data["polygons"]
            self.limits = data["limits"].tolist()
            self.crop = data["crop"].tolist()
            self.clean = data["clean"]
            self.size = tuple(data["board_shape"].tolist())

    def measure(self, aligned, valid=None):
        if aligned.shape[:2] != self.size:
            raise ValueError("银胶标定与摆正图尺寸不符")
        mask = self.mask
        if valid is not None:
            mask = mask & (half(valid) == 255)
        blobs = pcb_blobs(aligned, mask, self.envelope)
        edges = []
        for number, poly in enumerate(self.polygons, 1):
            x, y, r, b = box = extent(poly)
            visible = valid is None or np.all(valid[y:b, x:r] == 255)
            score, segment = line_score(aligned, poly) if visible else (0., [])
            edges.append(dict(position=number, box=box, score=score, segment=segment,
                              limit=self.limits[number-1], area=None,
                              issue="" if visible else "边缘检测区未完整入镜"))
        x, y, r, b = self.crop
        offset = np.int32([x, y])
        local_polys = self.polygons[4:] - offset
        corr = None
        try:
            corr, measures = local_difference(self.clean, aligned[y:b, x:r], local_polys)
        except cv2.error:
            measures = []
        for index, edge in enumerate(edges[4:]):
            if corr is None or not np.isfinite(corr) or corr < .80:
                edge["issue"] = "灰色元件局部配准不足"
            elif not edge["issue"]:
                edge["area"], outline = measures[index]
                if len(outline):
                    edge["outline"] = (outline + offset).tolist()
        if corr is not None and not np.isfinite(corr):
            corr = None
        return dict(blobs=blobs, edges=edges, local_correlation=corr)


def edge_call(edge, area_limit):
    if not MIN_AREA <= area_limit <= MAX_AREA:
        raise ValueError("银胶灵敏度超出范围")
    if edge["issue"]:
        return edge["issue"]
    # Large connected deposits and pronounced ridges remain active at every setting.
    line_factor = min(1.5, max(.75, (area_limit / DEFAULT_AREA) ** .5))
    if edge["score"] >= edge["limit"] * line_factor:
        return "元件边缘连续亮痕"
    if edge["area"] is not None and edge["area"] >= area_limit:
        return "元件边缘银胶候选"
    return ""


def apply_inspection(result, evidence=None, area_limit=DEFAULT_AREA):
    """Build binary UI/export rows; preserve original component decisions for review."""
    rows = []
    for component in result["rows"]:
        row = dict(component, original_status=component["status"])
        if row["status"] == "REVIEW":
            row["status"] = "NG_CANDIDATE"
        rows.append(row)
    extra = {}
    if evidence is not None:
        for number, blob in enumerate(evidence["blobs"], 1):
            rows.append(dict(roi_id=f"W{number}", box=blob["box"], status="NG_CANDIDATE",
                             reason=f"PCB 银胶或异物候选，差异面积 {blob['area_px']} px",
                             defect_type_candidate="pcb_deposit"))
        for edge in evidence["edges"]:
            reason = edge_call(edge, area_limit)
            if reason:
                rows.append(dict(roi_id=f"E{edge['position']}", box=edge["box"], status="NG_CANDIDATE",
                                 reason=reason, defect_type_candidate="edge_measurement" if edge["issue"] else "edge_deposit"))
        extra["silver"] = dict(evidence, area_limit=area_limit)
    counts = dict(Counter(row["status"] for row in rows))
    return dict(result, original_status=result["status"], rows=rows, counts=counts,
                status="NG" if counts.get("NG_CANDIDATE") else "OK", **extra)
