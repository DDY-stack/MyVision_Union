# -*- coding: utf-8 -*-
"""
localize.py —— 缺陷定位（可插拔）

当前实现：从 PaDiM 异常热力图找缺陷位置（热力峰值 + 连通块）。
以后若要更高精度定位（如差分定位），可新增函数替换这里，不动主流程。
"""
import numpy as np
import cv2


def localize_heatmap(amap, out_hw, topk=5, pct=0.90, min_area=4):
    """从异常热力图定位缺陷。

    参数：
        amap: (H, W) float 异常分数图（PaDiM anomaly_map squeeze 后）
        out_hw: (H, W) 目标坐标系尺寸（标准裁剪图尺寸）
        topk: 最多返回几个缺陷
        pct: 分割阈值（归一化后取该分位以上为缺陷区）
        min_area: 最小连通块面积（过滤噪点）

    返回：list[dict]，每项 {'x','y','area','peak'}，坐标在 out_hw 坐标系。
    """
    h, w = out_hw
    if amap is None or amap.size == 0:
        return []
    if amap.shape[0] != h or amap.shape[1] != w:
        amap = cv2.resize(amap, (w, h), interpolation=cv2.INTER_LINEAR)
    lo, hi = np.percentile(amap, [5, 99.5])
    norm = np.clip((amap - lo) / (hi - lo + 1e-8), 0, 1)
    thr = np.percentile(norm, pct * 100)
    mask = (norm > thr).astype(np.uint8)
    n, labels, stats, _ = cv2.connectedComponentsWithStats(mask, 8)
    defects = []
    for i in range(1, n):
        area = int(stats[i, cv2.CC_STAT_AREA])
        if area < min_area:
            continue
        cx = int(stats[i, cv2.CC_STAT_LEFT] + stats[i, cv2.CC_STAT_WIDTH] // 2)
        cy = int(stats[i, cv2.CC_STAT_TOP] + stats[i, cv2.CC_STAT_HEIGHT] // 2)
        peak = float(norm[labels == i].max())
        defects.append({"x": cx, "y": cy, "area": area, "peak": round(peak, 3)})
    defects.sort(key=lambda d: -d["peak"])
    return defects[:topk]
