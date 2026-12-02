# -*- mode: python ; coding: utf-8 -*-
"""
PyInstaller 打包配置 —— 光讯离线检测软件（四模块集成）
=====================================================
打包命令（在 anomalib 环境下）：
    cd /f/光讯/光讯软件
    /c/Users/txing/miniconda3/envs/anomalib/Scripts/pyinstaller.exe guangxun.spec

产物在 dist/guangxun/，主程序 guangxun.exe（onedir 模式，启动快）。

与验证软件 develop-proj_UnsupervisedGUI 的 anomaly_gui.spec 同源，差异：
  - 入口 app.py（tkinter GUI，非 PySide6）
  - 无需 PySide6；显式收集 conda 的 tcl/tk
  - 权重缓存（wide_resnet50_2 / resnet18）不打进 exe，单独放 exe 同级的
    model_cache/ 目录，由 app.py 顶部 _setup_offline_cache() 设置 HF_HOME/TORCH_HOME。
"""

import os
import sys
from PyInstaller.utils.hooks import (
    collect_submodules, collect_data_files, collect_dynamic_libs,
    collect_all, copy_metadata,
)

# ============ 配置开关 ============
SHOW_CONSOLE = False        # False=隐藏控制台（现场交付），True=调试看日志

ROOT = os.path.dirname(os.path.abspath(SPEC))   # 项目根目录
SRC = os.path.join(ROOT, 'src')

hiddenimports = []
datas = []
binaries = []

# ============ 收集三方库（动态 import / 运行时读文件，必须 collect_all） ============
for _pkg in [
    'anomalib',
    'huggingface_hub',   # timm 加载 backbone 必需
    'timm',              # anomalib 加载 backbone 用
    'lightning_fabric',  # version.info 运行时读取
    'pytorch_lightning',
    'safetensors',
    'torchmetrics',
    'kornia',            # anomalib 2.4.1 依赖
]:
    try:
        _d, _b, _h = collect_all(_pkg)
        datas += _d
        binaries += _b
        hiddenimports += _h
        print(f'[spec] collect_all({_pkg}): {len(_h)} 模块, {len(_d)} 数据')
    except Exception as _e:
        print(f'[spec] 警告: collect_all({_pkg}) 失败: {_e}')

# ============ lightning 主包补充 ============
hiddenimports += collect_submodules('lightning')
datas += collect_data_files('lightning')
hiddenimports += collect_submodules('lightning_utilities')
datas += collect_data_files('lightning_utilities')

# ============ torch / torchvision（体积大，含 CUDA DLL） ============
hiddenimports += collect_submodules('torch')
datas += collect_data_files('torch')
binaries += collect_dynamic_libs('torch')
hiddenimports += collect_submodules('torchvision')
datas += collect_data_files('torchvision')
binaries += collect_dynamic_libs('torchvision')

# ============ 其他三方库 ============
for _pkg in ['PIL', 'scipy', 'sklearn', 'matplotlib', 'jsonargparse', 'omegaconf']:
    try:
        hiddenimports += collect_submodules(_pkg)
        datas += collect_data_files(_pkg)
    except Exception:
        pass

for _pkg in ['requests', 'urllib3', 'filelock', 'tqdm', 'yaml',
             'typing_extensions', 'packaging', 'regex', 'hydra_core']:
    try:
        hiddenimports += collect_submodules(_pkg)
    except Exception:
        pass

# ============ 包元数据（importlib.metadata.version() 运行时需要） ============
for _pkg in ['anomalib', 'torch', 'torchvision', 'torchmetrics', 'lightning',
             'lightning_fabric', 'pytorch_lightning', 'lightning_utilities',
             'timm', 'certifi', 'numpy', 'scipy', 'pandas', 'scikit-learn', 'sklearn',
             'huggingface_hub', 'safetensors', 'Pillow', 'kornia', 'jsonargparse',
             'matplotlib', 'pydantic', 'omegaconf', 'hydra_core']:
    try:
        datas += copy_metadata(_pkg)
    except Exception:
        pass

# ============ 显式收集 conda 的 tcl/tk（tkinter GUI 必需） ============
try:
    import _tkinter
    _tk_dll_dir = os.path.dirname(_tkinter.__file__)
    binaries += [(_tkinter.__file__, '.')]
    print(f'[spec] _tkinter: {_tkinter.__file__}')
    _lib_bin = os.path.join(sys.prefix, 'Library', 'bin')
    for _dll in ('tcl86t.dll', 'tk86t.dll', 'zlib1.dll'):
        _p = os.path.join(_lib_bin, _dll)
        if os.path.exists(_p):
            binaries += [(_p, '.')]
            print(f'[spec] 收集 {_dll}')
    _lib_lib = os.path.join(sys.prefix, 'Library', 'lib')
    for _sub in ('tcl8.6', 'tk8.6'):
        _p = os.path.join(_lib_lib, _sub)
        if os.path.isdir(_p):
            datas += [(_p, os.path.join('tcl', _sub))]
            print(f'[spec] 收集 tcl 数据 {_sub}')
except Exception as _e:
    print(f'[spec] 警告: 收集 tkinter 失败: {_e}')

# ============ SSL 证书（timm 下载 backbone 需要，虽离线也要带） ============
try:
    import certifi
    datas += [(certifi.where(), 'certifi')]
except Exception:
    pass

# ============ 关键修复：强制使用 conda 环境的 SSL DLL ============
_conda_bin = os.path.join(sys.prefix, 'Library', 'bin')
for _dll in ['libssl-3-x64.dll', 'libcrypto-3-x64.dll', 'libcrypto-1_1-x64.dll', 'libssl-1_1-x64.dll']:
    _src = os.path.join(_conda_bin, _dll)
    if os.path.exists(_src):
        binaries += [(_src, '.')]
        print(f'[spec] 强制使用 conda 的 {_dll}')

# ============ 项目自己的资源：AN 模板 npz ============
_tpl = os.path.join(SRC, 'templates', 'AN1_v8.npz')
if os.path.exists(_tpl):
    datas += [(_tpl, 'templates')]
    print('[spec] 收集 templates/AN1_v8.npz')

# ============ Analysis ============
a = Analysis(
    [os.path.join(SRC, 'app.py')],
    pathex=[SRC],
    binaries=binaries,
    datas=datas,
    hiddenimports=hiddenimports,
    hookspath=[],
    runtime_hooks=[os.path.join(ROOT, 'hook-runtime-stdout.py')],
    excludes=[
        'matplotlib.tests', 'numpy.tests', 'pandas.tests', 'scipy.tests',
        'IPython', 'notebook', 'jupyter', 'pytest',
        'PySide6', 'PyQt5', 'PyQt6',   # 本软件用 tkinter，排除 Qt 减小体积
    ],
    noarchive=False,
)

pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name='guangxun',
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    console=SHOW_CONSOLE,
    disable_windowed_traceback=False,
    icon=None,
)

coll = COLLECT(
    exe,
    a.binaries,
    a.datas,
    strip=False,
    upx=False,
    upx_exclude=[],
    name='guangxun',
)
