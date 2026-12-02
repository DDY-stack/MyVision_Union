"""MyVision 单帧模板检测。标记坐标始终相对传入的原图。"""
import math
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

from core import an_components, an_silver, diff
from core.align import imread_u


DIFF_DEFAULTS = {"pct": 99.7, "min_area": 60, "open_k": 3, "max_aspect": 0}


@dataclass
class ComponentModel:
    template: an_components.Template
    silver: object


def _read(path):
    image = imread_u(str(path))
    if image is None:
        raise ValueError(f"无法读取图片：{path}")
    return image


def _params(settings, package):
    values = {**DIFF_DEFAULTS, **package}
    for key in DIFF_DEFAULTS:
        if settings.get(key) is not None:
            values[key] = settings[key]
    pct, area, kernel, aspect = (float(values[k]) for k in DIFF_DEFAULTS)
    if not all(math.isfinite(n) for n in (pct, area, kernel, aspect)):
        raise ValueError("差分参数必须是有限数值")
    if not 0 <= pct <= 100 or min(area, kernel, aspect) < 0 or not kernel.is_integer():
        raise ValueError("百分位须在 0 至 100 之间；面积、核大小、长宽比须非负，核大小须为整数")
    return dict(pct=pct, min_area=area, open_k=int(kernel), max_aspect=aspect)


def _min_inliers(settings):
    minimum = settings.get("min_inliers")
    minimum = 12 if minimum is None else minimum
    if int(minimum) != minimum or minimum < 4:
        raise ValueError("最少配准内点必须是大于等于 4 的整数")
    return int(minimum)


def load_model(settings):
    path = Path(settings["package_path"])
    if settings["kind"] == "components":
        template = an_components.Template(path, settings["profile"])
        silver = an_silver.SilverProfile(path) if an_silver.profile_path(path).is_file() else None
        return ComponentModel(template, silver)
    if settings["kind"] != "diff":
        raise ValueError(f"未知的模板检测类型：{settings['kind']}")
    return diff.DiffTemplate(str(path))


def _mark(box, label, to_input):
    x, y, right, bottom = box
    corners = np.float64([[x, y], [right-1, y], [right-1, bottom-1], [x, bottom-1]])
    points = cv2.perspectiveTransform(corners[None], to_input)[0]
    if not np.isfinite(points).all():
        raise ValueError("缺陷坐标映射失败")
    return dict(points=points.tolist(), label=label)


def _inspect_components(model, settings, path):
    area = settings.get("silver_area")
    area = an_silver.DEFAULT_AREA if area is None else float(area)
    if model.silver is not None and not an_silver.MIN_AREA <= area <= an_silver.MAX_AREA:
        raise ValueError("银胶边缘面积门槛须在 100 至 800 像素之间")
    _, result = model.template.inspect(path, silver=model.silver, area_limit=area, binary=True)
    registration = result["registration"]
    matrix = registration.get("H_observed_to_board", registration.get("H_observed_to_reference"))
    to_input = np.eye(3) if matrix is None else np.linalg.inv(np.asarray(matrix, dtype=np.float64))
    marks = []
    for row in result["rows"]:
        if row["status"] == "NG_CANDIDATE":
            reason = row.get("reason") or an_components.TYPES.get(row.get("defect_type_candidate"), "元件异常")
            marks.append(_mark(row["box"], f"{row['roi_id']} {reason}", to_input))
    return dict(status=result["status"], marks=marks,
                message=f"{model.template.view} 检测 {len(model.template.boxes)} 个元件，发现 {len(marks)} 处异常")


def inspect(model, settings, image_path):
    if isinstance(model, ComponentModel):
        return _inspect_components(model, settings, image_path)
    params = _params(settings, model.params)
    minimum = _min_inliers(settings)
    aligned, registration = model._align(_read(image_path), minimum)
    if aligned is None:
        raise ValueError(f"差分配准失败，当前内点 {registration['inliers']}，要求至少 {minimum}")
    _, threshold, peak, defects = diff.measure_diff(model, aligned, params)
    marks = []
    for defect in defects:
        x, y, width, height = (defect[k] for k in ("x", "y", "w", "h"))
        marks.append(_mark([x, y, x+width, y+height], f"差分异常 {defect['area']} px", registration["crop_to_input"]))
    return dict(status="NG" if marks else "OK", message=f"差分检测发现 {len(marks)} 处异常",
                marks=marks, score=peak, threshold=threshold)
