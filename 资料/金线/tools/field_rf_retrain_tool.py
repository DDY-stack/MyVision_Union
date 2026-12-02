"""Refit a random forest after adding or correcting reviewed wire samples."""

TOOL_NAME = '7、金线随机森林再训练'
TOOL_CATEGORY = '一键建模'
TOOL_DESC = '新增或改判样本后，用累计分类标注重新训练随机森林。沿用上轮训练参数及已有样本的分组，另存新模型。'
RUNTIME = 'app'
TOOL_PARAM_GROUPS = [{'id': 'base', 'title': '上轮模型、累计样本与输出', 'expanded': True}]
PARAMS = [
    {'name': 'previous_model_dir', 'label': '上一轮模型结果目录', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '选择上一次随机森林训练或再训练的结果目录。也支持含随机森林的旧版多方法训练结果。'},
    {'name': 'dataset_dir', 'label': '累计分类标注文件夹或样本总目录', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '选包含上轮样本和新增样本的分类标注输出文件夹，直接读取里面的分类 PNG。也可选择含「分类标注」和旧分类库的样本总目录。'},
    {'name': 'output_dir', 'label': '新模型输出文件夹', 'type': 'dir', 'default': '', 'required': True,
     'group': 'base', 'show_in_simple': True, 'help': '每轮另建结果目录，可与上轮使用同一输出父目录。'},
]


def run(params, logger):
    from wire_shape_training import run_rf_retraining
    return run_rf_retraining(params, logger)
