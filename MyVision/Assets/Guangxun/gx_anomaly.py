"""Single-image inference for the Guangxun PaDiM and PatchCore field packages."""
import json
import math
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

from core.align import Board, imread_u
from core.cocjiban_register import CocjibanRegister
from core.localize import localize_heatmap
from core.pd_register import PDRegister
from core.train import _build_preprocessor


@dataclass
class AnomalyModel:
    kind: str
    profile: str
    network: object
    device: str
    threshold: float
    register: object


class _ChipRegister(CocjibanRegister):
    @staticmethod
    def _montage(rect_crops, boxes):
        # Keep each box in its own rectified view. The field UI stacks these for display.
        return None, boxes


def _number(value, name):
    value = float(value)
    if not math.isfinite(value):
        raise ValueError(f"{name}必须是有限数值")
    return value


def _read_json(path):
    with path.open(encoding="utf-8-sig") as stream:
        return json.load(stream)


def load_model(settings):
    import torch
    from anomalib.models import Padim, Patchcore

    kind, profile = settings["kind"], settings["profile"]
    profiles = {"padim": ("tia", "guiguang_padim"),
                "patchcore": ("geliqi", "bmjsz", "toujing", "pd", "cocjiban")}
    if profile not in profiles.get(kind, ()):
        raise ValueError(f"不支持的光讯异常检测组合 {kind}/{profile}")
    root = Path(settings["package_path"])
    config = _read_json(root / "config.json")
    threshold = _number(_read_json(root / "threshold.json")["threshold"], "模型阈值")
    register = None
    if kind == "padim":
        # Both TIA and GUIGUANG exports freeze the active recipe into these top-level keys.
        board, cfg = config["board"], config["padim"]
        # The editor writes canonical board names. Older manually named boards may only
        # carry the active training tab, or neither identity (their geometry is still usable).
        recorded = str(board["name"]).casefold()
        if recorded not in profiles[kind]:
            recorded = config.get("active_module")
        if recorded in profiles[kind] and recorded != profile:
            raise ValueError(f"PaDiM 模型包属于 {recorded.upper()}，当前工艺为 {profile.upper()}")
        register = Board(board["name"], str(root / board["reference_image"]),
                         str(root / board["reference_json"]), board.get("roi_label", "detect"),
                         board.get("inset", 33))
        if min(register.crop_w, register.crop_h) <= 0:
            raise ValueError("PaDiM 参考检测区被隔离带完全覆盖")
        network = Padim(backbone=cfg["backbone"], layers=cfg["layers"], n_features=cfg["n_features"],
                        pre_trained=False, pre_processor=_build_preprocessor(cfg["target_size"]))
    else:
        section = config.get(profile)
        if not section or "patchcore" not in section:
            raise ValueError(f"PatchCore 模型包与选定的 {profile.upper()} 工艺不符")
        if profile in ("pd", "cocjiban"):
            reg = dict(section["register"])
            count = 4 if profile == "pd" else 2
            if len(reg["boxes"]) != count:
                raise ValueError(f"{profile.upper()} 配准需要 {count} 个检测区")
            reg["reference_image"] = str(root / reg["reference_image"])
            register = PDRegister(reg) if profile == "pd" else _ChipRegister(reg)
        cfg = section["patchcore"]
        network = Patchcore(backbone=cfg.get("backbone", "wide_resnet50_2"),
                            layers=cfg.get("layers", ["layer2", "layer3"]),
                            num_neighbors=cfg.get("num_neighbors", 9),
                            coreset_sampling_ratio=cfg.get("coreset_sampling_ratio", 0.1),
                            pre_trained=False, pre_processor=_build_preprocessor(cfg["target_size"]))

    # The field state_dict contains the entire backbone. Load before moving to the device.
    network.load_state_dict(torch.load(root / (kind + ".pt"), map_location="cpu", weights_only=True))
    device = "cuda" if torch.cuda.is_available() else "cpu"
    network.eval().to(device)
    return AnomalyModel(kind, profile, network, device, threshold, register)


def _predict(model, crop):
    import torch
    from torchvision.transforms.v2.functional import to_dtype, to_image

    rgb = cv2.cvtColor(crop, cv2.COLOR_BGR2RGB)
    with torch.inference_mode():
        image = to_dtype(to_image(rgb), torch.float32, scale=True).unsqueeze(0).to(model.device)
        # Lightning predict uses the training transform (antialias=True), not export_transform.
        image = model.network.pre_processor.transform(image)
        prediction = model.network.model(image)
        if model.kind == "padim":
            prediction = model.network.post_processor(prediction)
        score = _number(prediction.pred_score.item(), "异常分数")
        amap = prediction.anomaly_map[0, 0].detach().float().cpu().numpy()
    if not np.isfinite(amap).all():
        raise ValueError("异常热力图含无效数值")
    return score, amap


def _padim_crop(board, image, min_inliers):
    # Board.align discards its homography. Use its same matcher and warp and retain it for marks.
    matrix, _, inliers, _ = board._homography_at_scale(cv2.cvtColor(image, cv2.COLOR_BGR2GRAY),
                                                       min_inliers=min_inliers)
    if matrix is None or inliers < min_inliers:
        raise ValueError(f"板面配准失败，匹配内点 {inliers}，要求 {min_inliers}")
    crop = board._warp_and_crop(image, matrix)
    board_to_image = np.linalg.inv(board._reference_to_board() @ matrix)
    offset = np.eye(3)
    offset[:2, 2] = [board.inset["left"], board.inset["top"]]
    return crop, board_to_image @ offset


def _corners(x0, y0, x1, y1):
    return np.float32([[x0, y0], [x1 - 1, y0], [x1 - 1, y1 - 1], [x0, y1 - 1]])


def _inspect_regions(model, image, settings, threshold):
    reg = model.register
    if model.profile == "pd":
        crops, dx, dy, quality = reg.align_and_crop(image)
        required = _number(settings.get("pd_min_score", 0.5), "PD 配准阈值")
        if crops is None or not math.isfinite(quality) or quality < required:
            raise ValueError(f"PD 条带配准失败，匹配分数 {quality:.3f}")
        height, width = image.shape[:2]
        polygons = []
        for i, (x0, y0, x1, y1) in enumerate(reg.boxes, 1):
            cx, cy = (x0 + x1) / 2 + dx, (y0 + y1) / 2 + dy
            half = reg.roi_size / 2
            left, top = round(cx - half), round(cy - half)
            right, bottom = round(cx + half), round(cy + half)
            if not (0 <= left < right <= width and 0 <= top < bottom <= height):
                raise ValueError(f"PD 子区 {i} 超出输入图像边界")
            polygons.append(_corners(left, top, right, bottom))
        count = 4
    else:
        crops, _, _, info = reg.align_and_crop(image, require_full_boxes=True)
        if crops is None:
            raise ValueError("COCJIBAN 配准失败：" + info.get("reason", "找不到极板"))
        polygons = info["input_boxes"]
        count = 2
    if len(crops) != count or len(polygons) != count or any(c is None or c.size == 0 for c in crops):
        raise ValueError(f"{model.profile.upper()} 未能完整取得 {count} 个子区")
    scores = [_predict(model, crop)[0] for crop in crops]
    marks = []
    for i, (points, score) in enumerate(zip(polygons, scores)):
        if score < threshold:
            continue
        marks.append({"points": points.tolist(), "label": f"{model.profile.upper()} {i + 1} NG {score:.4f}"})
    # Keep the image verdict consistent with every subregion, even inside the display precision.
    return max(scores), marks, "各子区分数 " + " / ".join(f"{s:.4f}" for s in scores)


def inspect(model, settings, image_path):
    image = imread_u(str(image_path))
    if image is None or not image.size:
        raise ValueError(f"无法读取检测图像 {image_path}")
    override = settings.get("threshold")
    threshold = model.threshold if override is None else _number(override, "检测阈值")
    if model.profile in ("pd", "cocjiban"):
        score, marks, detail = _inspect_regions(model, image, settings, threshold)
    else:
        crop, inverse = image, None
        if model.kind == "padim":
            crop, inverse = _padim_crop(model.register, image, int(settings.get("min_inliers", 12)))
        score, amap = _predict(model, crop)
        marks = []
        if score >= threshold:
            for defect in localize_heatmap(amap, crop.shape[:2]):
                x, y = defect["x"], defect["y"]
                points = _corners(max(0, x - 8), max(0, y - 8),
                                  min(crop.shape[1], x + 9), min(crop.shape[0], y + 9))
                if inverse is not None:
                    points = cv2.perspectiveTransform(points[None], inverse)[0]
                marks.append({"points": points.tolist(), "label": f"异常峰值 {defect['peak']:.3f}"})
        detail = f"定位到 {len(marks)} 处异常"
    status = "NG" if score >= threshold else "OK"
    return {"status": status, "score": score, "threshold": threshold, "marks": marks,
            "message": f"{model.profile.upper()} {status}，分数 {score:.4f}，阈值 {threshold:g}，{detail}"}
