"""Launch the gold-wire component review window in the toolbox app environment."""
from pathlib import Path
import sys


TOOL_NAME = '4、金线 OK/NG 标注'
TOOL_CATEGORY = '样本标注'
TOOL_DESC = '依次选择原图、二值 mask、分类标注输出文件夹。自动配对文件名并逐像素核对已有分类 PNG 的前景，通过后即可标注。'
RUNTIME = 'app'
PARAMS = []


def run(params, logger):
    app_root = str(Path(__file__).resolve().parents[1] / '_app')
    if app_root not in sys.path:
        sys.path.insert(0, app_root)
    from wire_component_editor import main

    logger.info('打开金线 OK/NG 标注窗口')
    code = main([])
    return {'success': code == 0, 'message': '金线 OK/NG 标注窗口已关闭'}
