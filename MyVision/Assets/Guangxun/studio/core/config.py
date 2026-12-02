# -*- coding: utf-8 -*-
"""
config.py —— 配置文件读写

config.json 是贯穿「数据集建立 / 模型训练 / 检测推理」三模块的共享地基：
数据集建立时产出它，训练和推理复用同一套配准参数，保证训练/推理数据分布一致。

结构示例见 DEFAULT_CONFIG。
"""
import json
import copy


DEFAULT_CONFIG = {
    "version": "2.0",
    # 当前选中的板块：tia / guiguang_diff / guiguang_padim
    "active_module": "tia",
    "bmdianqiyuanjian": {
        "view": "AN1",
        "templates": {"AN1": "templates/AN1_v8.npz", "AN2": "", "AN3": "",
                      "DIANQIYUANJIAN1": "", "DIANQIYUANJIAN2": ""},
    },
    # ---- TIA 板块（保留原字段，兼容旧 config.json）----
    # 单一配准参数（参考图 + ROI + 隔离带），统一 TIA 不分版型
    "board": None,
    # PaDiM 模型参数（全局，所有版型共用）
    "padim": {
        "backbone": "resnet18",
        "layers": ["layer1", "layer2", "layer3"],
        "n_features": 100,
        # 输入尺寸 [H, W]：固定高分辨率，接近原图，不随产线分辨率变
        "target_size": [950, 760],
    },
    # 检测参数
    "detect": {
        "threshold": 0.30,        # 判定阈值，训练时自动标定会覆盖它
        "auto_threshold": True,   # 是否在训练后用验证集自动标定阈值
        "threshold_ratio": 0.30,  # 自动阈值公式：OK最高 + ratio*(NG最低 - OK最高)，偏向保守不漏
    },

    # ---- GUIGUANG(差分) 板块 ----
    "diff": {
        # 最近一次模板包目录（模板构建产出 / 检测推理读入）
        "template_dir": "",
        # 差分阈值参数（模板构建时写入 params.json）
        "pct": 99.7,
        "min_area": 60,
        "open_k": 3,
        "max_aspect": 0,
    },

    # ---- GUIGUANG(PaDiM) 板块（独立于 TIA 的一套）----
    "guiguang_padim": {
        # 单一配准参数，独立于 TIA
        "board": None,
        "padim": {
            "backbone": "resnet18",
            "layers": ["layer1", "layer2", "layer3"],
            # n_features 降到 50：PaDiM 的 inv_covariance 存完整协方差矩阵，
            # 大小 = n_patches × n_features² × 4 字节。1000×800 下 n_features=100
            # 会到 2.6GB（踩 torch zip64 保存 bug），降到 50 后约 0.7GB，安全。
            "n_features": 50,
            # 输入尺寸 [H, W]：GUIGUANG 裁剪图约 3320×4250（宽:高≈0.78）。
            # 1000×800 保留淡点细节，配合 n_features=50 让模型文件 <1GB。
            "target_size": [1000, 800],
        },
        "detect": {
            "threshold": 0.30,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },

    # ---- GELIQI（隔离器）板块：PatchCore 无监督，无需配准裁剪 ----
    # GELIQI 与 GELIQICEMIAN 同属此模块。参数与验证用软件（develop-proj_UnsupervisedGUI）
    # 对齐：backbone=wide_resnet50_2，输入 256×256（anomalib 默认，验证效果好），
    # 阈值训练时自动标定（内化，UI 不暴露）。
    "geliqi": {
        "patchcore": {
            "backbone": "wide_resnet50_2",
            "layers": ["layer2", "layer3"],
            "coreset_sampling_ratio": 0.1,
            "num_neighbors": 9,
            # 输入尺寸 [H, W]：固定 256×256（与验证一致，不随原图分辨率变）
            "target_size": [256, 256],
        },
        "detect": {
            "threshold": 0.5,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },

    # ---- TOUJING（透镜）板块：PatchCore 无监督，与 GELIQI 共享同一引擎 ----
    # 差异只在「数据」：TOUJING 拿的是整张原图（一张图里 4 颗透镜），训练/推理前
    # 先按「绝对位置框」批量抠成多张待测图（见 core/crop.py），再走和 GELIQI 完全
    # 一样的 train_patchcore / GeliqiModel / infer_geliqi。这就是「UI 归属分离、
    # 内置代码共享」：crop 是 TOUJING 独有，PatchCore 引擎两板块共用。
    "toujing": {
        # 抠图：框配置 json（画框后保存）+ 原图文件夹 + 抠图输出文件夹
        "crop": {
            "boxes_file": "",   # 绝对位置框配置 json 路径
            "src_folder": "",   # 原图文件夹（整条条带图）
            "out_folder": "",   # 抠图输出文件夹（按 OK/NG 分好喂训练/推理）
        },
        "patchcore": {
            "backbone": "wide_resnet50_2",
            "layers": ["layer2", "layer3"],
            "coreset_sampling_ratio": 0.1,
            "num_neighbors": 9,
            "target_size": [256, 256],
        },
        "detect": {
            "threshold": 0.5,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },

    # ---- BMJSZ（板面金手指）板块：PatchCore 无监督，与 GELIQI 共享同一引擎 ----
    # 与 GELIQI 完全一致：直接读单张金手指图（1284×3175 板边金手指），无需配准/抠图。
    # 参数与 GELIQI 对齐：backbone=wide_resnet50_2，输入 256×256，阈值自动标定。
    "bmjsz": {
        "patchcore": {
            "backbone": "wide_resnet50_2",
            "layers": ["layer2", "layer3"],
            "coreset_sampling_ratio": 0.1,
            "num_neighbors": 9,
            "target_size": [256, 256],
        },
        "detect": {
            "threshold": 0.5,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },

    # ---- PD（奶嘴）板块：PatchCore 无监督 + 配准裁剪（TIA 模式）----
    # 奶嘴在每张原图里位置漂移大，绝对框框不住，所以训练读「奶嘴单图」、
    # 推理端把配准+裁剪参数一起加载、现场配准裁剪后喂引擎（同 TIA 的训练/推理解耦）。
    # register：jianjie 条带 matchTemplate 平移配准 + 4 奶嘴框映射裁剪（见 core/pd_register.py）。
    #   配准参数 tab 里：左窗画 jianjie_detect 多边形（取外接 bbox 作 jianjie_bbox 模板），
    #   点「配准」后右窗显示条带区域（左移含 FA 板），在右窗框 4 奶嘴框，保存时把奶嘴框
    #   从右窗裁剪图坐标转回参考图坐标存入 boxes。jianjie_polygon 为左窗回填用的多边形顶点
    #   （保存时动态写入，DEFAULT 里不列）。
    # 引擎与 GELIQI 共享（PatchCore，wide_resnet50_2，256×256，阈值自动标定）。
    "pd": {
        "register": {
            "reference_image": "",          # 参考图绝对路径
            "jianjie_bbox": [0, 0, 0, 0],   # jianjie 条带框 [x0,y0,x1,y1]（参考图坐标，多边形外接矩形）
            "boxes": [],                    # 4 个奶嘴框 [[x0,y0,x1,y1], ...]（参考图坐标）
            "roi_size": 60,                 # 裁剪出的波导口 ROI 边长（px）
            "clahe": {"clipLimit": 3.0, "tileGridSize": [16, 16]},
        },
        "patchcore": {
            "backbone": "wide_resnet50_2",
            "layers": ["layer2", "layer3"],
            "coreset_sampling_ratio": 0.1,
            "num_neighbors": 9,
            "target_size": [256, 256],
        },
        "detect": {
            "threshold": 0.5,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },

    # ---- COCJIBAN（极板）板块：PatchCore 无监督 + 摆正配准裁剪（同 PD 模式）----
    # 极板无夹具，整板平移+旋转漂移，且芯片贴片相对金板有逐张偏差 δ，绝对框框不住，
    # 所以训练读「芯片块单图」、推理端把配准+裁剪参数一起加载、现场摆正+精修+裁剪后喂引擎。
    # register：分别摆正（上下长矩形各自检角度、各自绕质心旋转）+ 检测区 offset + NCC 精修
    # （见 core/cocjiban_register.py）。上下长矩形不平行（相对角度 0.2°~1°），故不能整体摆正。
    #   配准参数 tab 里：加载参考图后分别摆正、左右两窗各显示一个矩形，各画 1 个芯片框，
    #   保存时自动标定 offset/sizes/tpls。boxes 存「各自摆正图」坐标，顺序 [上框, 下框]。
    # 口径（2026-11-30 评估结论）：backbone=resnet18、layers=layer2/3、输入 832×232
    # （向下取、保持原始宽高比 3.57，比向上放大 1024×288 更快且 AUROC/F1=1.0）。
    "cocjiban": {
        "register": {
            "reference_image": "",          # 参考图绝对路径
            "boxes": [],                    # 2 个芯片检测区框 [[x0,y0,x1,y1], ...]（各自摆正图坐标，[上,下]）
            "search": 100,                  # NCC 精修搜索半窗（px）
            "score_th": 0.55,               # NCC 低分阈值（低于此分不精修、保持固定偏移）
            "margin": [120, 30, 120, 120],  # 摆正后裁剪矩形小图边距 [上,下,左,右]；下=30 排除游离键合点排
        },
        "patchcore": {
            "backbone": "resnet18",
            "layers": ["layer2", "layer3"],
            "coreset_sampling_ratio": 0.1,
            "num_neighbors": 9,
            "target_size": [232, 832],
        },
        "detect": {
            "threshold": 0.5,
            "auto_threshold": True,
            "threshold_ratio": 0.30,
        },
    },
}


def new_board(name, reference_image, reference_json, roi_label="detect", inset=None):
    """新建一个版型的配准参数。roi_label 是标注 json 里检测区多边形的 label 名。

    inset 是四边独立隔离带宽度 dict：{"top","bottom","left","right"}（单位 px）；
    也接受单个 int（四边统一，向后兼容旧数据）。
    """
    if inset is None:
        inset = {"top": 0, "bottom": 0, "left": 0, "right": 0}
    if isinstance(inset, (int, float)):
        v = int(inset)
        inset = {"top": v, "bottom": v, "left": v, "right": v}
    inset = {k: int(inset.get(k, 0)) for k in ("top", "bottom", "left", "right")}
    return {
        "name": name,
        "reference_image": reference_image,   # 参考图（bmp/png 绝对路径）
        "reference_json": reference_json,     # 参考图对应的 X-AnyLabeling 标注 json
        "roi_label": roi_label,               # json 里作为检测区的 shape label
        "inset": inset,                       # 隔离带宽度 dict（四边独立，px）
    }


def _merge(base, override):
    """把 override 深合并进 base，返回新 dict"""
    out = copy.deepcopy(base)
    if not isinstance(override, dict):
        return out
    for k, v in override.items():
        if k in out and isinstance(out[k], dict) and isinstance(v, dict):
            out[k] = _merge(out[k], v)
        else:
            out[k] = copy.deepcopy(v)
    return out


def load_config(path):
    """读 config.json，用默认值补全缺失字段"""
    with open(path, encoding="utf-8") as f:
        d = json.load(f)
    return _merge(DEFAULT_CONFIG, d)


def save_config(cfg, path):
    """写 config.json（UTF-8，可读缩进）"""
    with open(path, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)
