# -*- coding: utf-8 -*-
"""
bmjsz.py —— BMJSZ（板面金手指）检测模块：薄封装，复用 GELIQI 的 PatchCore 引擎

与 GELIQI 检测唯一区别是「数据」，不是「逻辑」：

    - GELIQI / TOUJING / BMJSZ 的训练与推理输入都是「已裁剪好的单张待测图」。
    - BMJSZ 一产品只有一张金手指图（1284×3175 板边金手指，统一 bmp），
      无需配准、也无需抠图，直接读原图训练/推理。

因此本模块只做一件事：训练/推理直接转发给 geliqi.py 的 train_patchcore /
GeliqiModel / infer_geliqi —— 不复制任何 PatchCore 算法代码。

这就是「UI 归属分离、内置代码共享」：UI 上是独立板块，核心引擎与 GELIQI 共用。

数据流：
    训练：单张金手指图(OK/NG) --train_patchcore--> 模型目录
    推理：单张金手指图 --infer_geliqi--> 逐张判定
"""
from .geliqi import train_patchcore, GeliqiModel, infer_geliqi, StoppedError


__all__ = ["train_bmjsz", "infer_bmjsz", "GeliqiModel", "StoppedError"]


def train_bmjsz(data_folder, model_dir, cfg, log=None, stop_event=None):
    """BMJSZ 训练：直接复用 PatchCore 引擎（数据为单张金手指图 OK/NG）。"""
    return train_patchcore(data_folder, model_dir, cfg, log=log,
                           stop_event=stop_event, module_key="bmjsz")


def infer_bmjsz(image_paths, model, out_dir, log=None):
    """BMJSZ 推理：直接复用 GELIQI 的逐图推理（输入为单张金手指图）。

    每张金手指图单独推理、共用一个模型参数，无任何框/配准——与 GELIQI 一致。
    """
    return infer_geliqi(image_paths, model, out_dir, log=log)
