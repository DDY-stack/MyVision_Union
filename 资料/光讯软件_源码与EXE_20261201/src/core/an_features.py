"""AN 元件的 v8 外观特征与候选判定。位置专用规则由模板指定。"""
from __future__ import annotations
from typing import Any
import cv2
import numpy as np

def body_bounds(width: int, height: int) -> tuple[int, int, int, int]:
    if width >= height:
        return int(width * 0.25), int(height * 0.15), int(width * 0.75), int(height * 0.85)
    return int(width * 0.15), int(height * 0.25), int(width * 0.85), int(height * 0.75)


def normalized_gray(image: np.ndarray) -> np.ndarray:
    gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY).astype(np.float32)
    low, high = np.percentile(gray, [5, 95])
    scale = max(float(high - low), 1.0)
    return np.clip((gray - low) / scale, 0, 1)


def green_fraction(image: np.ndarray) -> float:
    b, g, r = image.astype(np.float32).transpose(2, 0, 1)
    total = b + g + r + 1
    index = (g - r) / total
    mask = (index > 0.025) & (g > 1.08 * b) & (total > 30)
    return float(mask.mean())


def green_field(image: np.ndarray) -> np.ndarray:
    b, g, r = image.astype(np.float32).transpose(2, 0, 1)
    return (g - r) / (b + g + r + 1.0)


def patch_metrics(patch: np.ndarray, normal_body: np.ndarray | None = None) -> dict[str, float]:
    height, width = patch.shape[:2]
    bx1, by1, bx2, by2 = body_bounds(width, height)
    body = patch[by1:by2, bx1:bx2]
    gray = cv2.cvtColor(body, cv2.COLOR_BGR2GRAY).astype(np.float32)
    edges = cv2.Canny(body, 45, 130)
    current = normalized_gray(body)
    result = {
        'green_fraction': green_fraction(body),
        'body_gray_mean': float(gray.mean()),
        'body_gray_std': float(gray.std()),
        'edge_density': float((edges > 0).mean()),
    }
    if normal_body is None:
        result['template_diff'] = 0.0
    else:
        current_resized = cv2.resize(current, (normal_body.shape[1], normal_body.shape[0]), interpolation=cv2.INTER_AREA)
        result['template_diff'] = float(np.mean(np.abs(current_resized - normal_body)))
    return result


def local_shift(aligned: np.ndarray, normal_green_body: np.ndarray, box: list[int]) -> dict[str, float]:
    x1, y1, x2, y2 = box
    width, height = x2 - x1, y2 - y1
    bx1, by1, bx2, by2 = body_bounds(width, height)
    template = normal_green_body.astype(np.float32)
    radius = max(12, int(min(width, height) * 0.45))
    sx, sy = max(0, x1 + bx1 - radius), max(0, y1 + by1 - radius)
    ex, ey = min(aligned.shape[1], x1 + bx2 + radius), min(aligned.shape[0], y1 + by2 + radius)
    search = aligned[sy:ey, sx:ex]
    search_green = green_field(search).astype(np.float32)
    if search_green.shape[0] < template.shape[0] or search_green.shape[1] < template.shape[1]:
        return {'shift_dx_px': 0.0, 'shift_dy_px': 0.0, 'shift_magnitude_fraction': 0.0, 'shift_match': 0.0}
    correlation = cv2.matchTemplate(search_green, template, cv2.TM_CCOEFF_NORMED)
    _, best, _, location = cv2.minMaxLoc(correlation)
    expected_x = x1 + bx1 - sx
    expected_y = y1 + by1 - sy
    dx = float(location[0] - expected_x)
    dy = float(location[1] - expected_y)
    fraction = float(np.hypot(dx, dy) / max(min(width, height), 1))
    expected = np.zeros(search_green.shape, dtype=bool)
    expected[expected_y:expected_y + template.shape[0], expected_x:expected_x + template.shape[1]] = True
    outside_low_green = float((search_green < 0.02)[~expected].mean())
    return {'shift_dx_px': dx, 'shift_dy_px': dy, 'shift_magnitude_fraction': fraction, 'shift_match': float(best), 'outside_low_green_fraction': outside_low_green}


def extract_features(aligned: np.ndarray, boxes: list[dict[str, Any]], templates: dict[str, np.ndarray], green_templates: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    rows = []
    for item in boxes:
        x1, y1, x2, y2 = item['box']
        patch = aligned[y1:y2, x1:x2]
        normal_body = templates[item['roi_id']]
        features = patch_metrics(patch, normal_body)
        features.update(local_shift(aligned, green_templates[item['roi_id']], item['box']))
        rows.append({**item, **features})
    return rows


def robust_stats(values: list[float]) -> dict[str, float]:
    values_array = np.asarray(values, dtype=np.float32)
    median = float(np.median(values_array))
    mad = float(np.median(np.abs(values_array - median)))
    q25, q75 = np.percentile(values_array, [25, 75])
    scale = max(1.4826 * mad, float(q75 - q25), 1e-5)
    return {'median': median, 'scale': scale, 'min': float(values_array.min()), 'max': float(values_array.max())}


def score_row(row: dict[str, Any], stats: dict[str, dict[str, float]]) -> dict[str, Any]:
    green = (row['green_fraction'] - stats['green_fraction']['median']) / max(stats['green_fraction']['scale'], 0.02)
    difference = (row['template_diff'] - stats['template_diff']['median']) / max(stats['template_diff']['scale'], 0.02)
    edge = abs(row['edge_density'] - stats['edge_density']['median']) / max(stats['edge_density']['scale'], 0.01)
    shift = (row['shift_magnitude_fraction'] - stats['shift_magnitude_fraction']['median']) / max(stats['shift_magnitude_fraction']['scale'], 0.015)
    body_gray = abs(row['body_gray_mean'] - stats['body_gray_mean']['median']) / max(stats['body_gray_mean']['scale'], 2.0)
    outside_low = (row['outside_low_green_fraction'] - stats['outside_low_green_fraction']['median']) / max(stats['outside_low_green_fraction']['scale'], 0.02)
    row.update({
        'green_excess_score': float(green),
        'template_difference_score': float(difference),
        'edge_change_score': float(edge),
        'shift_score': float(shift),
        'body_gray_change_score': float(body_gray),
        'outside_low_green_score': float(outside_low),
        'defect_type_candidate': '',
    })
    if row.get('rule') == 'lower_left_v8':
        if green >= 5.5:
            row['defect_type_candidate'] = 'missing'
        elif difference >= 5.5 and shift >= 3.0:
            row['defect_type_candidate'] = 'shifted_beside'
    elif row.get('rule') == 'lower_right_v8':
        if green >= 7.0 and outside_low < 3.0:
            row['defect_type_candidate'] = 'missing'
        elif green >= 7.0 and outside_low >= 3.0 and difference >= 8.0:
            row['defect_type_candidate'] = 'shifted_beside'
        elif green >= 3.0 and difference >= 8.0 and shift >= 8.0:
            row['defect_type_candidate'] = 'side_laid'
        elif green < 3.0 and difference >= 8.0 and shift >= 8.0:
            row['defect_type_candidate'] = 'damaged_scattered'
    elif row.get('rule') == 'four_pad_v8':
        # The top four-pad component has a distinct missing-body signature.
        if green >= 5.5 and (difference >= 4.5 or shift >= 15.0):
            row['defect_type_candidate'] = 'missing'
    if row['defect_type_candidate']:
        status = 'NG_CANDIDATE'
    else:
        # Generic ROIs stay conservative. Template/shift evidence alone is
        # review material. Red is reserved for clear PCB exposure, while the
        # three labeled small ROIs use the category-specific gates above.
        strong_green = green >= 8.0
        review_green = green >= 4.5
        review_shift = shift >= 6.0 and green >= 3.0 and difference >= 4.0
        if strong_green:
            status = 'NG_CANDIDATE'
        elif review_green or review_shift:
            status = 'REVIEW'
        else:
            status = 'OK_CANDIDATE'
    row['combined_score'] = float(max(green, difference, edge, shift, body_gray))
    row['status'] = status
    return row
