# app 目录 —— 现场交付目录

这里放打包后的免安装版本，**整个 `app\` 文件夹拷到 U 盘即可发到现场**，双击 `guangxun.exe` 运行，无需联网、无需安装 Python / PyTorch / CUDA。

## 启动方式

双击 `guangxun.exe`。首次启动会在 exe 同级自动生成干净的 `config.json`。

## 目录结构

```
app\
  guangxun.exe         ← 双击启动
  _internal\           ← 运行时（4.0GB，勿删、勿改名）
  model_cache\         ← backbone 权重缓存（断网必需，勿删）
  现成模型参数\         ← 现场可直接加载的模型（用户指定交付）
  各板块使用说明\       ← 各板块操作手册（docx）
```

## 现场显卡要求

- 有 NVIDIA 独显（如 RTX 4080 Super）：驱动需 ≥ 580（支持 CUDA 13.0，建议更新到最新）。跑 `nvidia-smi` 看顶部 `CUDA Version` ≥ 13.0 即可。
- 无独显或驱动锁死：软件会自动降级 CPU 运行（慢，但能跑）。

## 重新打包（改源码后）

在 anomalib 环境执行：

```
cd /f/光讯/光讯软件
C:\Users\txing\miniconda3\envs\anomalib\python.exe -m PyInstaller guangxun.spec --noconfirm --clean
```

产物在 `dist\guangxun\`。把 `guangxun.exe` 和 `_internal\` 覆盖到 `app\` 即可（`model_cache`、`现成模型参数`、`各板块使用说明` 不动）。

详见根目录《打包交付与GELIQI模块对接汇总_20261125.md》。
