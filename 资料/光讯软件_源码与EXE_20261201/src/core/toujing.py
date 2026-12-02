# -*- coding: utf-8 -*-
"""
toujing.py —— TOUJING（透镜）检测模块：薄封装，复用 GELIQI 的 PatchCore 引擎

与 GELIQI 检测唯一区别是「数据」，不是「逻辑」：

    - GELIQI 与 TOUJING 的训练/推理输入都是「已裁剪好的单张待测图」。
    - TOUJING 一产品分 TOUJING1 / TOUJING2 两块，每块 4 颗透镜，共 8 颗；
      裁剪后把这 8 颗透镜的单图混在一起训练。
    - 推理时每张单透镜图单独推理，共用一个模型参数（与在线软件「框 ROI 后
      只对 ROI 内推理」完全对齐，推理阶段不再有任何框配置）。

因此本模块只做两件事：
    1. 把「原图 → 单透镜图」的抠图作为独立的数据准备步骤（见 crop.py）；
    2. 训练/推理直接转发给 geliqi.py 的 train_patchcore / GeliqiModel /
       infer_geliqi —— 不复制任何 PatchCore 算法代码。

这就是「UI 归属分离、内置代码共享」：UI 上是独立板块，核心引擎与 GELIQI 共用。

数据流：
    抠图（数据准备）：原图(整条条带) --crop--> 8 张单透镜图(落盘)
    训练：单透镜图(OK/NG) --train_patchcore--> 模型目录
    推理：单透镜图 --infer_geliqi--> 逐张判定（与在线软件一致）
"""
from .geliqi import train_patchcore, GeliqiModel, infer_geliqi, StoppedError


__all__ = ["train_toujing", "infer_toujing", "GeliqiModel", "StoppedError"]


def train_toujing(data_folder, model_dir, cfg, log=None, stop_event=None):
    """TOUJING 训练：直接复用 PatchCore 引擎（数据为已裁剪的单透镜图 OK/NG）。"""
    return train_patchcore(data_folder, model_dir, cfg, log=log,
                           stop_event=stop_event, module_key="toujing")


def infer_toujing(image_paths, model, out_dir, log=None):
    """TOUJING 推理：直接复用 GELIQI 的逐图推理（输入为已裁剪的单透镜图）。

    每张单透镜图单独推理、共用一个模型参数，无任何框配置——与在线软件
    「框 ROI 后只对 ROI 内推理」的接口一致。
    """
    return infer_geliqi(image_paths, model, out_dir, log=log)
