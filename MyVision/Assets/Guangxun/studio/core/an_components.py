"""可离线移动的 AN 视图模板和逐元件检测。框坐标统一使用主参考图坐标系。"""
from __future__ import annotations

import hashlib
import json
import re
from collections import Counter
from pathlib import Path
from tempfile import NamedTemporaryFile

import cv2
import numpy as np

from .an_features import (body_bounds, extract_features, green_field, normalized_gray,
                          robust_stats, score_row)
from .an_registration import read_image, register
from .front_registration import register_front

FRONT_VIEWS = ("DIANQIYUANJIAN1", "DIANQIYUANJIAN2")
VIEWS = ("AN1", "AN2", "AN3", *FRONT_VIEWS)
FORMAT = "bmdianqiyuanjian-v8-1"
BOARD_FORMAT = "bmdianqiyuanjian-board-v1"
SETTINGS = dict(feature_count=8000, feature_ratio=0.72, analysis_max_dimension=1946,
                ransac_error_fraction_of_diagonal=0.001)
METRICS = ("green_fraction", "template_diff", "edge_density", "shift_magnitude_fraction",
           "body_gray_mean", "outside_low_green_fraction")
STATUS = {"NG_CANDIDATE": "NG", "REVIEW": "复核", "OK_CANDIDATE": "OK"}
TYPES = {"missing": "缺失", "shifted_beside": "靠在一侧", "side_laid": "侧躺",
         "damaged_scattered": "破损乱摆"}


def read_boxes(path, view, size):
    doc = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    return parse_boxes(doc, view, size)


def parse_boxes(doc, view, size):
    width, height = size
    if doc.get("imageWidth", width) != width or doc.get("imageHeight", height) != height:
        raise ValueError("标注尺寸与主参考图不一致")
    boxes = []
    ids = set()
    for index, shape in enumerate(doc["shapes"], 1):
        if shape.get("label") != "component":
            continue
        points = np.asarray(shape["points"], np.float32)
        if (shape.get("shape_type") != "rectangle" or points.shape not in ((2, 2), (4, 2))
                or not np.isfinite(points).all()):
            raise ValueError(f"第 {index} 个 component 需要矩形坐标")
        x1, y1 = np.floor(points.min(axis=0)).astype(int)
        x2, y2 = np.ceil(points.max(axis=0)).astype(int)
        if not (0 <= x1 < x2 <= width and 0 <= y1 < y2 <= height and min(x2-x1, y2-y1) >= 4):
            raise ValueError(f"第 {index} 个矩形太小或超出了参考图")
        roi_id = (shape.get("description") or "").strip()
        if re.fullmatch(r"(AN[123]|DIANQIYUANJIAN[12])-P\d+", roi_id) and not roi_id.startswith(view + "-"):
            raise ValueError(f"{roi_id} 与所选视图 {view} 不一致")
        if not re.fullmatch(view + r"-P\d+", roi_id):
            roi_id = f"{view}-P{index:04d}"
        if roi_id in ids:
            raise ValueError(f"元件编号重复：{roi_id}")
        ids.add(roi_id)
        boxes.append(dict(roi_id=roi_id, box=list(map(int, (x1, y1, x2, y2)))))
    if not boxes:
        raise ValueError("标注文件没有 component 矩形")
    return boxes


def board_frame(marks, size):
    """将四点摆成水平矩形，并保留四点外仍在画面中的元件。"""
    if not marks:
        return np.eye(3), tuple(size)
    w, h = size
    p = np.asarray(marks, np.float32)
    if (p.shape != (4, 2) or not np.isfinite(p).all() or np.any(p < 0)
            or np.any(p > [w-1, h-1]) or not cv2.isContourConvex(p)
            or cv2.contourArea(p, oriented=True) <= 0
            or p[0:2, 1].mean() >= p[2:4, 1].mean()
            or p[[0, 3], 0].mean() >= p[[1, 2], 0].mean()):
        raise ValueError("请依左上、右上、右下、左下顺序点选四个分开的参考点")
    edges = np.linalg.norm(np.roll(p, -1, axis=0) - p, axis=1)
    bw, bh = (edges[:2] + edges[2:]) / 2
    dst = np.float32([[0, 0], [bw, 0], [bw, bh], [0, bh]])
    matrix = cv2.getPerspectiveTransform(p, dst)
    corners = np.float64([[0, 0, 1], [w-1, 0, 1], [w-1, h-1, 1], [0, h-1, 1]]) @ matrix.T
    if np.any(corners[:, 2] * corners[0, 2] <= 0):
        raise ValueError("四点向外投影不稳定，请选择分布更广的参考点")
    xy = corners[:, :2] / corners[:, 2:]
    low, high = np.floor(xy.min(0)), np.ceil(xy.max(0))
    extent = high - low + 1
    if not np.isfinite(extent).all() or extent.prod() > w*h*3 or max(extent) > 3*max(size):
        raise ValueError("摆正后的画面畸变过大，请检查点序和四点位置")
    move = np.eye(3)
    move[:2, 2] = -low
    return move @ matrix, tuple(map(int, extent))


def load_layout(path, view, reference):
    doc = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    layout = doc.get("an_board")
    marks = []
    if layout is not None:
        if (layout.get("format") != BOARD_FORMAT or layout.get("view") != view
                or layout.get("source_sha256") != hashlib.sha256(reference).hexdigest()):
            raise ValueError("标注与当前视图或主参考图不匹配")
        marks = layout["marks"]
    _, size = board_frame(marks, reference.shape[1::-1])
    return marks, parse_boxes(doc, view, size)


def align(reference, observed, frame=None, view=None):
    if np.array_equal(reference, observed):
        info = {"status": "IDENTITY_REFERENCE"}
        if frame is None:
            return observed, info, None
        matrix = np.eye(3)
    elif view in FRONT_VIEWS:
        matrix, info = register_front(reference, observed)
    else:
        matrix, info, _ = register(reference, observed, SETTINGS)
        if (not info["projected_frame_is_convex"] or info["inliers"] < 10
                or info["support_grid_cells_of_16"] < 4 or info["support_hull_fraction"] < 0.08):
            raise ValueError(f"配准支持不足（内点 {info['inliers']}，覆盖 {info['support_hull_fraction']:.1%}）")
    size = reference.shape[1::-1]
    if frame is not None:
        ref_to_board, size = frame
        matrix = ref_to_board @ matrix
        info["H_observed_to_board"] = matrix.tolist()
    aligned = cv2.warpPerspective(observed, matrix, size)
    valid = cv2.warpPerspective(np.full(observed.shape[:2], 255, np.uint8), matrix, size)
    return aligned, info, valid


def body_visible(valid, box):
    if valid is None:
        return True
    x, y, right, bottom = box
    a, b, c, d = body_bounds(right-x, bottom-y)
    return bool(np.all(valid[y+b:y+d, x+a:x+c] == 255))


def check_named_view(path, view):
    match = re.search(r"(BM)?DIANQIYUANJIAN(\d+)$", Path(path).stem, re.I)
    if match:
        named_view = ("AN" if match[1] else "DIANQIYUANJIAN") + match[2]
        if named_view != view:
            raise ValueError(f"图片文件名对应 {named_view}，当前视图为 {view}")


def build_template(view, reference_path, annotation_path, ok_paths, destination, log=lambda msg: None,
                   rules=None):
    if view not in VIEWS:
        raise ValueError("未知视图")
    reference_path = Path(reference_path).resolve()
    paths = list(dict.fromkeys([reference_path, *(Path(p).resolve() for p in ok_paths)]))
    for path in paths:
        check_named_view(path, view)
    if len(paths) < 2:
        raise ValueError("请在主参考图之外再选择至少一张独立 OK 图")
    reference = read_image(reference_path)
    marks, boxes = load_layout(annotation_path, view, reference)
    frame = board_frame(marks, reference.shape[1::-1]) if marks else None
    # 只有随软件发布的已核对模板显式指定历史专用规则。现场新编号默认使用通用规则。
    if rules:
        for item in boxes:
            if item["roi_id"] in rules:
                item["rule"] = rules[item["roi_id"]]
    images = []
    for path in paths:
        log(f"配准 OK 图  {path.parent.name}/{path.name}")
        observed = reference if path == reference_path else read_image(path)
        aligned, _, valid = align(reference, observed, frame, view)
        hidden = [r["roi_id"] for r in boxes if not body_visible(valid, r["box"])]
        if hidden:
            raise ValueError(f"{path.name} 未覆盖标注元件检测区，例如 {hidden[0]}")
        images.append(aligned)
    log(f"计算 {len(boxes)} 个元件的正常范围")
    gray, green = {}, {}
    for item in boxes:
        key = item["roi_id"]
        x, y, right, bottom = item["box"]
        a, b, c, d = body_bounds(right-x, bottom-y)
        bodies = [img[y+b:y+d, x+a:x+c] for img in images]
        gray[key] = np.median([normalized_gray(body) for body in bodies], axis=0)
        green[key] = np.median([green_field(body) for body in bodies], axis=0)
    samples = [extract_features(img, boxes, gray, green) for img in images]
    stats = {r["roi_id"]: {k: robust_stats([rows[i][k] for rows in samples]) for k in METRICS}
             for i, r in enumerate(boxes)}
    manifest = dict(format=BOARD_FORMAT if marks else FORMAT, marks=marks, view=view, boxes=boxes, stats=stats,
                    normal_images=[f"{p.parent.name}/{p.name}" for p in paths])
    encoded, png = cv2.imencode(".png", reference)
    if not encoded:
        raise ValueError("参考图编码失败")
    arrays = {"manifest": np.array(json.dumps(manifest, ensure_ascii=False)), "reference": png}
    arrays.update({"gray_"+k: v for k, v in gray.items()})
    arrays.update({"green_"+k: v for k, v in green.items()})
    dest = Path(destination)
    with NamedTemporaryFile(dir=dest.parent, delete=False) as temp:
        tmp = Path(temp.name)
    try:
        with tmp.open("wb") as stream:
            np.savez_compressed(stream, **arrays)
        tmp.replace(dest)
    finally:
        tmp.unlink(missing_ok=True)


class Template:
    def __init__(self, path, view):
        with np.load(path, allow_pickle=False) as data:
            manifest = json.loads(data["manifest"].item())
            if manifest["format"] not in (FORMAT, BOARD_FORMAT) or manifest["view"] != view:
                raise ValueError(f"请选择 {view} 对应的 AN 模板")
            self.reference = cv2.imdecode(data["reference"], cv2.IMREAD_COLOR)
            self.frame = (board_frame(manifest["marks"], self.reference.shape[1::-1])
                          if manifest["format"] == BOARD_FORMAT else None)
            self.boxes = manifest["boxes"]
            self.stats = manifest["stats"]
            self.gray = {r["roi_id"]: data["gray_"+r["roi_id"]] for r in self.boxes}
            self.green = {r["roi_id"]: data["green_"+r["roi_id"]] for r in self.boxes}
        self.view = view

    def inspect(self, path, *, silver=None, area_limit=200, binary=False):
        # 相机标准文件名包含站位时先校验，其他自定义图名按用户选定的视图配准。
        check_named_view(path, self.view)
        aligned, registration, valid = align(self.reference, read_image(path), self.frame, self.view)
        rows = extract_features(aligned, self.boxes, self.gray, self.green)
        for row in rows:
            score_row(row, self.stats[row["roi_id"]])
            if not body_visible(valid, row["box"]):
                row.update(status="REVIEW", defect_type_candidate="", reason="检测区超出拍摄范围")
        counts = Counter(row["status"] for row in rows)
        verdict = "NG" if counts["NG_CANDIDATE"] else "复核" if counts["REVIEW"] else "OK"
        result = dict(image=str(path), view=self.view, status=verdict, counts=dict(counts),
                      registration=registration, rows=rows)
        if binary or silver is not None:
            from .an_silver import apply_inspection
            evidence = silver.measure(aligned, valid) if silver is not None else None
            result = apply_inspection(result, evidence, area_limit)
        return aligned, result


def save_result(folder, aligned, result):
    canvas = aligned.copy()
    for row in result["rows"]:
        code = row["status"]
        if code == "OK_CANDIDATE":
            continue
        x, y, right, bottom = row["box"]
        color = (0, 0, 255) if code == "NG_CANDIDATE" else (0, 210, 255)
        cv2.rectangle(canvas, (x, y), (right-1, bottom-1), color, 3)
        cv2.putText(canvas, f"{row['roi_id']} {'NG' if code == 'NG_CANDIDATE' else 'REVIEW'}",
                    (x, max(20, y-6)), cv2.FONT_HERSHEY_SIMPLEX, .68, color, 2, cv2.LINE_AA)
    ok, encoded = cv2.imencode(".jpg", canvas, [cv2.IMWRITE_JPEG_QUALITY, 94])
    if not ok:
        raise ValueError("结果图编码失败")
    folder.mkdir()
    encoded.tofile(str(folder / "result.jpg"))
    (folder / "result.json").write_text(json.dumps(result, ensure_ascii=False, indent=2,
                                                  allow_nan=False), encoding="utf-8")

