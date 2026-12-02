# -*- coding: utf-8 -*-
"""
labeler.py —— 精简标注器（内嵌在「配准参数」标签页）

两个画布实例各司其职：
1. 左窗（原图）：画「工作区」多边形 —— X-AnyLabeling 流程：左键点一下加顶点，
   连接线跟随鼠标，最后回到第一顶点附近（小吸附）点击闭合
2. 右窗（摆正后图）：画「隔离带」线 —— 两点式：左键点第一个点，橡皮筋跟鼠标，
   左键点第二个点完成，自动算像素长度

通用交互（两个画布都支持）：
- Ctrl + 滚轮：围绕鼠标缩放
- 右键拖动：平移（移动窗口）
- 图片自适应画布尺寸、居中显示（修复"右边下面被裁"的显示 bug）

坐标说明：内部维护 scale + offset，所有回调和输出都是【原图坐标】。
"""
import os
import json
import tkinter as tk

import numpy as np
import cv2
from PIL import Image, ImageTk

SNAP_PX = 12          # 多边形闭合吸附半径（画布像素）
ZOOM_MIN = 0.2
ZOOM_MAX = 10.0
MAX_DISPLAY = 2000    # 显示副本长边上限（px），超出则降采样，消除缩放卡顿


class Labeler(tk.Frame):
    """标注画布组件。

    模式：
        set_mode("polygon")  画多边形（工作区）
        set_mode("line")     画线（隔离带）
        set_mode("none")     无操作
    """

    def __init__(self, master, width=560, height=560):
        super().__init__(master)
        self.canvas = tk.Canvas(self, width=width, height=height, bg="#202020",
                                cursor="crosshair", highlightthickness=0)
        self.canvas.pack(fill="both", expand=True)

        # 图像与显示
        self._img_cv = None       # 原图 BGR（缓存）
        self._img_rgb = None      # 原图 RGB（缓存，缩放用）
        self._photo = None        # 当前显示的 PhotoImage
        self._last_scale = None   # 缓存缩放倍率，pan 时复用避免重缩放
        self._canvas_w = width
        self._canvas_h = height
        self._fit_scale = 1.0
        self._scale = 1.0         # = fit_scale * zoom
        self._zoom = 1.0
        self._pan_x = 0.0
        self._pan_y = 0.0
        self._offset_x = 0.0      # 图像左上角在画布的位置
        self._offset_y = 0.0

        # 标注数据
        self.mode = "none"        # none / polygon / line
        self.polygon = []         # 已完成多边形顶点（原图坐标）
        self.line_pts = None      # [(x0,y0),(x1,y1)] 原图坐标

        self.on_polygon_done = None
        self.on_line_done = None

        # 绘制中状态
        self._tmp_pts = []        # 绘制中的多边形顶点（原图坐标）
        self._line_start = None   # line 第一个点（原图坐标），None=还没点
        self._cursor_xy = None    # 当前鼠标位置（画布坐标）
        self._snap = False        # 是否吸附到第一顶点
        self._pan_start = None
        self._pan0 = (0.0, 0.0)

        self.canvas.bind("<Configure>", self._on_configure)
        self.canvas.bind("<MouseWheel>", self._on_wheel)
        self.canvas.bind("<ButtonPress-1>", self._on_press)
        self.canvas.bind("<B1-Motion>", self._on_motion)
        self.canvas.bind("<ButtonRelease-1>", self._on_release)
        self.canvas.bind("<Motion>", self._on_motion)
        self.canvas.bind("<ButtonPress-3>", self._on_pan_start)
        self.canvas.bind("<B3-Motion>", self._on_pan_move)
        self.canvas.bind("<ButtonRelease-3>", self._on_pan_end)
        self.canvas.bind("<Control-z>", self._on_undo)
        self.canvas.bind("<Control-Z>", self._on_undo)

    # ---------- 图片 ----------
    def load_image(self, path):
        img = cv2.imdecode(np.fromfile(path, dtype=np.uint8), cv2.IMREAD_COLOR)
        if img is None:
            raise RuntimeError("读图失败：%s" % path)
        return self.load_image_array(img)

    def load_image_array(self, img):
        """直接显示内存里的图（右窗摆正后图用）。

        为消除缩放卡顿：内部维护一张「显示副本」（长边 <= MAX_DISPLAY 的降采样图），
        所有渲染/缩放/平移/坐标换算都基于副本；标注坐标对外仍是【原图坐标】，
        通过 self._disp_factor 在两者间换算（等比例，不损失标注精度）。
        """
        self._img_cv = img
        self._img_rgb = cv2.cvtColor(img, cv2.COLOR_BGR2RGB)
        # 生成显示副本
        H, W = img.shape[:2]
        long_side = max(H, W)
        self._disp_factor = max(1.0, long_side / MAX_DISPLAY)   # 原图尺寸 / 副本尺寸
        if self._disp_factor > 1.0:
            dw = int(round(W / self._disp_factor))
            dh = int(round(H / self._disp_factor))
            self._disp_rgb = cv2.resize(self._img_rgb, (dw, dh), interpolation=cv2.INTER_AREA)
        else:
            self._disp_rgb = self._img_rgb
            self._disp_factor = 1.0
        self._zoom = 1.0
        self._pan_x = 0.0
        self._pan_y = 0.0
        self.polygon = []
        self.line_pts = None
        self._tmp_pts = []
        self._line_start = None
        self._cursor_xy = None
        self._snap = False
        self._update_fit_scale()
        self._render()
        return img.shape[1], img.shape[0]

    def has_image(self):
        return self._img_cv is not None

    def get_image(self):
        return self._img_cv

    def load_polygon(self, pts):
        """从已有坐标加载多边形（如从旧 json 读入），显示在画布上"""
        self.polygon = [[int(round(x)), int(round(y))] for x, y in pts]
        self._tmp_pts = []
        self._render()

    # ---------- 显示 ----------
    def _update_fit_scale(self):
        if self._img_cv is None:
            return
        H, W = self._disp_rgb.shape[:2]
        cw = max(self._canvas_w, 10)
        ch = max(self._canvas_h, 10)
        self._fit_scale = min(cw / W, ch / H)

    def _on_configure(self, e):
        if e.width != self._canvas_w or e.height != self._canvas_h:
            self._canvas_w = e.width
            self._canvas_h = e.height
            if self._img_cv is not None:
                self._update_fit_scale()
                self._render()

    def _render(self):
        self.canvas.delete("all")
        if self._img_cv is None:
            return
        H, W = self._disp_rgb.shape[:2]
        self._scale = self._fit_scale * self._zoom
        disp_w = max(1, int(W * self._scale))
        disp_h = max(1, int(H * self._scale))
        self._offset_x = (self._canvas_w - disp_w) / 2 + self._pan_x
        self._offset_y = (self._canvas_h - disp_h) / 2 + self._pan_y

        # 缩放图（基于降采样副本，scale 不变时复用，避免 pan 卡顿）
        if self._photo is None or self._last_scale != self._scale:
            pil = Image.fromarray(self._disp_rgb).resize((disp_w, disp_h), Image.Resampling.LANCZOS)
            self._photo = ImageTk.PhotoImage(pil)
            self._last_scale = self._scale
        self.canvas.create_image(self._offset_x, self._offset_y, anchor="nw",
                                 image=self._photo, tags="image")
        self._redraw_overlays()

    # ---------- 坐标换算 ----------
    def _to_img(self, cx, cy):
        """画布坐标 -> 原图坐标（经副本坐标 × factor）"""
        H, W = self._img_cv.shape[:2]
        x = int(round((cx - self._offset_x) / self._scale * self._disp_factor))
        y = int(round((cy - self._offset_y) / self._scale * self._disp_factor))
        return max(0, min(W - 1, x)), max(0, min(H - 1, y))

    def _to_canvas(self, x, y):
        """原图坐标 -> 画布坐标（先 ÷ factor 到副本坐标）"""
        cx = x / self._disp_factor
        cy = y / self._disp_factor
        return cx * self._scale + self._offset_x, cy * self._scale + self._offset_y

    # ---------- 缩放 / 平移 ----------
    def _on_wheel(self, e):
        if not (e.state & 0x0004):   # Ctrl
            return
        if self._img_cv is None:
            return
        factor = 1.15 if e.delta > 0 else 1 / 1.15
        self._zoom = min(max(self._zoom * factor, ZOOM_MIN), ZOOM_MAX)
        H, W = self._disp_rgb.shape[:2]
        new_scale = self._fit_scale * self._zoom
        new_disp_w = max(1, W * new_scale)
        new_disp_h = max(1, H * new_scale)
        new_center_x = (self._canvas_w - new_disp_w) / 2
        new_center_y = (self._canvas_h - new_disp_h) / 2

        if e.delta > 0:
            # 放大：锚定鼠标位置（鼠标指哪放大哪）
            anchor_x, anchor_y = e.x, e.y
        else:
            # 缩小：锚定画布中心（朝图片居中方向缩小，图片中心逐步回正）
            anchor_x, anchor_y = self._canvas_w / 2.0, self._canvas_h / 2.0

        img_x = (anchor_x - self._offset_x) / self._scale
        img_y = (anchor_y - self._offset_y) / self._scale
        self._pan_x = (anchor_x - img_x * new_scale) - new_center_x
        self._pan_y = (anchor_y - img_y * new_scale) - new_center_y
        self._render()

    def _on_pan_start(self, e):
        self._pan_start = (e.x, e.y)
        self._pan0 = (self._pan_x, self._pan_y)

    def _on_pan_move(self, e):
        if self._pan_start is None:
            return
        self._pan_x = self._pan0[0] + (e.x - self._pan_start[0])
        self._pan_y = self._pan0[1] + (e.y - self._pan_start[1])
        self._render()

    def _on_pan_end(self, e):
        self._pan_start = None

    # ---------- 鼠标：标注 ----------
    def _on_press(self, e):
        self.canvas.focus_set()                 # 让画布接收键盘事件（Ctrl+Z）
        if self._img_cv is None:
            return
        if self.mode == "polygon":
            if self._snap and len(self._tmp_pts) >= 3:
                self._finish_polygon()          # 吸附闭合
            else:
                self._tmp_pts.append(self._to_img(e.x, e.y))   # 存原图坐标，跟图走
                self._snap = False
                self._render()
        elif self.mode == "line":
            if self._line_start is None:
                # 第一个点
                self._line_start = self._to_img(e.x, e.y)
                self._cursor_xy = (e.x, e.y)
                self._render()
            else:
                # 第二个点：连线完成
                ix0, iy0 = self._line_start
                ix1, iy1 = self._to_img(e.x, e.y)
                self.line_pts = [(ix0, iy0), (ix1, iy1)]
                self._line_start = None
                self._cursor_xy = None
                w = int(round(np.hypot(ix1 - ix0, iy1 - iy0)))
                self._render()
                if self.on_line_done:
                    self.on_line_done(w)

    def _on_motion(self, e):
        if self._img_cv is None:
            return
        self._cursor_xy = (e.x, e.y)
        if self.mode == "polygon" and self._tmp_pts:
            if len(self._tmp_pts) >= 3:
                fx, fy = self._to_canvas(*self._tmp_pts[0])
                d = np.hypot(e.x - fx, e.y - fy)
                self._snap = d <= SNAP_PX
            self._render()
        elif self.mode == "line" and self._line_start is not None:
            self._render()

    def _on_release(self, e):
        pass

    def _finish_polygon(self):
        if len(self._tmp_pts) >= 3:
            self.polygon = [list(p) for p in self._tmp_pts]   # 已是原图坐标
            self._tmp_pts = []
            self._snap = False
            self._render()
            if self.on_polygon_done:
                self.on_polygon_done(list(self.polygon))
        else:
            self._tmp_pts = []
            self._snap = False
            self._render()

    def _on_undo(self, e=None):
        """Ctrl+Z 后退：先撤销绘制中的顶点/线的第一个点，再撤销已完成多边形，最后撤销已量的线"""
        if self._tmp_pts:
            self._tmp_pts.pop()
            self._snap = False
            self._render()
        elif self.polygon:
            self.polygon = []
            self._render()
        elif self._line_start is not None:
            self._line_start = None
            self._cursor_xy = None
            self._render()
        elif self.line_pts:
            self.line_pts = None
            self._render()

    # ---------- 绘制 ----------
    def _redraw_overlays(self):
        self.canvas.delete("overlay")

        # 已完成多边形（红）
        if self.polygon:
            pts_c = [self._to_canvas(x, y) for x, y in self.polygon]
            if len(pts_c) >= 2:
                for i in range(len(pts_c) - 1):
                    self.canvas.create_line(pts_c[i][0], pts_c[i][1], pts_c[i + 1][0], pts_c[i + 1][1],
                                            fill="#ff5b52", width=2, tags="overlay")
                self.canvas.create_line(pts_c[-1][0], pts_c[-1][1], pts_c[0][0], pts_c[0][1],
                                        fill="#ff5b52", width=2, tags="overlay")
            for x, y in pts_c:
                self.canvas.create_oval(x - 3, y - 3, x + 3, y + 3, fill="#ff5b52",
                                        outline="#ff5b52", tags="overlay")
            cx = min(p[0] for p in pts_c)
            cy = min(p[1] for p in pts_c)
            self.canvas.create_text(cx + 4, cy - 10, anchor="sw", text="工作区 %d点" % len(self.polygon),
                                    fill="#ff5b52", font=("Consolas", 10, "bold"), tags="overlay")

        # 绘制中的多边形（橙），含橡皮筋与吸附（顶点存原图坐标，绘制时转画布）
        if self._tmp_pts:
            pts_c = [self._to_canvas(x, y) for x, y in self._tmp_pts]
            first = pts_c[0]
            for i, (x, y) in enumerate(pts_c):
                c = "#00e676" if (i == 0 and self._snap) else "#ff8a80"
                self.canvas.create_oval(x - 3, y - 3, x + 3, y + 3, fill=c, outline=c, tags="overlay")
            for i in range(len(pts_c) - 1):
                self.canvas.create_line(pts_c[i][0], pts_c[i][1],
                                        pts_c[i + 1][0], pts_c[i + 1][1],
                                        fill="#ff8a80", width=1, tags="overlay")
            if self._cursor_xy is not None:
                lx, ly = pts_c[-1]
                ex, ey = first if self._snap else self._cursor_xy
                self.canvas.create_line(lx, ly, ex, ey, fill="#ff8a80", width=1, dash=(4, 3), tags="overlay")
                if len(self._tmp_pts) >= 3 and not self._snap:
                    self.canvas.create_line(self._cursor_xy[0], self._cursor_xy[1],
                                            first[0], first[1], fill="#888888", width=1,
                                            dash=(2, 4), tags="overlay")
            if self._snap:
                r = SNAP_PX
                self.canvas.create_oval(first[0] - r, first[1] - r, first[0] + r, first[1] + r,
                                        outline="#00e676", width=2, tags="overlay")

        # 绘制中的线（蓝虚线，两点式：第一点已定，橡皮筋跟鼠标）
        if self.mode == "line" and self._line_start is not None and self._cursor_xy is not None:
            sx, sy = self._to_canvas(*self._line_start)
            self.canvas.create_line(sx, sy, self._cursor_xy[0], self._cursor_xy[1],
                                    fill="#4dd7ff", width=2, dash=(4, 3), tags="overlay")
            self.canvas.create_oval(sx - 3, sy - 3, sx + 3, sy + 3,
                                    fill="#4dd7ff", outline="#4dd7ff", tags="overlay")

        # 已完成的线（蓝）
        if self.line_pts:
            (px0, py0), (px1, py1) = self.line_pts
            cx0, cy0 = self._to_canvas(px0, py0)
            cx1, cy1 = self._to_canvas(px1, py1)
            self.canvas.create_line(cx0, cy0, cx1, cy1, fill="#4dd7ff", width=2, tags="overlay")
            w = int(round(np.hypot(px1 - px0, py1 - py0)))
            self.canvas.create_text((cx0 + cx1) / 2, (cy0 + cy1) / 2 - 8,
                                    text="%dpx" % w, fill="#4dd7ff",
                                    font=("Consolas", 11, "bold"), tags="overlay")

    # ---------- 模式与清空 ----------
    def set_mode(self, mode):
        self.mode = mode
        self._tmp_pts = []
        self._line_start = None
        self._snap = False
        self.canvas.configure(cursor="crosshair" if mode in ("polygon", "line") else "arrow")
        self._render()

    def clear(self):
        self.polygon = []
        self.line_pts = None
        self._tmp_pts = []
        self._line_start = None
        self._snap = False
        self.canvas.delete("overlay")

    # ---------- 输出 ----------
    def get_json(self, image_path, roi_label="detect"):
        """生成 X-AnyLabeling 兼容 json（含工作区多边形），供 align.py 直接读"""
        H, W = self._img_cv.shape[:2]
        shapes = []
        if self.polygon and len(self.polygon) >= 3:
            shapes.append({
                "label": roi_label,
                "points": [[float(x), float(y)] for x, y in self.polygon],
                "shape_type": "polygon",
                "flags": {},
                "group_id": None,
            })
        return {
            "version": "3.2.6",
            "flags": {},
            "shapes": shapes,
            "imagePath": os.path.basename(image_path),
            "imageData": None,
            "imageHeight": H,
            "imageWidth": W,
        }
