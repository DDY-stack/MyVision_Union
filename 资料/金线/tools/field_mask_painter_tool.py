from __future__ import annotations

import sys
from pathlib import Path

TOOL_NAME = '8、画样本'
TOOL_CATEGORY = '样本标注'
TOOL_DESC = '选择原图和 mask 文件夹手工绘制，或选择 HRNet 分割权重为未标图片自动生成 mask。黄色感叹号表示待确认。核对当前图后点“确认样本”即可用于训练，已有修改会一并保存。'
RUNTIME = 'app'
PARAMS = []


def run(params, logger):
    app_root = str(Path(__file__).resolve().parents[1] / '_app')
    if app_root not in sys.path:
        sys.path.insert(0, app_root)
    from mask_brush_editor import main

    logger.info('打开画样本窗口')
    code = main([])
    return {'success': code == 0, 'message': '画样本窗口已关闭'}
