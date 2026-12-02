"""Train the random forest on reviewed wire components."""

TOOL_NAME = '5、金线随机森林训练'
TOOL_CATEGORY = '一键建模'
TOOL_DESC = '从已审核的分类 PNG 学习金线形状：0 为背景，128 为 OK，255 为 NG。支持已有分类库，保存模型及漏检、误报明细。'
RUNTIME = 'app'
TOOL_PARAM_GROUPS = [
    {'id': 'base', 'title': '样本与输出', 'expanded': True},
    {'id': 'training', 'title': '训练与验证参数', 'expanded': True},
]
PARAMS = [
    {'name': 'dataset_dir', 'label': '分类标注文件夹或样本总目录', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '直接选 4 号的输出文件夹即可。训练只读取里面的分类 PNG，无需原图和二值 mask。如需合用旧分类库和「分类标注」，可选样本总目录。'},
    {'name': 'output_dir', 'label': '训练输出文件夹', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '每次训练会在这里新建一个模型结果目录。'},
    {'name': 'threshold', 'label': '判为 NG 的分数阈值', 'type': 'float', 'default': 0.5,
     'min': 0.01, 'max': 0.99, 'step': 0.01, 'decimals': 2, 'group': 'training', 'show_in_simple': True},
    {'name': 'val_ratio', 'label': '验证集原图占比', 'type': 'float', 'default': 0.20,
     'min': 0, 'max': 0.90, 'step': 0.05, 'decimals': 2, 'group': 'training', 'show_in_simple': True},
    {'name': 'n_estimators', 'label': '森林树数', 'type': 'int', 'default': 300,
     'min': 1, 'max': 2000, 'group': 'training', 'show_in_simple': True},
    {'name': 'min_samples_leaf', 'label': '叶节点最少样本数', 'type': 'int', 'default': 2,
     'min': 1, 'max': 1000, 'group': 'training', 'show_in_simple': True},
    {'name': 'seed', 'label': '分组和训练随机种子', 'type': 'int', 'default': 42,
     'min': 0, 'max': 2147483647, 'group': 'training', 'show_in_simple': True},
    {'name': 'n_jobs', 'label': 'CPU 并行数', 'type': 'int', 'default': 2,
     'min': 1, 'max': 32, 'group': 'training', 'show_in_simple': True},
]


def run(params, logger):
    from wire_shape_training import run_rf_training
    return run_rf_training(params, logger)
