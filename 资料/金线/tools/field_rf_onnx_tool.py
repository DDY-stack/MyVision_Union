"""Export the field segmentation and classification models for deployment."""
from datetime import datetime
import json
from pathlib import Path
import shutil
from tempfile import TemporaryDirectory


TOOL_NAME = '11、金线模型统一导出 ONNX'
TOOL_CATEGORY = '模型转换'
TOOL_DESC = '将 HRNet、SAM2-UNet、SAM2HRNet 及金线随机森林导出为 ONNX。支持单模型、分割加分类以及四种全部导出。'
TOOL_RUN_LABEL = '导出 ONNX'
RUNTIME = 'app'
HR = 'HRNet 分割'
RF = '随机森林 OK/NG'
UNET = 'SAM2-UNet 分割'
SAM_HR = 'SAM2HRNet 分割'
FIELD = 'HRNet + 随机森林'
UNET_RF = 'SAM2-UNet + 随机森林'
SAM_HR_RF = 'SAM2HRNet + 随机森林'
ALL = '全部四种模型'
MODES = {
    FIELD: ('hrnet', 'rf'), HR: ('hrnet',), UNET: ('sam2unet',), SAM_HR: ('sam2hrnet',),
    RF: ('rf',), UNET_RF: ('sam2unet', 'rf'), SAM_HR_RF: ('sam2hrnet', 'rf'),
    ALL: ('hrnet', 'sam2unet', 'sam2hrnet', 'rf'),
}


def _when(kind):
    return ['export_mode', [name for name, kinds in MODES.items() if kind in kinds]]


SEG_MODES = ['export_mode', [name for name in MODES if name != RF]]
RF_MODES = _when('rf')
PARAMS = [
    {'name': 'export_mode', 'label': '导出模型', 'type': 'choice', 'options': list(MODES),
     'default': FIELD, 'show_in_simple': True},
    {'name': 'checkpoint', 'label': 'HRNet 分割权重（.pth）', 'type': 'file', 'required': True,
     'filter': 'HRNet (*.pth)', 'default': '', 'visible_when': _when('hrnet'), 'show_in_simple': True},
    {'name': 'unet_checkpoint', 'label': 'SAM2-UNet 分割权重（.pth）', 'type': 'file', 'required': True,
     'filter': 'SAM2-UNet (*.pth)', 'default': '', 'visible_when': _when('sam2unet'), 'show_in_simple': True},
    {'name': 'sam_hr_checkpoint', 'label': 'SAM2HRNet 分割权重（.pth）', 'type': 'file', 'required': True,
     'filter': 'SAM2HRNet (*.pth)', 'default': '', 'visible_when': _when('sam2hrnet'), 'show_in_simple': True},
    {'name': 'model_dir', 'label': '随机森林模型结果目录', 'type': 'dir', 'required': True,
     'default': '', 'visible_when': RF_MODES, 'show_in_simple': True, 'help': '选择包含 rf.npz 和 shape_models.json 的训练结果目录。'},
    {'name': 'output_dir', 'label': '导出文件夹', 'type': 'dir', 'required': True,
     'default': '', 'show_in_simple': True, 'help': '每次导出新建任务子目录。'},
    {'name': 'threshold', 'label': '随机森林 NG 阈值（0 沿用模型设置）', 'type': 'float', 'visible_when': RF_MODES,
     'min': 0.0, 'max': 1.0, 'decimals': 2, 'default': 0.0, 'step': 0.01, 'show_in_simple': True,
     'help': '与 6 号的 NG 阈值一致时，可直接对比判定结果。'},
    {'name': 'custom_settings', 'label': '分割模型切片参数', 'type': 'bool', 'default': False,
     'visible_when': SEG_MODES, 'show_in_simple': True, 'checkbox_text': '所有选中的分割模型采用以下设置（默认分别读取各自训练参数）'},
    {'name': 'tile_size', 'label': '切块边长（原图像素）', 'type': 'int', 'default': 512, 'min': 1,
     'visible_when': SEG_MODES, 'enabled_by': 'custom_settings', 'show_in_simple': True},
    {'name': 'overlap', 'label': '切块重叠（原图像素）', 'type': 'int', 'default': 128, 'min': 0,
     'visible_when': SEG_MODES, 'enabled_by': 'custom_settings', 'show_in_simple': True},
    {'name': 'network_size', 'label': '网络输入边长（32 的倍数）', 'type': 'int', 'default': 512, 'min': 32,
     'visible_when': SEG_MODES, 'enabled_by': 'custom_settings', 'show_in_simple': True},
    {'name': 'hr_threshold', 'label': '分割前景概率阈值', 'type': 'float', 'default': 0.5,
     'min': 0.01, 'max': 0.99, 'step': 0.01, 'decimals': 2, 'visible_when': SEG_MODES,
     'enabled_by': 'custom_settings', 'show_in_simple': True},
]


def _test_cases(model, threshold):
    """Small single-component fixtures to check both preprocessing and inference."""
    import cv2
    import numpy as np
    from wire_shape_models import ng_scores, shape_features

    wire = np.zeros((15, 27), np.uint8)
    cv2.line(wire, (4, 10), (22, 4), 255, 2)
    for point in ((4, 10), (22, 4)):
        cv2.circle(wire, point, 3, 255, -1)
    ring = np.zeros((9, 13), np.uint8)
    cv2.rectangle(ring, (1, 1), (11, 7), 255, -1)
    cv2.rectangle(ring, (3, 3), (9, 5), 0, -1)
    thin = np.zeros((3, 240), np.uint8)
    thin[1, 1:-1] = 255

    cases = []
    for name, mask in [('diagonal_wire', wire), ('hole', ring), ('long_thin_wire', thin)]:
        # Store white horizontal runs as [row, first column, length], in source pixels.
        runs = []
        for y, row in enumerate(mask):
            edges = np.flatnonzero(np.diff(np.r_[0, row != 0, 0]))
            runs.extend([y, int(x0), int(x1 - x0)] for x0, x1 in edges.reshape(-1, 2))
        features = shape_features(mask)
        score = float(ng_scores(model, features[None])[0])
        cases.append(dict(name=name, mask_shape=list(mask.shape), foreground_runs=runs,
                          features=features.tolist(), ng_probability=score, is_ng=score >= threshold))
    return cases


def _export_rf(params, stage, logger):
    from wire_component_overlays import inference_threshold
    from wire_rf_onnx import export_forest
    from wire_shape_models import FEATURE_NAMES, load_shape_model

    if not str(params.get('model_dir') or '').strip():
        raise ValueError('请选择随机森林模型结果目录。')
    model_dir = Path(params['model_dir']).expanduser().resolve()
    for filename in ('rf.npz', 'shape_models.json'):
        if not (model_dir / filename).is_file():
            raise FileNotFoundError(f'模型目录缺少 {filename}，请选择 5 号或 7 号生成的单次模型结果目录：{model_dir}')
    model, _, stored_threshold = load_shape_model(model_dir, 'rf')
    threshold = inference_threshold(params, stored_threshold)
    tree_count = len(model.bounds) - 1
    logger.info(f'已读取 {tree_count} 棵树，{len(FEATURE_NAMES)} 个输入特征，NG 阈值 {threshold:g}。')
    assets = Path(__file__).resolve().parents[1] / '_app'
    export_forest(model, threshold, stage / 'wire_rf.onnx', len(FEATURE_NAMES))
    contract = dict(
        model_file='wire_rf.onnx', source_model=model_dir.name, tree_count=tree_count,
        ng_threshold=threshold, saved_ng_threshold=stored_threshold,
        input=dict(name='features', type='float32', shape=['N', len(FEATURE_NAMES)]),
        outputs=[dict(name='ng_probability', type='float64', shape=['N']),
                 dict(name='is_ng', type='bool', shape=['N'])],
        decision='ng_probability >= ng_threshold', feature_names=list(FEATURE_NAMES),
        test_case_format='mask_shape=[height,width]; foreground_runs=[row,first_column,length], zero based; background=0, foreground=255',
        test_cases=_test_cases(model, threshold),
    )
    (stage / 'model_io.json').write_text(json.dumps(contract, ensure_ascii=False, indent=2, allow_nan=False) + '\n', encoding='utf-8')
    shutil.copyfile(assets / 'wire_rf_onnx_guide.txt', stage / 'CSharp接入说明.txt')
    shutil.copyfile(assets / 'WireForestExample.cs', stage / 'WireForestExample.cs')
    return {'tree_count': tree_count, 'ng_threshold': threshold}


def run(params, logger):
    # Calls saved with the original RF-only tool have no export_mode.
    mode = params.get('export_mode', RF)
    if mode not in MODES:
        raise ValueError(f'不支持的导出模式：{mode}')
    selected = MODES[mode]
    if not str(params.get('output_dir') or '').strip():
        raise ValueError('请选择导出文件夹。')
    output = Path(params['output_dir']).expanduser().resolve()
    output.mkdir(parents=True, exist_ok=True)
    names = {'hrnet': 'HRNet', 'sam2unet': 'SAM2-UNet', 'sam2hrnet': 'SAM2HRNet', 'rf': '随机森林'}
    inputs = {'hrnet': 'checkpoint', 'sam2unet': 'unet_checkpoint', 'sam2hrnet': 'sam_hr_checkpoint'}
    for kind in selected:
        if kind != 'rf' and not Path(str(params.get(inputs[kind]) or '')).is_file():
            raise ValueError(f'请选择 {names[kind]} 训练得到的分割权重 .pth。')
    prefix = names[selected[0]] if len(selected) == 1 else '金线模型'
    task = output / (prefix + '_ONNX_' + datetime.now().strftime('%Y%m%d_%H%M%S_%f'))
    model_paths = []
    details = {}
    with TemporaryDirectory(prefix='.export-onnx-', dir=output) as temp:
        stage = Path(temp) / 'export'
        stage.mkdir()
        for i, kind in enumerate(selected, 1):
            folder = stage / names[kind] if len(selected) > 1 else stage
            folder.mkdir(exist_ok=True)
            logger.info(f'正在导出 {i}/{len(selected)}：{names[kind]}')
            if kind == 'rf':
                details.update(_export_rf(params, folder, logger))
                model_paths.append((folder / 'wire_rf.onnx').relative_to(stage))
                continue
            if kind == 'hrnet':
                from field_hrnet_onnx import export_hrnet as exporter
            elif kind == 'sam2unet':
                from field_sam2unet_onnx import export_sam2unet as exporter
            else:
                from field_sam2hrnet_onnx import export_sam2hrnet as exporter
            config = dict(params, checkpoint=params[inputs[kind]], threshold=params.get('hr_threshold', 0.5))
            contract = exporter(config, folder, logger)
            assets = Path(__file__).resolve().parents[1] / '_app'
            shutil.copyfile(assets / 'hrnet_onnx_guide.txt', folder / 'CSharp接入说明.txt')
            shutil.copyfile(assets / 'HrnetTileExample.cs', folder / 'SegmentationTileExample.cs')
            model_paths.append((folder / contract['model_file']).relative_to(stage))
        stage.rename(task)
    logger.info(f'模型和 C# 接入资料已保存到 {task}')
    result = dict(success=True, message=f'{mode}已完成', output_dir=str(task),
                  model_files=[str(task / rel) for rel in model_paths], **details)
    if len(model_paths) == 1:
        result['model_file'] = str(task / model_paths[0])
    return result
