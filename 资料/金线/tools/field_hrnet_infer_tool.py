"""Tiled inference for HRNet segmentation checkpoints."""
from __future__ import annotations

import json
import os
import traceback
from pathlib import Path

from field_hrnet_training import start_task
from hrnet_inference_settings import inference_settings as _settings

TOOL_NAME = '2、HRNet 推理'
TOOL_CATEGORY = '模型推理'
TOOL_DESC = '使用已训练的 HRNet 分割权重，对原图切片推理并拼接输出整图二值 mask 和 overlay。'
RUNTIME = 'gpu'
TOOL_PARAM_GROUPS = [
    {'id': 'base', 'title': '基本设置', 'expanded': True},
    {'id': 'predict', 'title': '切片与推理设置', 'expanded': True},
]
PARAMS = [
    {'name': 'input_dir', 'label': '原图文件夹', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '支持子文件夹；输出保留对应的子文件夹结构。'},
    {'name': 'checkpoint', 'label': '训练好的 HRNet 权重（.pth）', 'type': 'file', 'default': '',
     'required': True, 'filter': '模型权重 (*.pth)', 'group': 'base', 'show_in_simple': True,
     'help': '选择 HRNet 训练或重新训练输出的分割模型权重，自动识别 W18、W32 或 W48。'},
    {'name': 'output_dir', 'label': '输出文件夹', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '自动新建任务文件夹，分别保存同名 PNG mask 和 overlay。'},
    {'name': 'task_name', 'label': '任务名称（可留空）', 'type': 'text', 'default': '',
     'group': 'base', 'show_in_simple': True},
    {'name': 'custom_settings', 'label': '推理参数', 'type': 'bool', 'default': False,
     'checkbox_text': '手动指定切片和阈值', 'group': 'predict', 'show_in_simple': True,
     'help': '默认读取训练任务的切块、重叠、阈值和网络输入尺寸。无法读取时使用默认值，请核对训练设置。'},
    {'name': 'tile_size', 'label': '切块边长（原图像素）', 'type': 'int', 'default': 512, 'min': 1,
     'enabled_by': 'custom_settings', 'group': 'predict', 'show_in_simple': True},
    {'name': 'overlap', 'label': '切块重叠（原图像素）', 'type': 'int', 'default': 128, 'min': 0,
     'enabled_by': 'custom_settings', 'group': 'predict', 'show_in_simple': True},
    {'name': 'network_size', 'label': '网络输入边长（0 为默认 512）', 'type': 'int', 'default': 0, 'min': 0,
     'enabled_by': 'custom_settings', 'group': 'predict', 'show_in_simple': True,
     'help': '切块会缩放到此尺寸后输入网络。手动值须为 32 的正整数倍，0 按旧模型默认 512 处理。'},
    {'name': 'threshold', 'label': '分割阈值', 'type': 'float', 'default': 0.5, 'min': 0.01, 'max': 0.99,
     'decimals': 2, 'enabled_by': 'custom_settings', 'group': 'predict', 'show_in_simple': True},
    {'name': 'device', 'label': '推理设备', 'type': 'choice', 'default': 'auto',
     'options': ['auto', 'cuda', 'cpu'], 'group': 'predict', 'show_in_simple': True},
]


def _plan(source):
    from sam2unet_dataset import IMAGE_SUFFIXES
    def fail_walk(exc):
        raise exc
    entries = []
    used = {}
    for folder, _, names in os.walk(source, onerror=fail_walk):
        for name in names:
            path = Path(folder) / name
            if path.suffix.lower() not in IMAGE_SUFFIXES:
                continue
            relative = path.relative_to(source).with_suffix('.png')
            key = str(relative).casefold()
            if key in used:
                raise ValueError(f'以下原图输出名称相同，无法生成唯一同名 PNG：{used[key]}、{path}')
            used[key] = path
            entries.append((path, relative))
    if not entries:
        raise ValueError('原图文件夹中没有支持的图片。')
    return sorted(entries, key=lambda item: str(item[0]).casefold())


def run(params, logger):
    p = {field['name']: field.get('default') for field in PARAMS}
    p.update(params or {})
    if not all(str(p.get(k) or '').strip() for k in ('input_dir', 'checkpoint', 'output_dir')):
        raise ValueError('请选择原图文件夹、训练好的 HRNet 权重和输出文件夹。')
    source, checkpoint, output = (Path(p[k]).expanduser().resolve() for k in ('input_dir', 'checkpoint', 'output_dir'))
    if not source.is_dir():
        raise ValueError(f'原图文件夹不存在：{source}')
    if not checkpoint.is_file() or checkpoint.suffix.lower() != '.pth':
        raise ValueError(f'请选择存在的训练权重 .pth：{checkpoint}')
    if output == source or source in output.parents:
        raise ValueError('输出文件夹不能位于原图文件夹内，也不能与原图文件夹相同。')
    if output.exists() and not output.is_dir():
        raise ValueError(f'输出位置不是文件夹：{output}')
    tile, overlap, threshold, side, origin = _settings(p, checkpoint)
    entries = _plan(source)
    import torch
    device = p.get('device', 'auto')
    if device == 'auto':
        device = 'cuda' if torch.cuda.is_available() else 'cpu'
    if device not in ('cpu', 'cuda') or (device == 'cuda' and not torch.cuda.is_available()):
        raise ValueError(f'推理设备不可用：{device}')
    from hrnet_segmentation import checkpoint_variant
    variant = checkpoint_variant(checkpoint)
    task, log = start_task(output, p, logger, 'HRNet推理')
    try:
        from hrnet_segmentation import load_trained_model
        from sam2unet_train import predict_mask
        import numpy as np
        from PIL import Image
        log.info(f'模型：{variant}，设备：{device}；推理参数来源：{origin}。')
        log.info(f'原图切块 {tile}×{tile}，重叠 {overlap}，网络输入 {side}×{side}，阈值 {threshold:g}。')
        if origin.startswith('默认设置') and not p.get('custom_settings'):
            log.warning('权重文件本身未记录训练切块参数，请核对训练设置或手动指定。')
        if not p.get('custom_settings'):
            if origin.startswith('默认设置'):
                log.warning('找不到训练输入尺寸记录，网络输入按默认 512 推断；请核对并手动调整。')
            else:
                record = json.loads(Path(origin).read_text(encoding='utf-8-sig'))
                if 'train_network_size' not in record:
                    log.warning('训练任务未记录网络输入尺寸，按旧工具默认 512 推断；请核对并手动调整。')
        elif not int(p.get('network_size', 0) or 0):
            log.warning('网络输入选择自动，按旧模型默认 512 推断；请核对训练设置。')
        model = load_trained_model(checkpoint, device, variant=variant)
        mask_root, overlay_root = task / 'mask', task / 'overlay'
        mask_root.mkdir(); overlay_root.mkdir()
        for i, (path, relative) in enumerate(entries, 1):
            log.info(f'推理 {i}/{len(entries)}：{path.relative_to(source)}')
            with Image.open(path) as im:
                rgb = np.array(im.convert('RGB'))
            foreground = predict_mask(model, rgb, tile, overlap, threshold, device, network_size=(side, side))
            mask_path, overlay_path = mask_root / relative, overlay_root / relative
            mask_path.parent.mkdir(parents=True, exist_ok=True)
            overlay_path.parent.mkdir(parents=True, exist_ok=True)
            Image.fromarray(foreground.astype(np.uint8) * 255).save(mask_path, format='PNG')
            # Process row bands to bound temporary arrays on large images.
            for top in range(0, rgb.shape[0], 256):
                band = rgb[top:top+256]
                selection = foreground[top:top+256]
                pixels = band[selection].astype(np.uint16)
                pixels = (pixels + np.array([255, 0, 0], dtype=np.uint16)) // 2
                band[selection] = pixels.astype(np.uint8)
            Image.fromarray(rgb).save(overlay_path, format='PNG')
        message = f'已完成 {len(entries)} 张原图推理，结果目录：{task}'
        log.success(message)
        return {'success': True, 'message': message, 'output_dir': str(task),
                'mask_dir': str(mask_root), 'overlay_dir': str(overlay_root), 'written': len(entries)}
    except Exception:
        log.error(traceback.format_exc())
        raise
