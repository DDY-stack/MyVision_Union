"""Inspect wire components with the saved random forest."""

TOOL_NAME = '6、金线随机森林推理'
TOOL_CATEGORY = '模型推理'
TOOL_DESC = '从二值 mask 判定金线 OK/NG。可在原图上标出 NG，也可保存三值预测图：背景 0、OK 128、NG 255。'
RUNTIME = 'app'
TOOL_PARAM_GROUPS = [
    {'id': 'base', 'title': '模型、输入与输出', 'expanded': True},
    {'id': 'filter', 'title': '推理前的小斑过滤', 'expanded': True},
    {'id': 'options', 'title': 'NG 判定与导出', 'expanded': True},
]
PARAMS = [
    {'name': 'model_dir', 'label': '随机森林模型结果目录', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '选择含 rf.npz 和 shape_models.json 的任务目录，也支持旧版多方法训练保存的随机森林。'},
    {'name': 'image_dir', 'label': '原图文件夹（绘制 Overlay 时选择）', 'type': 'dir', 'default': '',
     'group': 'base', 'show_in_simple': True, 'help': '留空时对每张二值 mask 输出一张同尺寸的三值预测 PNG。'},
    {'name': 'mask_dir', 'label': '待检二值 mask 文件夹（0 / 255）', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True},
    {'name': 'output_dir', 'label': '推理输出文件夹', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True},
    {'name': 'threshold', 'label': 'NG 阈值（0 沿用模型设置）', 'type': 'float', 'default': 0.0,
     'min': 0, 'max': 1, 'step': 0.01, 'decimals': 2, 'group': 'options', 'show_in_simple': True},
    {'name': 'filter_mode', 'label': '小斑过滤方式', 'type': 'choice', 'default': '按本图面积自动过滤',
     'options': ['按本图面积自动过滤', '手动面积和环斑过滤', '关闭小斑过滤'], 'group': 'filter', 'show_in_simple': True,
     'help': '自动模式从大块往小块寻找至少 4 倍的面积差距。大块至少 3 个，小块合计最多占前景面积的 5%。保留触边块，余下的小块至少有 2 个才过滤。'},
    {'name': 'min_area', 'label': '最小连通域面积（原图像素数）', 'type': 'int', 'default': 100,
     'min': 0, 'max': 100000000, 'group': 'filter', 'show_in_simple': True,
     'visible_when': ['filter_mode', '手动面积和环斑过滤'],
     'help': '统计原尺寸下每个独立前景区域的白色像素。小于此值的整块跳过分类和描边，填 0 关闭面积过滤。'},
    {'name': 'max_ring_span', 'label': '小环斑最大长边（原图像素）', 'type': 'int', 'default': 60,
     'min': 0, 'max': 100000, 'group': 'filter', 'show_in_simple': True,
     'visible_when': ['filter_mode', '手动面积和环斑过滤'],
     'help': '仅过滤不接触图边的独立小环斑。外框长边不超过此值、长宽比不超过 2，且闭合孔洞占填实面积至少 5%。填 0 关闭环斑过滤。'},
    {'name': 'save_class_masks', 'label': '三值预测图', 'type': 'bool', 'default': False,
     'checkbox_text': '有原图时同时导出全部三值预测 PNG', 'group': 'options', 'show_in_simple': True,
     'help': '按输入子目录保存。背景和滤除的小斑为 0，OK 为 128，NG 为 255。预测单独保存，人工审核样本由 4 号提交。'},
    {'name': 'save_all', 'label': 'Overlay 输出范围', 'type': 'bool', 'default': False,
     'checkbox_text': '同时保存没有检出 NG 的图（含绿色轮廓）', 'group': 'options', 'show_in_simple': True,
     'help': '默认仅导出含 NG 的图。每张 Overlay 都画出过滤后保留的前景轮廓，金线附近放不下的标签排在图外右侧。'},
]


def run(params, logger):
    from wire_shape_inference import run_rf_inference
    return run_rf_inference(params, logger)
