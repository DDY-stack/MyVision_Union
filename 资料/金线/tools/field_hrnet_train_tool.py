from field_hrnet_training import run_training, training_params

TOOL_NAME = '1、HRNet 训练'
TOOL_CATEGORY = '一键建模'
TOOL_DESC = '默认使用 HRNet-W32，批大小为 4。完整流程使用临时切片训练，只保存最后一轮权重。选择“仅制作数据集”可单独保留切片。'
RUNTIME = 'gpu'
TOOL_PARAM_GROUPS = [
    {'id': 'base', 'title': '基本设置', 'expanded': True},
    {'id': 'dataset', 'title': '第一步：制作数据集', 'expanded': True},
    {'id': 'train', 'title': '第二步：训练模型', 'expanded': True},
]
PARAMS = training_params()


def run(params, logger):
    return run_training(params, logger)
