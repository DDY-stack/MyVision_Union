from field_hrnet_training import run_training, training_params

TOOL_NAME = '3、HRNet 重新训练'
TOOL_CATEGORY = '一键建模'
TOOL_DESC = '载入上一轮 HRNet 分割权重继续微调。可用新旧样本制作临时切片，或复用已有数据集。批大小默认为 4，保存本次最后一轮权重。'
RUNTIME = 'gpu'
TOOL_PARAM_GROUPS = [
    {'id': 'base', 'title': '基本设置', 'expanded': True},
    {'id': 'dataset', 'title': '第一步：制作数据集', 'expanded': True},
    {'id': 'train', 'title': '第二步：训练模型', 'expanded': True},
]
PARAMS = training_params(finetune=True)


def run(params, logger):
    return run_training(params, logger, finetune=True)
