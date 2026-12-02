# -*- coding: utf-8 -*-
"""
app.py —— 光讯离线检测软件（主界面）

四个同级板块（左侧栏切换）：
    1. TIA 检测：配准参数 / 模型训练 / 检测推理（原 TIA 逻辑，不动）
    2. GUIGUANG 检测(差分)：模板构建 / 检测推理（灰度差分法）
    3. GUIGUANG 检测(PaDiM)：配准参数 / 模型训练 / 检测推理（无监督，独立一套）
    4. BMDIANQIYUANJIAN 元件检测：按视图建立模板、检测与复核

运行：python app.py
"""
import sys
import os
import json
import copy
import threading
import glob


# ---- 离线缓存：把 backbone 预训练权重缓存指向包内/源码旁目录 ----
# timm/anomalib 加载 wide_resnet50_2、resnet18 预训练权重时走 huggingface_hub，
# 现场断网必须用本地缓存，否则模型加载会卡在联网下载。
def _setup_offline_cache():
    if getattr(sys, "frozen", False):                    # PyInstaller 打包版
        _base = os.path.dirname(sys.executable)          # exe 所在目录
    else:                                                # 源码开发版
        _base = os.path.dirname(os.path.abspath(__file__))  # src 目录
    _cache = os.path.join(_base, "model_cache")
    os.environ.setdefault("HF_HOME", os.path.join(_cache, "hf"))
    os.environ.setdefault("TORCH_HOME", os.path.join(_cache, "torch"))
    os.environ.setdefault("HF_HUB_OFFLINE", "1")         # 断网也只用本地缓存


_setup_offline_cache()


import tkinter as tk
from tkinter import ttk, filedialog, messagebox
from PIL import Image, ImageTk

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from core.config import load_config, save_config, new_board, DEFAULT_CONFIG
from core.align import Board, align_preview, imread_u
from core.labeler import Labeler
from core.dataset import build_dataset
from core.train import train_padim
from core.infer import InferenceModel, infer_images
from core.diff import build_template, infer_diff, DiffTemplate
from core.geliqi import train_patchcore, GeliqiModel, infer_geliqi, StoppedError
from core.toujing import train_toujing, infer_toujing
from core.bmjsz import train_bmjsz, infer_bmjsz
from core.crop import load_boxes, save_boxes, crop_batch, crop_batch_dataset
from core.pd import train_pd, infer_pd
from core.pd_register import PDRegister, batch_crop
from core.cocjiban import train_cocjiban, infer_cocjiban
from core.cocjiban_register import (CocjibanRegister, batch_crop as batch_crop_cocjiban,
                                    detect_rects, rectify_rect, MARGIN)
from an_panel import AnPanel
from an_canvas import AnCanvas

if getattr(sys, "frozen", False):
    APP_DIR = os.path.dirname(sys.executable)                # 打包版：exe 同级（可写）
else:
    APP_DIR = os.path.dirname(os.path.abspath(__file__))     # 源码版：src 目录
CONFIG_PATH = os.path.join(APP_DIR, "config.json")

INSET_CN = {"top": "上", "bottom": "下", "left": "左", "right": "右"}


def _row(parent, label, row, value_var=None, browse=None, width=58):
    """一行：标签 + 输入框(+浏览按钮)。返回 Entry"""
    ttk.Label(parent, text=label, width=16).grid(row=row, column=0, sticky="w", padx=(8, 4), pady=3)
    ent = ttk.Entry(parent, width=width)
    ent.grid(row=row, column=1, sticky="we", pady=3)
    if value_var is not None:
        ent.insert(0, str(value_var))
    if browse:
        ttk.Button(parent, text="浏览", width=6, command=lambda: browse(ent)).grid(row=row, column=2, padx=4, pady=3)
    parent.grid_columnconfigure(1, weight=1)
    return ent


class _BoxCanvas(tk.Canvas):
    """画「绝对位置框」的交互画布（TOUJING 抠图用）。

    左键拖动：自由画框；设了固定尺寸则点击/拖动按固定宽高放置。
    右键：撤销最后一个框。
    框坐标始终保存在原图像素坐标系（跨图绝对位置），与 E 盘矩形抠图工具一致。
    """
    COLORS = ["#3acaff", "#ffbb41", "#6be789", "#f47cbf"]

    def __init__(self, parent, max_boxes=16):
        super().__init__(parent, bg="#151515", highlightthickness=0, cursor="cross")
        self._pil = None            # 原图 PIL Image
        self._photo = None          # 显示用 ImageTk
        self._boxes = []            # [[x,y,w,h]] 原图像素坐标
        self._max = max_boxes
        self._fixed = None          # (w,h) 固定尺寸，None=自由
        self._anchor = None         # 拖拽起点（原图像素）
        self._draft = None          # 拖拽中框（原图像素）
        self.boxes_changed = None   # 回调
        self.bind("<Button-1>", self._on_down)
        self.bind("<B1-Motion>", self._on_move)
        self.bind("<ButtonRelease-1>", self._on_up)
        self.bind("<Button-3>", lambda e: self.undo())
        self.bind("<Configure>", lambda e: self._redraw())

    def set_image(self, path):
        try:
            self._pil = Image.open(path).convert("RGB")
        except Exception:
            self._pil = None
        self._boxes = []
        self._anchor = self._draft = None
        self._redraw()

    def set_fixed(self, size):
        self._fixed = size

    def get_boxes(self):
        return [list(b) for b in self._boxes]

    def set_boxes(self, boxes):
        self._boxes = [list(b) for b in boxes]
        self._redraw()

    def clear(self):
        self._boxes = []
        self._anchor = self._draft = None
        self._redraw()
        self._notify()

    def undo(self):
        if self._boxes:
            self._boxes.pop()
            self._notify()
        self._anchor = self._draft = None
        self._redraw()

    # ---- 坐标映射 ----
    def _layout(self):
        cw = self.winfo_width()
        ch = self.winfo_height()
        if not self._pil or cw <= 2 or ch <= 2:
            return None
        iw, ih = self._pil.size
        scale = min(cw / iw, ch / ih)
        return scale, (cw - iw * scale) / 2, (ch - ih * scale) / 2

    def _to_px(self, ex, ey):
        lay = self._layout()
        if not lay:
            return None
        scale, ox, oy = lay
        iw, ih = self._pil.size
        x = int((ex - ox) / scale)
        y = int((ey - oy) / scale)
        return max(0, min(iw, x)), max(0, min(ih, y))

    def _on_down(self, e):
        if not self._pil:
            return
        p = self._to_px(e.x, e.y)
        if p is None:
            return
        self._anchor = p
        self._draft = self._snap(p)
        self._redraw()

    def _snap(self, p):
        if not self._fixed:
            return None
        w, h = self._fixed
        iw, ih = self._pil.size
        x = max(0, min(iw - w, p[0] - w // 2))
        y = max(0, min(ih - h, p[1] - h // 2))
        return [x, y, w, h]

    def _on_move(self, e):
        if self._anchor is None or not self._pil:
            return
        p = self._to_px(e.x, e.y)
        if p is None:
            return
        x0, y0 = self._anchor
        if self._fixed:
            self._draft = self._snap(p)
        else:
            self._draft = [min(x0, p[0]), min(y0, p[1]),
                           abs(p[0] - x0), abs(p[1] - y0)]
        self._redraw()

    def _on_up(self, e):
        if self._anchor is None or not self._pil:
            return
        self._on_move(e)
        if self._draft and self._draft[2] > 0 and self._draft[3] > 0 \
                and len(self._boxes) < self._max:
            self._boxes.append(self._draft)
            self._notify()
        self._anchor = self._draft = None
        self._redraw()

    def _notify(self):
        if self.boxes_changed:
            self.boxes_changed()

    def _redraw(self):
        self.delete("all")
        lay = self._layout()
        if not lay or not self._pil:
            return
        scale, ox, oy = lay
        w = max(1, int(self._pil.width * scale))
        h = max(1, int(self._pil.height * scale))
        disp = self._pil.resize((w, h), Image.LANCZOS)
        self._photo = ImageTk.PhotoImage(disp)
        self.create_image(ox, oy, image=self._photo, anchor="nw")
        for i, (x, y, bw, bh) in enumerate(self._boxes):
            self._paint_box(x, y, bw, bh, i, False)
        if self._draft and self._draft[2] > 0 and self._draft[3] > 0:
            self._paint_box(*self._draft, len(self._boxes), True)

    def _paint_box(self, x, y, bw, bh, idx, dashed):
        lay = self._layout()
        scale, ox, oy = lay
        color = self.COLORS[min(idx, 3)]
        x1, y1 = ox + x * scale, oy + y * scale
        x2, y2 = ox + (x + bw) * scale, oy + (y + bh) * scale
        self.create_rectangle(x1, y1, x2, y2, outline=color, width=2,
                              dash=(4, 3) if dashed else None)
        self.create_rectangle(x1, y1, x1 + 26, y1 + 24, fill=color, outline=color)
        self.create_text(x1 + 13, y1 + 12, text=str(idx + 1), fill="#161d23")


class App:
    def __init__(self, root):
        self.root = root
        root.title("光讯离线检测软件")
        root.geometry("1080x800")
        self.config = self._load_config()
        self._build_ui()

    def _load_config(self):
        if os.path.exists(CONFIG_PATH):
            return load_config(CONFIG_PATH)
        cfg = copy.deepcopy(DEFAULT_CONFIG)
        save_config(cfg, CONFIG_PATH)
        return cfg

    # ---------- 通用 ----------
    def _log_writer(self, text_widget):
        def write(msg):
            def _append():
                text_widget.configure(state="normal")
                text_widget.insert("end", msg + "\n")
                text_widget.see("end")
                text_widget.configure(state="disabled")
            self.root.after(0, _append)
        return write

    def _make_log_area(self, parent, row, expand=True, height=10):
        frame = ttk.Frame(parent)
        frame.grid(row=row, column=0, columnspan=3, sticky="nsew", padx=8, pady=8)
        if expand:
            parent.rowconfigure(row, weight=1)
        txt = tk.Text(frame, height=height, state="disabled", wrap="word")
        sb = ttk.Scrollbar(frame, command=txt.yview)
        txt.configure(yscrollcommand=sb.set)
        txt.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        return txt

    def _tr_progress(self, running, status=""):
        def _apply():
            if running:
                self.tr_progress.start(12)
            else:
                self.tr_progress.stop()
            self.tr_status.configure(text=status)
        self.root.after(0, _apply)

    def _run_async(self, fn, log):
        def worker():
            try:
                fn(log)
            except Exception as e:
                import traceback
                log("出错了：%s" % repr(e))
                log(traceback.format_exc())
        threading.Thread(target=worker, daemon=True).start()

    def _save_config(self):
        save_config(self.config, CONFIG_PATH)

    # ---------- 主界面：侧栏 + 右侧面板 ----------
    def _build_ui(self):
        outer = ttk.Frame(self.root)
        outer.pack(fill="both", expand=True)

        # 左侧侧栏：一列板块按钮
        sidebar = ttk.Frame(outer, padding=(6, 10))
        sidebar.pack(side="left", fill="y")
        ttk.Label(sidebar, text="板块", font=("", 11, "bold")).pack(pady=(0, 8))

        self._modules = [
            ("tia", "TIA检测"),
            ("guiguang_diff", "GUIGUANG检测\n(差分)"),
            ("guiguang_padim", "GUIGUANG检测\n(PaDiM)"),
            ("bmdianqiyuanjian", "BMDIANQIYUANJIAN"),
            ("geliqi", "GELIQI检测"),
            ("toujing", "TOUJING检测"),
            ("bmjsz", "BMJSZ检测"),
            ("pd", "PD检测"),
            ("cocjiban", "COCJIBAN检测"),
        ]
        self._module_btns = {}
        for key, label in self._modules:
            b = tk.Button(sidebar, text=label, height=2, relief="raised",
                          command=lambda k=key: self._switch_module(k))
            b.pack(pady=4, fill="x")
            self._module_btns[key] = b

        # 右侧面板容器
        self._panel_host = ttk.Frame(outer)
        self._panel_host.pack(side="left", fill="both", expand=True)

        # 各板块独立面板
        self._panels = {}
        self._panels["tia"] = self._build_tia_panel(self._panel_host)
        self._panels["guiguang_diff"] = self._build_diff_panel(self._panel_host)
        self._panels["guiguang_padim"] = self._build_padim_panel(self._panel_host)
        self._panels["geliqi"] = self._build_geliqi_panel(self._panel_host)
        self._panels["toujing"] = self._build_toujing_panel(self._panel_host)
        self._panels["bmjsz"] = self._build_bmjsz_panel(self._panel_host)
        self._panels["pd"] = self._build_pdn_panel(self._panel_host)
        self._panels["cocjiban"] = self._build_cocjiban_panel(self._panel_host)
        self._panels["bmdianqiyuanjian"] = AnPanel(
            self._panel_host, self.config["bmdianqiyuanjian"], self._save_config)
        def close_window():
            if self._panels["bmdianqiyuanjian"].allow_replace():
                self.root.destroy()
        self.root.protocol("WM_DELETE_WINDOW", close_window)

        # 恢复上次选中的板块
        active = self.config.get("active_module", "tia")
        if active not in self._panels:
            active = "tia"
        self._switch_module(active)

    def _switch_module(self, key):
        self.config["active_module"] = key
        self._save_config()
        for k, b in self._module_btns.items():
            if k == key:
                b.configure(relief="sunken", bg="#4dd7ff")
            else:
                b.configure(relief="raised", bg=self.root.cget("bg"))
        for k, panel in self._panels.items():
            if k == key:
                panel.pack(fill="both", expand=True)
            else:
                panel.pack_forget()

    # ================================================================
    # 板块 1：TIA 检测（原逻辑原样迁移，包成面板）
    # ================================================================
    def _build_tia_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self.tia_nb = nb
        self._build_tab_board(nb)
        self._build_tab_train(nb)
        self._build_tab_infer(nb)
        return panel

    # ---------- TIA 标签页1：配准参数 ----------
    def _build_tab_board(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="配准参数")
        self.board_tab = f

        self.ds_ref_img = _row(f, "参考图", 0, browse=self._browse_file)
        ttk.Button(f, text="加载到画布", command=self._load_ref_img).grid(row=0, column=3, padx=4, pady=3)

        left_tool = ttk.Frame(f)
        left_tool.grid(row=1, column=0, columnspan=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Button(left_tool, text="画工作区", command=lambda: self._set_left_mode("polygon")).pack(side="left")
        ttk.Button(left_tool, text="清除", command=self._clear_left).pack(side="left", padx=4)
        ttk.Label(left_tool, text="左键点顶点，回到起点吸附闭合 · 右键拖动平移 · Ctrl+滚轮缩放").pack(side="left", padx=6)

        right_tool = ttk.Frame(f)
        right_tool.grid(row=1, column=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Label(right_tool, text="量隔离带：").pack(side="left")
        self.inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._inset_measuring = None
        for key, txt in (("top", "上"), ("bottom", "下"), ("left", "左"), ("right", "右")):
            ttk.Button(right_tool, text=txt, width=3,
                       command=lambda k=key: self._start_inset(k)).pack(side="left", padx=2)
        ttk.Button(right_tool, text="清除", command=self._clear_right).pack(side="left", padx=4)
        self.inset_disp = ttk.Label(right_tool, text="上- 下- 左- 右-", foreground="#4dd7ff")
        self.inset_disp.pack(side="left", padx=6)

        self.labeler = Labeler(f, width=500, height=480)
        self.labeler.grid(row=2, column=0, sticky="nsew", padx=(8, 2), pady=4)
        self.labeler.on_polygon_done = self._on_polygon_done

        mid = ttk.Frame(f)
        mid.grid(row=2, column=1, padx=2)
        ttk.Button(mid, text="→", width=4, command=self._do_align).pack(pady=4)
        ttk.Label(mid, text="配准").pack()

        self.labeler_right = Labeler(f, width=500, height=480)
        self.labeler_right.grid(row=2, column=2, sticky="nsew", padx=(2, 8), pady=4)
        self.labeler_right.on_line_done = self._on_line_measured

        f.rowconfigure(2, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)

        self.ds_a = _row(f, "批量配准裁剪", 3, browse=self._browse_dir)
        self.ds_b = _row(f, "输出文件夹", 4, browse=self._browse_dir)
        self.ds_log = self._make_log_area(f, 5)

        def save_board(log):
            ref_img = self.ds_ref_img.get().strip()
            if not ref_img:
                log("先加载参考图")
                return
            if not self.labeler.polygon or len(self.labeler.polygon) < 3:
                log("先在左边画工作区多边形")
                return
            inset = self.inset_values
            if any(v is None for v in inset.values()):
                log("上/下/左/右 四边隔离带都要量完")
                return
            json_path = os.path.splitext(ref_img)[0] + ".json"
            with open(json_path, "w", encoding="utf-8") as fp:
                json.dump(self.labeler.get_json(ref_img, "detect"), fp, ensure_ascii=False, indent=2)
            self.config["board"] = new_board("TIA", ref_img, json_path, "detect", dict(inset))
            self._save_config()
            log("已保存配准参数 -> %s（隔离带 上%d 下%d 左%d 右%d px）" % (
                json_path, inset["top"], inset["bottom"], inset["left"], inset["right"]))

        def build(log):
            if not self.config.get("board"):
                log("先保存配准参数")
                return
            b = self.config["board"]
            a = self.ds_a.get().strip()
            b_out = self.ds_b.get().strip()
            if not (a and b_out):
                log("请填全：批量配准裁剪、输出文件夹")
                return
            board = Board(b["name"], b["reference_image"], b["reference_json"], b["roi_label"], b["inset"])
            log("板坐标 %dx%d -> 裁剪 %dx%d（隔离带 上%d 下%d 左%d 右%d）" % (
                board.W, board.H, board.crop_w, board.crop_h,
                board.inset["top"], board.inset["bottom"], board.inset["left"], board.inset["right"]))
            build_dataset(a, b_out, board, log=log)
            log("批量配准裁剪完成")

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=4, pady=6)
        ttk.Button(btns, text="保存配准参数", command=lambda: self._run_async(save_board, self._log_writer(self.ds_log))).pack(side="left")
        ttk.Button(btns, text="开始批量配准裁剪", command=lambda: self._run_async(build, self._log_writer(self.ds_log))).pack(side="left", padx=8)
        ttk.Button(btns, text="直接训练", command=self._direct_train).pack(side="left", padx=8)

    def _log(self, msg):
        self._log_writer(self.ds_log)(msg)

    def _set_left_mode(self, mode):
        self.labeler.set_mode(mode)

    def _clear_left(self):
        self.labeler.clear()

    def _reset_insets(self):
        self.inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._inset_measuring = None
        self.labeler_right.clear()
        self._update_inset_disp()

    def _update_inset_disp(self):
        v = self.inset_values
        def f(k):
            x = v.get(k)
            return "-" if x is None else str(x)
        self.inset_disp.configure(text="上%s 下%s 左%s 右%s" % (f("top"), f("bottom"), f("left"), f("right")))

    def _start_inset(self, key):
        self._inset_measuring = key
        self.labeler_right.set_mode("line")
        self._log("在右窗画「%s」边隔离带：左键点第一个点，再点第二个点" % INSET_CN[key])

    def _clear_right(self):
        self._reset_insets()

    def _on_polygon_done(self, pts):
        self._log("工作区已画：%d 个顶点" % len(pts))

    def _do_align(self):
        if not self.labeler.has_image():
            messagebox.showwarning("提示", "先加载参考图")
            return
        if not self.labeler.polygon or len(self.labeler.polygon) < 3:
            messagebox.showwarning("提示", "先在左边画工作区多边形")
            return
        try:
            board_img, quad, W, H = align_preview(self.labeler.get_image(), self.labeler.polygon)
            self.labeler_right.load_image_array(board_img)
            self._reset_insets()
            self._log("配准完成：工作区 %d 点 -> 摆正 %d×%d" % (len(self.labeler.polygon), W, H))
        except Exception as e:
            messagebox.showerror("配准失败", str(e))

    def _load_ref_img(self):
        p = self.ds_ref_img.get().strip()
        if not p:
            messagebox.showwarning("提示", "先选择参考图路径")
            return
        try:
            W, H = self.labeler.load_image(p)
        except Exception as e:
            messagebox.showerror("错误", str(e))
            return
        self._reset_insets()
        json_path = os.path.splitext(p)[0] + ".json"
        if os.path.exists(json_path):
            try:
                d = json.load(open(json_path, encoding="utf-8"))
                for sh in d.get("shapes", []):
                    if sh.get("label") == "detect":
                        self.labeler.load_polygon(sh["points"])
                        break
            except Exception:
                pass
        self._log("已加载参考图 %dx%d" % (W, H))

    def _on_line_measured(self, w):
        key = getattr(self, "_inset_measuring", None)
        if key is None:
            return
        self.inset_values[key] = w
        self._inset_measuring = None
        self.labeler_right.set_mode("none")
        self._update_inset_disp()
        self._log("隔离带「%s」边 = %d px" % (INSET_CN[key], w))

    def _direct_train(self):
        """一键训练：批量配准裁剪 → 跳转「模型训练」→ 用裁剪结果直接训练。
        模型目录默认放裁剪输出同级（xxx_crop → xxx_model），配准参数已随模型打包。"""
        log_writer = self._log_writer(self.tr_log)
        if not self.config.get("board"):
            log_writer("先保存配准参数")
            return
        a = self.ds_a.get().strip()
        b_out = self.ds_b.get().strip()
        if not (a and b_out):
            log_writer("请填全：批量配准裁剪、输出文件夹")
            return
        parent = os.path.dirname(os.path.abspath(b_out))
        base = os.path.basename(os.path.abspath(b_out))
        if base.endswith("_crop"):
            base = base[:-len("_crop")]
        model_dir = os.path.join(parent, base + "_model")
        # 填训练页并切到「模型训练」
        self.tr_b.delete(0, "end"); self.tr_b.insert(0, b_out)
        self.tr_out.delete(0, "end"); self.tr_out.insert(0, model_dir)
        self.tia_nb.select(self.train_tab)
        b = self.config["board"]

        def job(log):
            board = Board(b["name"], b["reference_image"], b["reference_json"], b["roi_label"], b["inset"])
            log("一键训练：板坐标 %dx%d -> 裁剪 %dx%d（隔离带 上%d 下%d 左%d 右%d）" % (
                board.W, board.H, board.crop_w, board.crop_h,
                board.inset["top"], board.inset["bottom"], board.inset["left"], board.inset["right"]))
            log("1/2 批量配准裁剪 %s -> %s" % (a, b_out))
            build_dataset(a, b_out, board, log=log)
            log("2/2 开始训练：数据集=%s 模型目录=%s" % (b_out, model_dir))
            self._tr_progress(True, "训练中…")
            try:
                train_padim(b_out, self.config, model_dir, log=log)
                log("训练完成，模型目录：%s" % model_dir)
                self._tr_progress(False, "完成")
            except Exception:
                self._tr_progress(False, "失败")
                raise

        self._run_async(job, log_writer)

    # ---------- TIA 标签页2：模型训练 ----------
    def _build_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")
        self.train_tab = f

        self.tr_b = _row(f, "数据集文件夹", 0, browse=self._browse_dir)
        self.tr_out = _row(f, "模型目录", 1, browse=self._browse_dir)
        size = self.config["padim"]["target_size"]
        ttk.Label(f, text="输入尺寸", width=16).grid(row=2, column=0, sticky="w", padx=(8, 4), pady=3)
        ttk.Label(f, text="%d × %d（固定高分辨率，一般不改）" % (size[1], size[0])).grid(row=2, column=1, sticky="w", pady=3)

        prog = ttk.Frame(f)
        prog.grid(row=3, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.tr_progress.pack(side="left", fill="x", expand=True)
        self.tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.tr_status.pack(side="left", padx=8)

        self.tr_log = self._make_log_area(f, 4)

        def go(log):
            b = self.tr_b.get().strip()
            out = self.tr_out.get().strip()
            if not (b and out):
                log("请填全：数据集文件夹、模型目录")
                return
            self._tr_progress(True, "训练中…")
            try:
                train_padim(b, self.config, out, log=log)
                log("训练完成，模型目录：%s" % out)
                self._tr_progress(False, "完成")
            except Exception:
                self._tr_progress(False, "失败")
                raise

        ttk.Button(f, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.tr_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    # ---------- TIA 标签页3：检测推理 ----------
    def _build_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.if_paths = []
        self._infer_results = []
        self._infer_skipped = []
        self._single_idx = 0

        self.if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入图片").pack(side="left")
        self.if_add_btn = ttk.Button(row, text="添加图片", command=self._add_images)
        self.if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._clear_images).pack(side="left")
        self.if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.if_mode, value="single",
                        command=self._switch_infer_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.if_mode, value="batch",
                        command=self._switch_infer_view).pack(side="left", padx=4)

        self.if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.if_view = ttk.Frame(f)
        self.if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)
        self._build_single_view()
        self._build_batch_view()
        self._switch_infer_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._do_infer, self._log_writer(self.if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    # ---------- 单张 / 批量视图（TIA 推理） ----------
    def _build_single_view(self):
        self.single_view = ttk.Frame(self.if_view)
        nav = ttk.Frame(self.single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._nav_single(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._nav_single(1)).pack(side="left", padx=4)
        self.single_nav_label = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.single_nav_label.pack(side="left", padx=8)
        ttk.Label(self.single_view, text="原图", anchor="center").grid(row=1, column=0)
        ttk.Label(self.single_view, text="叠加图", anchor="center").grid(row=1, column=1)
        self.single_canvas_left = tk.Canvas(self.single_view, bg="#151515", highlightthickness=0)
        self.single_canvas_right = tk.Canvas(self.single_view, bg="#151515", highlightthickness=0)
        self.single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.single_view.rowconfigure(2, weight=1)
        self.single_view.columnconfigure(0, weight=1)
        self.single_view.columnconfigure(1, weight=1)
        self.single_canvas_left.bind("<Configure>", self._on_single_resize)
        self.single_canvas_right.bind("<Configure>", self._on_single_resize)

    def _build_batch_view(self):
        self.batch_view = ttk.Frame(self.if_view)
        cols = ("idx", "file", "score", "verdict", "err")
        self.batch_tree = ttk.Treeview(self.batch_view, columns=cols, show="headings", selectmode="browse")
        self.batch_tree.heading("idx", text="#")
        self.batch_tree.heading("file", text="文件名")
        self.batch_tree.heading("score", text="异常分数")
        self.batch_tree.heading("verdict", text="判定")
        self.batch_tree.heading("err", text="配准误差")
        self.batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.batch_tree.column("file", width=260, anchor="w")
        self.batch_tree.column("score", width=100, anchor="center")
        self.batch_tree.column("verdict", width=80, anchor="center")
        self.batch_tree.column("err", width=100, anchor="center")
        self.batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.batch_view, orient="vertical", command=self.batch_tree.yview)
        self.batch_tree.configure(yscrollcommand=sb.set)
        self.batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.batch_tree.bind("<Double-1>", self._on_batch_double_click)
        tip = ttk.Label(self.batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888")
        tip.pack(side="bottom", anchor="w", pady=(4, 0))

    def _switch_infer_view(self):
        if self.if_mode.get() == "batch":
            self.single_view.pack_forget()
            self.batch_view.pack(fill="both", expand=True)
            self.if_add_btn.configure(text="选择文件夹", command=self._add_folder)
        else:
            self.batch_view.pack_forget()
            self.single_view.pack(fill="both", expand=True)
            self.if_add_btn.configure(text="添加图片", command=self._add_images)

    def _do_infer(self, log):
        model_dir = self.if_model.get().strip()
        out = self.if_out.get().strip()
        paths = list(self.if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入图片")
            return
        log("加载模型...")
        m = InferenceModel(model_dir, log=log)
        log("配准参数：%s，阈值：%.4f" % (m.board.name, m.threshold))
        results, skipped = infer_images(paths, m, out, log=log)
        def _apply():
            self._infer_results = results
            self._infer_skipped = skipped
            self._single_idx = 0
            self._update_batch_list()
            self._update_single()
        self.root.after(0, _apply)

    def _update_batch_list(self):
        self.batch_tree.delete(*self.batch_tree.get_children())
        for i, r in enumerate(self._infer_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"], "%.2fpx" % r["error_px"]))

    def _update_single(self):
        if not self._infer_results:
            self.single_nav_label.configure(text="无结果")
            self._clear_canvas(self.single_canvas_left)
            self._clear_canvas(self.single_canvas_right)
            return
        self._single_idx = max(0, min(self._single_idx, len(self._infer_results) - 1))
        r = self._infer_results[self._single_idx]
        self.single_nav_label.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._single_idx + 1, len(self._infer_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.single_canvas_left, r["crop_path"])
        self._show_image(self.single_canvas_right, r["overlay"])

    def _nav_single(self, step):
        if not self._infer_results:
            return
        self._single_idx = (self._single_idx + step) % len(self._infer_results)
        self._update_single()

    def _on_single_resize(self, event):
        if self._infer_results and self._single_idx < len(self._infer_results):
            r = self._infer_results[self._single_idx]
            self._show_image(self.single_canvas_left, r["crop_path"])
            self._show_image(self.single_canvas_right, r["overlay"])

    def _on_batch_double_click(self, event):
        item = self.batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._infer_results):
            return
        self.if_mode.set("single")
        self._single_idx = idx
        self._update_single()
        self._switch_infer_view()

    def _clear_canvas(self, canvas):
        canvas.delete("all")

    def _show_image(self, canvas, path):
        canvas.delete("all")
        cw = canvas.winfo_width()
        ch = canvas.winfo_height()
        if cw <= 2 or ch <= 2:
            return
        try:
            img = Image.open(path)
        except Exception:
            return
        img.thumbnail((cw, ch), Image.LANCZOS)
        photo = ImageTk.PhotoImage(img)
        canvas.create_image(cw // 2, ch // 2, image=photo, anchor="center")
        canvas._photo = photo

    # ================================================================
    # 板块 2：GUIGUANG 检测(差分)
    # ================================================================
    def _build_diff_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)

        # --- 标签页1：模板构建 ---
        f1 = ttk.Frame(nb, padding=6)
        nb.add(f1, text="模板构建")

        self.df_ref = _row(f1, "参考原图", 0, browse=self._browse_file)
        ttk.Button(f1, text="加载到画布", command=self._df_load_ref).grid(row=0, column=3, padx=4, pady=3)

        # 左工具条（画检测区 ROI）
        left_tool = ttk.Frame(f1)
        left_tool.grid(row=1, column=0, columnspan=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Button(left_tool, text="画检测区", command=lambda: self._df_set_mode("roi")).pack(side="left")
        ttk.Button(left_tool, text="清除", command=self._df_clear_roi).pack(side="left", padx=4)
        ttk.Label(left_tool, text="左键点顶点闭合 · 右键拖动 · Ctrl+滚轮缩放").pack(side="left", padx=6)

        # 右工具条第一行（画屏蔽区）
        right_tool = ttk.Frame(f1)
        right_tool.grid(row=1, column=2, sticky="w", padx=8, pady=(4, 0))
        ttk.Button(right_tool, text="画屏蔽区", command=lambda: self._df_set_mode("shield")).pack(side="left")
        ttk.Button(right_tool, text="清除屏蔽", command=self._df_clear_shield).pack(side="left", padx=4)

        # 右工具条第二行（量隔离带）
        right_tool2 = ttk.Frame(f1)
        right_tool2.grid(row=2, column=2, sticky="w", padx=8, pady=(2, 2))
        ttk.Label(right_tool2, text="量隔离带：").pack(side="left")
        self.df_inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._df_inset_measuring = None
        for key, txt in (("top", "上"), ("bottom", "下"), ("right", "右")):
            ttk.Button(right_tool2, text=txt, width=3,
                       command=lambda k=key: self._df_start_inset(k)).pack(side="left", padx=2)
        ttk.Button(right_tool2, text="清除", command=self._df_clear_inset).pack(side="left", padx=4)
        self.df_inset_disp = ttk.Label(right_tool2, text="上- 下- 右-", foreground="#4dd7ff")
        self.df_inset_disp.pack(side="left", padx=6)

        # 双画布 + 中间配准箭头（左：原图/画ROI，右：摆正图/画屏蔽+量隔离带）
        self.df_labeler = Labeler(f1, width=680, height=480)
        self.df_labeler.grid(row=3, column=0, sticky="nsew", padx=(8, 2), pady=4)
        self.df_labeler.on_polygon_done = self._df_on_polygon

        mid = ttk.Frame(f1)
        mid.grid(row=3, column=1, padx=2)
        ttk.Button(mid, text="→", width=4, command=self._df_do_align).pack(pady=4)
        ttk.Label(mid, text="配准摆正").pack()

        self.df_labeler_right = Labeler(f1, width=680, height=480)
        self.df_labeler_right.grid(row=3, column=2, sticky="nsew", padx=(2, 8), pady=4)
        self.df_labeler_right.on_polygon_done = self._df_on_shield
        self.df_labeler_right.on_line_done = self._df_on_inset

        f1.rowconfigure(3, weight=1)
        f1.columnconfigure(0, weight=1)
        f1.columnconfigure(2, weight=1)

        # ROI 多边形（原图坐标，左窗标），shield 多边形（板坐标，右窗标）
        self.df_roi_poly = None
        self.df_shield_polys = []
        self._df_cur_mode = None

        # OK 图列表
        self.df_ok_list = []
        ok_row = ttk.Frame(f1)
        ok_row.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Button(ok_row, text="添加OK图", command=self._df_add_ok).pack(side="left")
        ttk.Button(ok_row, text="清空", command=self._df_clear_ok).pack(side="left", padx=4)
        self.df_ok_count = ttk.Label(ok_row, text="(0 张 OK，多张取中位数)", foreground="#4dd7ff")
        self.df_ok_count.pack(side="left", padx=8)

        self.df_out = _row(f1, "模板包目录", 5, browse=self._browse_dir)

        # 阈值参数行（中文标签，底层 params.json 仍用英文 key）
        prm = ttk.Frame(f1)
        prm.grid(row=6, column=0, columnspan=3, sticky="w", padx=8, pady=3)
        ttk.Label(prm, text="阈值参数：").pack(side="left")
        ttk.Label(prm, text="差分阈值百分位").pack(side="left")
        self.df_pct = ttk.Entry(prm, width=6)
        self.df_pct.insert(0, str(self.config["diff"]["pct"]))
        self.df_pct.pack(side="left", padx=2)
        ttk.Label(prm, text="最小缺陷面积").pack(side="left", padx=(8, 0))
        self.df_min_area = ttk.Entry(prm, width=6)
        self.df_min_area.insert(0, str(self.config["diff"]["min_area"]))
        self.df_min_area.pack(side="left", padx=2)
        ttk.Label(prm, text="开运算核").pack(side="left", padx=(8, 0))
        self.df_open_k = ttk.Entry(prm, width=6)
        self.df_open_k.insert(0, str(self.config["diff"]["open_k"]))
        self.df_open_k.pack(side="left", padx=2)
        ttk.Label(prm, text="最大长宽比").pack(side="left", padx=(8, 0))
        self.df_max_aspect = ttk.Entry(prm, width=6)
        self.df_max_aspect.insert(0, str(self.config["diff"]["max_aspect"]))
        self.df_max_aspect.pack(side="left", padx=2)
        ttk.Label(prm, text="（0=不限制）", foreground="#888").pack(side="left", padx=4)

        self.df_log = self._make_log_area(f1, 7, expand=False, height=7)

        def build_tmpl(log):
            ref = self.df_ref.get().strip()
            ok_imgs = list(self.df_ok_list)
            out = self.df_out.get().strip()
            if not ref:
                log("先加载参考原图")
                return
            if self.df_roi_poly is None:
                log("先在左边画检测区")
                return
            if not ok_imgs:
                log("至少添加 1 张 OK 图")
                return
            if not out:
                log("请填模板包目录")
                return
            inset = self.df_inset_values
            # 隔离带可选（不量则全 0，即不裁剪）
            inset_final = {k: (v if v is not None else 0) for k, v in inset.items()}
            # 参考图标注 json（ROI 多边形，原图坐标）
            ref_json = os.path.splitext(ref)[0] + ".json"
            shapes = [{"label": "detect", "points": [[float(x), float(y)] for x, y in self.df_roi_poly],
                       "shape_type": "polygon", "flags": {}, "group_id": None}]
            H, W = self.df_labeler.get_image().shape[:2]
            jd = {"version": "3.2.6", "flags": {}, "shapes": shapes, "imagePath": os.path.basename(ref),
                  "imageData": None, "imageHeight": H, "imageWidth": W}
            with open(ref_json, "w", encoding="utf-8") as fp:
                json.dump(jd, fp, ensure_ascii=False, indent=2)

            params = {
                "pct": float(self.df_pct.get().strip() or 99.7),
                "min_area": float(self.df_min_area.get().strip() or 60),
                "open_k": int(self.df_open_k.get().strip() or 3),
                "max_aspect": float(self.df_max_aspect.get().strip() or 0),
            }
            self.config["diff"].update({
                "pct": params["pct"], "min_area": params["min_area"],
                "open_k": params["open_k"], "max_aspect": params["max_aspect"],
                "template_dir": out,
            })
            self._save_config()
            build_template(ok_imgs, ref, ref_json, "detect", self.df_shield_polys,
                           out, params=params, inset=inset_final, log=log)
            log("模板构建完成")

        ttk.Button(f1, text="构建模板包", command=lambda: self._run_async(build_tmpl, self._log_writer(self.df_log))).grid(
            row=8, column=0, columnspan=3, pady=6)

        # --- 标签页2：检测推理 ---
        f2 = ttk.Frame(nb, padding=6)
        nb.add(f2, text="检测推理")

        self.df_if_tmpl = _row(f2, "模板包目录", 0, browse=self._browse_dir, value_var=self.config["diff"].get("template_dir", ""))
        self.df_if_out = _row(f2, "输出目录", 1, browse=self._browse_dir)

        row2 = ttk.Frame(f2)
        row2.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row2, text="输入图片").pack(side="left")
        self.df_if_add_btn = ttk.Button(row2, text="添加图片", command=self._df_add_images)
        self.df_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row2, text="清空", command=self._df_clear_images).pack(side="left")
        self.df_if_count = ttk.Label(row2, text="(0 张)", foreground="#4dd7ff")
        self.df_if_count.pack(side="left", padx=8)
        ttk.Separator(row2, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row2, text="模式").pack(side="left", padx=(0, 4))
        self.df_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row2, text="单张推理", variable=self.df_if_mode, value="single",
                        command=self._df_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row2, text="批量推理", variable=self.df_if_mode, value="batch",
                        command=self._df_switch_view).pack(side="left", padx=4)

        self.df_if_log = self._make_log_area(f2, 3, expand=False, height=6)

        self.df_if_view = ttk.Frame(f2)
        self.df_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f2.rowconfigure(4, weight=1)
        f2.columnconfigure(0, weight=1)
        f2.columnconfigure(2, weight=1)

        self.df_if_paths = []
        self._df_results = []
        self._df_single_idx = 0
        self._df_build_diff_views()
        self._df_switch_view()

        ttk.Button(f2, text="开始推理", command=lambda: self._run_async(self._df_do_infer, self._log_writer(self.df_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

        return panel

    # ---------- 差分：模板构建交互 ----------
    def _df_load_ref(self):
        p = self.df_ref.get().strip()
        if not p:
            messagebox.showwarning("提示", "先选择参考原图路径")
            return
        try:
            W, H = self.df_labeler.load_image(p)
        except Exception as e:
            messagebox.showerror("错误", str(e))
            return
        self._df_reset_insets()
        self.df_roi_poly = None
        self.df_shield_polys = []
        # 尝试加载同名 json 里已有的 ROI 多边形
        json_path = os.path.splitext(p)[0] + ".json"
        if os.path.exists(json_path):
            try:
                d = json.load(open(json_path, encoding="utf-8"))
                for sh in d.get("shapes", []):
                    if sh.get("label") == "detect":
                        self.df_roi_poly = [list(map(float, pt)) for pt in sh["points"]]
                        self.df_labeler.load_polygon(self.df_roi_poly)
                        break
            except Exception:
                pass
        self._df_log("已加载参考图 %dx%d" % (W, H))

    def _df_log(self, msg):
        self._log_writer(self.df_log)(msg)

    def _df_set_mode(self, mode):
        """mode: 'roi'(左窗画检测区) / 'shield'(右窗画屏蔽区)"""
        self._df_cur_mode = mode
        if mode == "roi":
            self.df_labeler.set_mode("polygon")
            self._df_log("在左窗画检测区：左键点顶点，回到起点闭合")
        else:
            self.df_labeler_right.set_mode("polygon")
            self._df_log("在右窗画屏蔽区：左键点顶点，回到起点闭合")

    def _df_on_polygon(self, pts):
        """左窗回调：检测区 ROI 完成"""
        self.df_roi_poly = [list(p) for p in pts]
        self._df_log("检测区已标：%d 个顶点" % len(pts))

    def _df_on_shield(self, pts):
        """右窗回调：屏蔽区多边形完成（板坐标）"""
        self.df_shield_polys.append([list(p) for p in pts])
        self._df_log("屏蔽区已标：共 %d 个" % len(self.df_shield_polys))

    def _df_do_align(self):
        """点「→」：用左窗检测区多边形把参考原图摆正，显示到右窗"""
        if not self.df_labeler.has_image():
            messagebox.showwarning("提示", "先加载参考原图")
            return
        if self.df_roi_poly is None or len(self.df_roi_poly) < 3:
            messagebox.showwarning("提示", "先在左窗画检测区")
            return
        try:
            board_img, quad, W, H = align_preview(self.df_labeler.get_image(), self.df_roi_poly)
            self.df_labeler_right.load_image_array(board_img)
            self._df_reset_insets()
            self._df_log("配准摆正完成：检测区 %d 点 -> 摆正 %d×%d（右窗可画屏蔽区/量隔离带）" % (
                len(self.df_roi_poly), W, H))
        except Exception as e:
            messagebox.showerror("配准失败", str(e))

    def _df_clear_roi(self):
        self.df_roi_poly = None
        self.df_labeler.clear()
        self._df_log("已清除检测区")

    def _df_clear_shield(self):
        self.df_shield_polys = []
        self._df_log("已清除屏蔽区")

    # ---- 差分：隔离带（右窗量四边，同 TIA）----
    def _df_reset_insets(self):
        self.df_inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._df_inset_measuring = None
        if hasattr(self, "df_labeler_right"):
            self.df_labeler_right.clear()
        self._df_update_inset()

    def _df_update_inset(self):
        v = self.df_inset_values
        def f(k):
            x = v.get(k)
            return "-" if x is None else str(x)
        self.df_inset_disp.configure(text="上%s 下%s 右%s" % (f("top"), f("bottom"), f("right")))

    def _df_start_inset(self, key):
        self._df_inset_measuring = key
        self.df_labeler_right.set_mode("line")
        self._df_log("在右窗画「%s」边隔离带：左键点第一个点，再点第二个点" % INSET_CN[key])

    def _df_clear_inset(self):
        self._df_reset_insets()

    def _df_on_inset(self, w):
        key = getattr(self, "_df_inset_measuring", None)
        if key is None:
            return
        self.df_inset_values[key] = w
        self._df_inset_measuring = None
        self.df_labeler_right.set_mode("none")
        self._df_update_inset()
        self._df_log("隔离带「%s」边 = %d px" % (INSET_CN[key], w))

    def _df_add_ok(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.df_ok_list:
                self.df_ok_list.append(p)
        self.df_ok_count.configure(text="(%d 张 OK，多张取中位数)" % len(self.df_ok_list))

    def _df_clear_ok(self):
        self.df_ok_list.clear()
        self.df_ok_count.configure(text="(0 张 OK，多张取中位数)")

    # ---------- 差分：检测推理 ----------
    def _df_build_diff_views(self):
        # 单张视图（差分法：只显示一张带红框的检测图，无叠加图）
        self.df_single_view = ttk.Frame(self.df_if_view)
        nav = ttk.Frame(self.df_single_view)
        nav.grid(row=0, column=0, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._df_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._df_nav(1)).pack(side="left", padx=4)
        self.df_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.df_single_nav.pack(side="left", padx=8)
        ttk.Label(nav, text="滚轮缩放 · 左键拖动平移", foreground="#888").pack(side="right", padx=8)

        self.df_single_canvas = tk.Canvas(self.df_single_view, bg="#151515", highlightthickness=0)
        self.df_single_canvas.grid(row=1, column=0, sticky="nsew", pady=(4, 0))
        self.df_single_view.rowconfigure(1, weight=1)
        self.df_single_view.columnconfigure(0, weight=1)
        self.df_single_canvas.bind("<Configure>", self._df_on_resize)
        # 缩放/平移
        self.df_single_canvas.bind("<MouseWheel>", self._df_on_wheel)
        self.df_single_canvas.bind("<ButtonPress-1>", self._df_on_pan_start)
        self.df_single_canvas.bind("<B1-Motion>", self._df_on_pan_move)
        # 视图状态（缩放/平移）
        self._df_view_zoom = 1.0
        self._df_view_ox = 0.0
        self._df_view_oy = 0.0
        self._df_view_img = None  # PIL 原图（未缩放的 overlay 图）

        # 批量视图
        self.df_batch_view = ttk.Frame(self.df_if_view)
        cols = ("idx", "file", "defects", "verdict", "err")
        self.df_batch_tree = ttk.Treeview(self.df_batch_view, columns=cols, show="headings", selectmode="browse")
        self.df_batch_tree.heading("idx", text="#")
        self.df_batch_tree.heading("file", text="文件名")
        self.df_batch_tree.heading("defects", text="缺陷数")
        self.df_batch_tree.heading("verdict", text="判定")
        self.df_batch_tree.heading("err", text="配准误差")
        self.df_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.df_batch_tree.column("file", width=260, anchor="w")
        self.df_batch_tree.column("defects", width=80, anchor="center")
        self.df_batch_tree.column("verdict", width=80, anchor="center")
        self.df_batch_tree.column("err", width=100, anchor="center")
        self.df_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.df_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.df_batch_view, orient="vertical", command=self.df_batch_tree.yview)
        self.df_batch_tree.configure(yscrollcommand=sb.set)
        self.df_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.df_batch_tree.bind("<Double-1>", self._df_on_batch_double)
        ttk.Label(self.df_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _df_switch_view(self):
        if self.df_if_mode.get() == "batch":
            self.df_single_view.pack_forget()
            self.df_batch_view.pack(fill="both", expand=True)
            self.df_if_add_btn.configure(text="选择文件夹", command=self._df_add_folder)
        else:
            self.df_batch_view.pack_forget()
            self.df_single_view.pack(fill="both", expand=True)
            self.df_if_add_btn.configure(text="添加图片", command=self._df_add_images)

    def _df_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.df_if_paths:
                self.df_if_paths.append(p)
        self.df_if_count.configure(text="(%d 张)" % len(self.df_if_paths))

    def _df_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的图片文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.df_if_paths:
                    self.df_if_paths.append(p)
                    added += 1
        self.df_if_count.configure(text="(%d 张)" % len(self.df_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _df_clear_images(self):
        self.df_if_paths.clear()
        self.df_if_count.configure(text="(0 张)")
        self._df_results = []
        self._df_single_idx = 0
        self._df_update_batch()
        self._df_update_single()

    def _df_do_infer(self, log):
        tmpl_dir = self.df_if_tmpl.get().strip()
        out = self.df_if_out.get().strip()
        paths = list(self.df_if_paths)
        if not (tmpl_dir and out and paths):
            log("请填全：模板包目录、输出目录、输入图片")
            return
        self.config["diff"]["template_dir"] = tmpl_dir
        self._save_config()
        results, skipped = infer_diff(tmpl_dir, paths, out, log=log)
        def _apply():
            self._df_results = results
            self._df_single_idx = 0
            self._df_update_batch()
            self._df_update_single()
        self.root.after(0, _apply)

    def _df_update_batch(self):
        self.df_batch_tree.delete(*self.df_batch_tree.get_children())
        for i, r in enumerate(self._df_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.df_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], r["n_defects"], r["verdict"], "%.2fpx" % r["error_px"]))

    def _df_update_single(self):
        if not self._df_results:
            self.df_single_nav.configure(text="无结果")
            self._df_view_img = None
            self._clear_canvas(self.df_single_canvas)
            return
        self._df_single_idx = max(0, min(self._df_single_idx, len(self._df_results) - 1))
        r = self._df_results[self._df_single_idx]
        self.df_single_nav.configure(text="%d/%d  %s  缺陷%d  %s" % (
            self._df_single_idx + 1, len(self._df_results), r["file"], r["n_defects"], r["verdict"]))
        # 复位视图，显示 overlay（带红框的检测图）
        self._df_view_zoom = 1.0
        self._df_view_ox = 0.0
        self._df_view_oy = 0.0
        self._df_load_overlay(r["overlay"])

    def _df_nav(self, step):
        if not self._df_results:
            return
        self._df_single_idx = (self._df_single_idx + step) % len(self._df_results)
        self._df_update_single()

    def _df_load_overlay(self, path):
        """加载 overlay 图到单画布（带缩放/平移渲染）"""
        try:
            self._df_view_img = Image.open(path)
        except Exception:
            self._df_view_img = None
            self._clear_canvas(self.df_single_canvas)
            return
        self._df_render_single()

    def _df_render_single(self):
        """按当前 zoom/offset 渲染单画布 overlay 图"""
        canvas = self.df_single_canvas
        canvas.delete("all")
        if self._df_view_img is None:
            return
        cw = canvas.winfo_width()
        ch = canvas.winfo_height()
        if cw <= 2 or ch <= 2:
            return
        img = self._df_view_img
        # 首次加载时按画布适配计算初始 zoom
        if self._df_view_zoom == 1.0 and self._df_view_ox == 0.0 and self._df_view_oy == 0.0:
            iw, ih = img.size
            fit = min(cw / iw, ch / ih)
            self._df_view_zoom = fit
        zw = max(1, int(img.size[0] * self._df_view_zoom))
        zh = max(1, int(img.size[1] * self._df_view_zoom))
        resized = img.resize((zw, zh), Image.LANCZOS)
        photo = ImageTk.PhotoImage(resized)
        x = cw / 2 + self._df_view_ox
        y = ch / 2 + self._df_view_oy
        canvas.create_image(x, y, image=photo, anchor="center")
        canvas._photo = photo

    def _df_on_wheel(self, event):
        if self._df_view_img is None:
            return
        factor = 1.15 if event.delta > 0 else 1 / 1.15
        self._df_view_zoom = min(max(self._df_view_zoom * factor, 0.1), 20.0)
        self._df_render_single()

    def _df_on_pan_start(self, event):
        if self._df_view_img is None:
            return
        self._df_pan_lx = event.x
        self._df_pan_ly = event.y

    def _df_on_pan_move(self, event):
        if self._df_view_img is None:
            return
        dx = event.x - self._df_pan_lx
        dy = event.y - self._df_pan_ly
        self._df_pan_lx = event.x
        self._df_pan_ly = event.y
        self._df_view_ox += dx
        self._df_view_oy += dy
        self._df_render_single()

    def _df_on_resize(self, event):
        if self._df_view_img is not None:
            self._df_render_single()

    def _df_on_batch_double(self, event):
        item = self.df_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._df_results):
            return
        self.df_if_mode.set("single")
        self._df_single_idx = idx
        self._df_update_single()
        self._df_switch_view()

    # ================================================================
    # 板块 3：GUIGUANG 检测(PaDiM)
    # ================================================================
    def _build_padim_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self.padim_nb = nb
        self._build_padim_tab_board(nb)
        self._build_padim_tab_train(nb)
        self._build_padim_tab_infer(nb)
        return panel

    def _padim_cfg(self):
        """返回 GUIGUANG PaDiM 板块独立的 config 分片（缺省补全）"""
        return self.config["guiguang_padim"]

    def _build_padim_tab_board(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="配准参数")

        self.pd_ref_img = _row(f, "参考图", 0, browse=self._browse_file)
        ttk.Button(f, text="加载到画布", command=self._pd_load_ref).grid(row=0, column=3, padx=4, pady=3)

        left_tool = ttk.Frame(f)
        left_tool.grid(row=1, column=0, columnspan=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Button(left_tool, text="画工作区", command=lambda: self._pd_set_mode("polygon")).pack(side="left")
        ttk.Button(left_tool, text="清除", command=self._pd_clear_left).pack(side="left", padx=4)
        ttk.Label(left_tool, text="左键点顶点，回到起点吸附闭合 · 右键拖动平移 · Ctrl+滚轮缩放").pack(side="left", padx=6)

        right_tool = ttk.Frame(f)
        right_tool.grid(row=1, column=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Label(right_tool, text="量隔离带：").pack(side="left")
        self.pd_inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._pd_inset_measuring = None
        for key, txt in (("top", "上"), ("bottom", "下"), ("right", "右")):
            ttk.Button(right_tool, text=txt, width=3,
                       command=lambda k=key: self._pd_start_inset(k)).pack(side="left", padx=2)
        ttk.Button(right_tool, text="清除", command=self._pd_clear_right).pack(side="left", padx=4)
        self.pd_inset_disp = ttk.Label(right_tool, text="上- 下- 右-", foreground="#4dd7ff")
        self.pd_inset_disp.pack(side="left", padx=6)

        self.pd_labeler = Labeler(f, width=500, height=480)
        self.pd_labeler.grid(row=2, column=0, sticky="nsew", padx=(8, 2), pady=4)
        self.pd_labeler.on_polygon_done = self._pd_on_polygon

        mid = ttk.Frame(f)
        mid.grid(row=2, column=1, padx=2)
        ttk.Button(mid, text="→", width=4, command=self._pd_do_align).pack(pady=4)
        ttk.Label(mid, text="配准").pack()

        self.pd_labeler_right = Labeler(f, width=500, height=480)
        self.pd_labeler_right.grid(row=2, column=2, sticky="nsew", padx=(2, 8), pady=4)
        self.pd_labeler_right.on_line_done = self._pd_on_line

        f.rowconfigure(2, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)

        self.pd_a = _row(f, "批量配准裁剪", 3, browse=self._browse_dir)
        self.pd_b = _row(f, "输出文件夹", 4, browse=self._browse_dir)
        self.pd_log = self._make_log_area(f, 5)

        def save_board(log):
            ref_img = self.pd_ref_img.get().strip()
            if not ref_img:
                log("先加载参考图")
                return
            if not self.pd_labeler.polygon or len(self.pd_labeler.polygon) < 3:
                log("先在左边画工作区多边形")
                return
            inset = self.pd_inset_values
            # 上/下/右 三边要量完；左边固定为 0（GUIGUANG 左边是检测区，不隔离）
            if inset["top"] is None or inset["bottom"] is None or inset["right"] is None:
                log("上/下/右 三边隔离带都要量完")
                return
            inset_final = {"top": inset["top"], "bottom": inset["bottom"],
                           "left": 0, "right": inset["right"]}
            json_path = os.path.splitext(ref_img)[0] + ".json"
            with open(json_path, "w", encoding="utf-8") as fp:
                json.dump(self.pd_labeler.get_json(ref_img, "detect"), fp, ensure_ascii=False, indent=2)
            self._padim_cfg()["board"] = new_board("GUIGUANG_PaDiM", ref_img, json_path, "detect", inset_final)
            self._save_config()
            log("已保存配准参数 -> %s（隔离带 上%d 下%d 右%d px，左边固定 0）" % (
                json_path, inset_final["top"], inset_final["bottom"], inset_final["right"]))

        def build(log):
            b = self._padim_cfg().get("board")
            if not b:
                log("先保存配准参数")
                return
            a = self.pd_a.get().strip()
            b_out = self.pd_b.get().strip()
            if not (a and b_out):
                log("请填全：批量配准裁剪、输出文件夹")
                return
            board = Board(b["name"], b["reference_image"], b["reference_json"], b["roi_label"], b["inset"])
            log("板坐标 %dx%d -> 裁剪 %dx%d（隔离带 上%d 下%d 左%d 右%d）" % (
                board.W, board.H, board.crop_w, board.crop_h,
                board.inset["top"], board.inset["bottom"], board.inset["left"], board.inset["right"]))
            build_dataset(a, b_out, board, log=log)
            log("批量配准裁剪完成")

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=4, pady=6)
        ttk.Button(btns, text="保存配准参数", command=lambda: self._run_async(save_board, self._log_writer(self.pd_log))).pack(side="left")
        ttk.Button(btns, text="开始批量配准裁剪", command=lambda: self._run_async(build, self._log_writer(self.pd_log))).pack(side="left", padx=8)
        ttk.Button(btns, text="直接训练", command=self._pd_direct_train).pack(side="left", padx=8)

    def _pd_log(self, msg):
        self._log_writer(self.pd_log)(msg)

    def _pd_direct_train(self):
        """一键训练：批量配准裁剪 → 跳转「模型训练」→ 用裁剪结果直接训练。
        模型目录默认放裁剪输出同级（xxx_crop → xxx_model），配准参数已随模型打包。"""
        log_writer = self._log_writer(self.pd_tr_log)
        b = self._padim_cfg().get("board")
        if not b:
            log_writer("先保存配准参数")
            return
        a = self.pd_a.get().strip()
        b_out = self.pd_b.get().strip()
        if not (a and b_out):
            log_writer("请填全：批量配准裁剪、输出文件夹")
            return
        parent = os.path.dirname(os.path.abspath(b_out))
        base = os.path.basename(os.path.abspath(b_out))
        if base.endswith("_crop"):
            base = base[:-len("_crop")]
        model_dir = os.path.join(parent, base + "_model")
        # 填训练页并切到「模型训练」
        self.pd_tr_b.delete(0, "end"); self.pd_tr_b.insert(0, b_out)
        self.pd_tr_out.delete(0, "end"); self.pd_tr_out.insert(0, model_dir)
        self.padim_nb.select(self.pd_train_tab)

        def job(log):
            board = Board(b["name"], b["reference_image"], b["reference_json"], b["roi_label"], b["inset"])
            log("一键训练：板坐标 %dx%d -> 裁剪 %dx%d（隔离带 上%d 下%d 左%d 右%d）" % (
                board.W, board.H, board.crop_w, board.crop_h,
                board.inset["top"], board.inset["bottom"], board.inset["left"], board.inset["right"]))
            log("1/2 批量配准裁剪 %s -> %s" % (a, b_out))
            build_dataset(a, b_out, board, log=log)
            log("2/2 开始训练：数据集=%s 模型目录=%s" % (b_out, model_dir))
            def _apply_start():
                self.pd_tr_progress.start(12)
                self.pd_tr_status.configure(text="训练中…")
            self.root.after(0, _apply_start)
            try:
                # 用本板块独立 config 训练（board 也要覆盖，否则会串到 TIA 的配准）
                cfg = copy.deepcopy(self.config)
                cfg["padim"] = self._padim_cfg()["padim"]
                cfg["detect"] = self._padim_cfg()["detect"]
                cfg["board"] = self._padim_cfg()["board"]
                train_padim(b_out, cfg, model_dir, log=log)
                log("训练完成，模型目录：%s" % model_dir)
                def _apply_done():
                    self.pd_tr_progress.stop()
                    self.pd_tr_status.configure(text="完成")
                self.root.after(0, _apply_done)
            except Exception:
                def _apply_fail():
                    self.pd_tr_progress.stop()
                    self.pd_tr_status.configure(text="失败")
                self.root.after(0, _apply_fail)
                raise

        self._run_async(job, log_writer)

    def _pd_set_mode(self, mode):
        self.pd_labeler.set_mode(mode)

    def _pd_clear_left(self):
        self.pd_labeler.clear()

    def _pd_reset_insets(self):
        self.pd_inset_values = {"top": None, "bottom": None, "left": None, "right": None}
        self._pd_inset_measuring = None
        self.pd_labeler_right.clear()
        self._pd_update_inset()

    def _pd_update_inset(self):
        v = self.pd_inset_values
        def f(k):
            x = v.get(k)
            return "-" if x is None else str(x)
        self.pd_inset_disp.configure(text="上%s 下%s 右%s" % (f("top"), f("bottom"), f("right")))

    def _pd_start_inset(self, key):
        self._pd_inset_measuring = key
        self.pd_labeler_right.set_mode("line")
        self._pd_log("在右窗画「%s」边隔离带：左键点第一个点，再点第二个点" % INSET_CN[key])

    def _pd_clear_right(self):
        self._pd_reset_insets()

    def _pd_on_polygon(self, pts):
        self._pd_log("工作区已画：%d 个顶点" % len(pts))

    def _pd_do_align(self):
        if not self.pd_labeler.has_image():
            messagebox.showwarning("提示", "先加载参考图")
            return
        if not self.pd_labeler.polygon or len(self.pd_labeler.polygon) < 3:
            messagebox.showwarning("提示", "先在左边画工作区多边形")
            return
        try:
            board_img, quad, W, H = align_preview(self.pd_labeler.get_image(), self.pd_labeler.polygon)
            self.pd_labeler_right.load_image_array(board_img)
            self._pd_reset_insets()
            self._pd_log("配准完成：工作区 %d 点 -> 摆正 %d×%d" % (len(self.pd_labeler.polygon), W, H))
        except Exception as e:
            messagebox.showerror("配准失败", str(e))

    def _pd_load_ref(self):
        p = self.pd_ref_img.get().strip()
        if not p:
            messagebox.showwarning("提示", "先选择参考图路径")
            return
        try:
            W, H = self.pd_labeler.load_image(p)
        except Exception as e:
            messagebox.showerror("错误", str(e))
            return
        self._pd_reset_insets()
        json_path = os.path.splitext(p)[0] + ".json"
        if os.path.exists(json_path):
            try:
                d = json.load(open(json_path, encoding="utf-8"))
                for sh in d.get("shapes", []):
                    if sh.get("label") == "detect":
                        self.pd_labeler.load_polygon(sh["points"])
                        break
            except Exception:
                pass
        self._pd_log("已加载参考图 %dx%d" % (W, H))

    def _pd_on_line(self, w):
        key = getattr(self, "_pd_inset_measuring", None)
        if key is None:
            return
        self.pd_inset_values[key] = w
        self._pd_inset_measuring = None
        self.pd_labeler_right.set_mode("none")
        self._pd_update_inset()
        self._pd_log("隔离带「%s」边 = %d px" % (INSET_CN[key], w))

    def _build_padim_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")
        self.pd_train_tab = f

        self.pd_tr_b = _row(f, "数据集文件夹", 0, browse=self._browse_dir)
        self.pd_tr_out = _row(f, "模型目录", 1, browse=self._browse_dir)
        size = self._padim_cfg()["padim"]["target_size"]
        ttk.Label(f, text="输入尺寸", width=16).grid(row=2, column=0, sticky="w", padx=(8, 4), pady=3)
        ttk.Label(f, text="%d × %d（固定高分辨率，一般不改）" % (size[1], size[0])).grid(row=2, column=1, sticky="w", pady=3)

        prog = ttk.Frame(f)
        prog.grid(row=3, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.pd_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.pd_tr_progress.pack(side="left", fill="x", expand=True)
        self.pd_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.pd_tr_status.pack(side="left", padx=8)

        self.pd_tr_log = self._make_log_area(f, 4)

        def go(log):
            b = self.pd_tr_b.get().strip()
            out = self.pd_tr_out.get().strip()
            if not (b and out):
                log("请填全：数据集文件夹、模型目录")
                return
            def _apply_start():
                self.pd_tr_progress.start(12)
                self.pd_tr_status.configure(text="训练中…")
            self.root.after(0, _apply_start)
            try:
                # 用本板块独立 config 训练（board 也要覆盖，否则会串到 TIA 的配准）
                cfg = copy.deepcopy(self.config)
                cfg["padim"] = self._padim_cfg()["padim"]
                cfg["detect"] = self._padim_cfg()["detect"]
                cfg["board"] = self._padim_cfg()["board"]
                train_padim(b, cfg, out, log=log)
                log("训练完成，模型目录：%s" % out)
                def _apply_done():
                    self.pd_tr_progress.stop()
                    self.pd_tr_status.configure(text="完成")
                self.root.after(0, _apply_done)
            except Exception:
                def _apply_fail():
                    self.pd_tr_progress.stop()
                    self.pd_tr_status.configure(text="失败")
                self.root.after(0, _apply_fail)
                raise

        ttk.Button(f, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.pd_tr_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _build_padim_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.pd_if_paths = []
        self._pd_results = []
        self._pd_single_idx = 0

        self.pd_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.pd_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入图片").pack(side="left")
        self.pd_if_add_btn = ttk.Button(row, text="添加图片", command=self._pd_add_images)
        self.pd_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._pd_clear_images).pack(side="left")
        self.pd_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.pd_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.pd_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.pd_if_mode, value="single",
                        command=self._pd_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.pd_if_mode, value="batch",
                        command=self._pd_switch_view).pack(side="left", padx=4)

        self.pd_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.pd_if_view = ttk.Frame(f)
        self.pd_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)
        self._pd_build_views()
        self._pd_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._pd_do_infer, self._log_writer(self.pd_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _pd_build_views(self):
        self.pd_single_view = ttk.Frame(self.pd_if_view)
        nav = ttk.Frame(self.pd_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._pd_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._pd_nav(1)).pack(side="left", padx=4)
        self.pd_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.pd_single_nav.pack(side="left", padx=8)
        ttk.Label(self.pd_single_view, text="原图", anchor="center").grid(row=1, column=0)
        ttk.Label(self.pd_single_view, text="叠加图", anchor="center").grid(row=1, column=1)
        self.pd_single_canvas_left = tk.Canvas(self.pd_single_view, bg="#151515", highlightthickness=0)
        self.pd_single_canvas_right = tk.Canvas(self.pd_single_view, bg="#151515", highlightthickness=0)
        self.pd_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.pd_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.pd_single_view.rowconfigure(2, weight=1)
        self.pd_single_view.columnconfigure(0, weight=1)
        self.pd_single_view.columnconfigure(1, weight=1)
        self.pd_single_canvas_left.bind("<Configure>", self._pd_on_resize)
        self.pd_single_canvas_right.bind("<Configure>", self._pd_on_resize)

        self.pd_batch_view = ttk.Frame(self.pd_if_view)
        cols = ("idx", "file", "score", "verdict", "err")
        self.pd_batch_tree = ttk.Treeview(self.pd_batch_view, columns=cols, show="headings", selectmode="browse")
        self.pd_batch_tree.heading("idx", text="#")
        self.pd_batch_tree.heading("file", text="文件名")
        self.pd_batch_tree.heading("score", text="异常分数")
        self.pd_batch_tree.heading("verdict", text="判定")
        self.pd_batch_tree.heading("err", text="配准误差")
        self.pd_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.pd_batch_tree.column("file", width=260, anchor="w")
        self.pd_batch_tree.column("score", width=100, anchor="center")
        self.pd_batch_tree.column("verdict", width=80, anchor="center")
        self.pd_batch_tree.column("err", width=100, anchor="center")
        self.pd_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.pd_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.pd_batch_view, orient="vertical", command=self.pd_batch_tree.yview)
        self.pd_batch_tree.configure(yscrollcommand=sb.set)
        self.pd_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.pd_batch_tree.bind("<Double-1>", self._pd_on_batch_double)
        ttk.Label(self.pd_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _pd_switch_view(self):
        if self.pd_if_mode.get() == "batch":
            self.pd_single_view.pack_forget()
            self.pd_batch_view.pack(fill="both", expand=True)
            self.pd_if_add_btn.configure(text="选择文件夹", command=self._pd_add_folder)
        else:
            self.pd_batch_view.pack_forget()
            self.pd_single_view.pack(fill="both", expand=True)
            self.pd_if_add_btn.configure(text="添加图片", command=self._pd_add_images)

    def _pd_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.pd_if_paths:
                self.pd_if_paths.append(p)
        self.pd_if_count.configure(text="(%d 张)" % len(self.pd_if_paths))

    def _pd_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的图片文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.pd_if_paths:
                    self.pd_if_paths.append(p)
                    added += 1
        self.pd_if_count.configure(text="(%d 张)" % len(self.pd_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _pd_clear_images(self):
        self.pd_if_paths.clear()
        self.pd_if_count.configure(text="(0 张)")
        self._pd_results = []
        self._pd_single_idx = 0
        self._pd_update_batch()
        self._pd_update_single()

    def _pd_do_infer(self, log):
        model_dir = self.pd_if_model.get().strip()
        out = self.pd_if_out.get().strip()
        paths = list(self.pd_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入图片")
            return
        log("加载模型...")
        m = InferenceModel(model_dir, log=log)
        log("配准参数：%s，阈值：%.4f" % (m.board.name, m.threshold))
        results, skipped = infer_images(paths, m, out, log=log)
        def _apply():
            self._pd_results = results
            self._pd_single_idx = 0
            self._pd_update_batch()
            self._pd_update_single()
        self.root.after(0, _apply)

    def _pd_update_batch(self):
        self.pd_batch_tree.delete(*self.pd_batch_tree.get_children())
        for i, r in enumerate(self._pd_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.pd_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"], "%.2fpx" % r["error_px"]))

    def _pd_update_single(self):
        if not self._pd_results:
            self.pd_single_nav.configure(text="无结果")
            self._clear_canvas(self.pd_single_canvas_left)
            self._clear_canvas(self.pd_single_canvas_right)
            return
        self._pd_single_idx = max(0, min(self._pd_single_idx, len(self._pd_results) - 1))
        r = self._pd_results[self._pd_single_idx]
        self.pd_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._pd_single_idx + 1, len(self._pd_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.pd_single_canvas_left, r["crop_path"])
        self._show_image(self.pd_single_canvas_right, r["overlay"])

    def _pd_nav(self, step):
        if not self._pd_results:
            return
        self._pd_single_idx = (self._pd_single_idx + step) % len(self._pd_results)
        self._pd_update_single()

    def _pd_on_resize(self, event):
        if self._pd_results and self._pd_single_idx < len(self._pd_results):
            r = self._pd_results[self._pd_single_idx]
            self._show_image(self.pd_single_canvas_left, r["crop_path"])
            self._show_image(self.pd_single_canvas_right, r["overlay"])

    def _pd_on_batch_double(self, event):
        item = self.pd_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._pd_results):
            return
        self.pd_if_mode.set("single")
        self._pd_single_idx = idx
        self._pd_update_single()
        self._pd_switch_view()

    # ================================================================
    # 板块 5：GELIQI 检测（PatchCore 无监督，无需配准裁剪）
    # ================================================================
    def _build_geliqi_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self._build_geliqi_tab_train(nb)
        self._build_geliqi_tab_infer(nb)
        return panel

    def _build_geliqi_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")

        ttk.Label(f, text="提示：无需配准裁剪；epoch=1、OK集全量训练、阈值自动标定均已内化。",
                  foreground="#888").grid(row=0, column=0, columnspan=3, sticky="w", padx=8, pady=(2, 8))

        self.gl_tr_data = _row(f, "数据集文件夹", 1, browse=self._browse_dir)
        self.gl_tr_name = _row(f, "模型名", 2)
        self.gl_tr_out = _row(f, "输出位置", 3, browse=self._browse_dir)

        prog = ttk.Frame(f)
        prog.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.gl_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.gl_tr_progress.pack(side="left", fill="x", expand=True)
        self.gl_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.gl_tr_status.pack(side="left", padx=8)

        self.gl_tr_log = self._make_log_area(f, 5)
        self.gl_tr_log.tag_configure("done", foreground="#2ecc71", font=("", 10, "bold"))

        self._gl_train_stop = None

        def go(log):
            data = self.gl_tr_data.get().strip()
            name = self.gl_tr_name.get().strip()
            out = self.gl_tr_out.get().strip()
            if not (data and name and out):
                log("请填全：数据集文件夹、模型名、输出位置")
                return
            model_dir = os.path.join(out, name)
            stop_event = threading.Event()
            self._gl_train_stop = stop_event

            def _start():
                self.gl_tr_progress.start(12)
                self.gl_tr_status.configure(text="训练中…")
            self.root.after(0, _start)
            try:
                train_patchcore(data, model_dir, self.config["geliqi"], log=log, stop_event=stop_event)
                self._gl_log_done("训练完成！")
                log("模型目录：%s" % model_dir)

                def _done():
                    self.gl_tr_progress.stop()
                    self.gl_tr_status.configure(text="完成")
                self.root.after(0, _done)
            except StoppedError:
                log("训练已停止")

                def _stop():
                    self.gl_tr_progress.stop()
                    self.gl_tr_status.configure(text="已停止")
                self.root.after(0, _stop)
            except Exception:
                def _fail():
                    self.gl_tr_progress.stop()
                    self.gl_tr_status.configure(text="失败")
                self.root.after(0, _fail)
                raise
            finally:
                self._gl_train_stop = None

        def stop():
            if self._gl_train_stop is not None:
                self._gl_train_stop.set()

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=3, pady=6)
        ttk.Button(btns, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.gl_tr_log))).pack(side="left")
        ttk.Button(btns, text="停止", command=stop).pack(side="left", padx=8)

    def _gl_log_done(self, msg):
        def _apply():
            self.gl_tr_log.configure(state="normal")
            self.gl_tr_log.insert("end", msg + "\n", "done")
            self.gl_tr_log.see("end")
            self.gl_tr_log.configure(state="disabled")
        self.root.after(0, _apply)

    def _build_geliqi_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.gl_if_paths = []
        self._gl_results = []
        self._gl_single_idx = 0

        self.gl_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.gl_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入图片").pack(side="left")
        self.gl_if_add_btn = ttk.Button(row, text="选择图片", command=self._gl_add_images)
        self.gl_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._gl_clear_images).pack(side="left")
        self.gl_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.gl_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.gl_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.gl_if_mode, value="single",
                        command=self._gl_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.gl_if_mode, value="batch",
                        command=self._gl_switch_view).pack(side="left", padx=4)

        self.gl_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.gl_if_view = ttk.Frame(f)
        self.gl_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)
        self._gl_build_views()
        self._gl_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._gl_do_infer, self._log_writer(self.gl_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _gl_build_views(self):
        self.gl_single_view = ttk.Frame(self.gl_if_view)
        nav = ttk.Frame(self.gl_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._gl_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._gl_nav(1)).pack(side="left", padx=4)
        self.gl_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.gl_single_nav.pack(side="left", padx=8)
        ttk.Label(self.gl_single_view, text="原图", anchor="center").grid(row=1, column=0)
        ttk.Label(self.gl_single_view, text="叠加图", anchor="center").grid(row=1, column=1)
        self.gl_single_canvas_left = tk.Canvas(self.gl_single_view, bg="#151515", highlightthickness=0)
        self.gl_single_canvas_right = tk.Canvas(self.gl_single_view, bg="#151515", highlightthickness=0)
        self.gl_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.gl_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.gl_single_view.rowconfigure(2, weight=1)
        self.gl_single_view.columnconfigure(0, weight=1)
        self.gl_single_view.columnconfigure(1, weight=1)
        self.gl_single_canvas_left.bind("<Configure>", self._gl_on_resize)
        self.gl_single_canvas_right.bind("<Configure>", self._gl_on_resize)

        self.gl_batch_view = ttk.Frame(self.gl_if_view)
        cols = ("idx", "file", "score", "verdict")
        self.gl_batch_tree = ttk.Treeview(self.gl_batch_view, columns=cols, show="headings", selectmode="browse")
        self.gl_batch_tree.heading("idx", text="#")
        self.gl_batch_tree.heading("file", text="文件名")
        self.gl_batch_tree.heading("score", text="异常分数")
        self.gl_batch_tree.heading("verdict", text="判定")
        self.gl_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.gl_batch_tree.column("file", width=280, anchor="w")
        self.gl_batch_tree.column("score", width=100, anchor="center")
        self.gl_batch_tree.column("verdict", width=80, anchor="center")
        self.gl_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.gl_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.gl_batch_view, orient="vertical", command=self.gl_batch_tree.yview)
        self.gl_batch_tree.configure(yscrollcommand=sb.set)
        self.gl_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.gl_batch_tree.bind("<Double-1>", self._gl_on_batch_double)
        ttk.Label(self.gl_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _gl_switch_view(self):
        if self.gl_if_mode.get() == "batch":
            self.gl_single_view.pack_forget()
            self.gl_batch_view.pack(fill="both", expand=True)
            self.gl_if_add_btn.configure(text="选择文件夹", command=self._gl_add_folder)
        else:
            self.gl_batch_view.pack_forget()
            self.gl_single_view.pack(fill="both", expand=True)
            self.gl_if_add_btn.configure(text="选择图片", command=self._gl_add_images)

    def _gl_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.gl_if_paths:
                self.gl_if_paths.append(p)
        self.gl_if_count.configure(text="(%d 张)" % len(self.gl_if_paths))

    def _gl_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的图片文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.gl_if_paths:
                    self.gl_if_paths.append(p)
                    added += 1
        self.gl_if_count.configure(text="(%d 张)" % len(self.gl_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _gl_clear_images(self):
        self.gl_if_paths.clear()
        self.gl_if_count.configure(text="(0 张)")
        self._gl_results = []
        self._gl_single_idx = 0
        self._gl_update_batch()
        self._gl_update_single()

    def _gl_do_infer(self, log):
        model_dir = self.gl_if_model.get().strip()
        out = self.gl_if_out.get().strip()
        paths = list(self.gl_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入图片")
            return
        log("加载模型...")
        m = GeliqiModel(model_dir, log=log)
        log("阈值：%.4f（已内化）" % m.threshold)
        results, skipped = infer_geliqi(paths, m, out, log=log)

        def _apply():
            self._gl_results = results
            self._gl_single_idx = 0
            self._gl_update_batch()
            self._gl_update_single()
        self.root.after(0, _apply)

    def _gl_update_batch(self):
        self.gl_batch_tree.delete(*self.gl_batch_tree.get_children())
        for i, r in enumerate(self._gl_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.gl_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"]))

    def _gl_update_single(self):
        if not self._gl_results:
            self.gl_single_nav.configure(text="无结果")
            self._clear_canvas(self.gl_single_canvas_left)
            self._clear_canvas(self.gl_single_canvas_right)
            return
        self._gl_single_idx = max(0, min(self._gl_single_idx, len(self._gl_results) - 1))
        r = self._gl_results[self._gl_single_idx]
        self.gl_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._gl_single_idx + 1, len(self._gl_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.gl_single_canvas_left, r["crop_path"])
        self._show_image(self.gl_single_canvas_right, r["overlay"])

    def _gl_nav(self, step):
        if not self._gl_results:
            return
        self._gl_single_idx = (self._gl_single_idx + step) % len(self._gl_results)
        self._gl_update_single()

    def _gl_on_resize(self, event):
        if self._gl_results and self._gl_single_idx < len(self._gl_results):
            r = self._gl_results[self._gl_single_idx]
            self._show_image(self.gl_single_canvas_left, r["crop_path"])
            self._show_image(self.gl_single_canvas_right, r["overlay"])

    def _gl_on_batch_double(self, event):
        item = self.gl_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._gl_results):
            return
        self.gl_if_mode.set("single")
        self._gl_single_idx = idx
        self._gl_update_single()
        self._gl_switch_view()

    # ================================================================
    # 板块 6：TOUJING 检测（PatchCore，复用 GELIQI 引擎 + 绝对位置框抠图）
    # ================================================================
    def _build_toujing_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self._build_toujing_tab_crop(nb)
        self._build_toujing_tab_train(nb)
        self._build_toujing_tab_infer(nb)
        return panel

    # ---------- TOUJING 标签页1：抠图 ----------
    def _build_toujing_tab_crop(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="抠图")

        self.tj_ref_img = _row(f, "参考图", 0, browse=self._browse_file)
        ttk.Button(f, text="加载到画布", command=self._tj_load_ref).grid(row=0, column=3, padx=4, pady=3)

        size_row = ttk.Frame(f)
        size_row.grid(row=1, column=0, columnspan=4, sticky="w", padx=8, pady=(2, 2))
        self.tj_fixed_var = tk.BooleanVar(value=False)
        ttk.Checkbutton(size_row, text="固定框尺寸", variable=self.tj_fixed_var).pack(side="left")
        ttk.Label(size_row, text="宽").pack(side="left", padx=(8, 2))
        self.tj_fixed_w = ttk.Spinbox(size_row, from_=1, to=100000, width=8)
        self.tj_fixed_w.insert(0, "500")
        self.tj_fixed_w.pack(side="left")
        ttk.Label(size_row, text="高").pack(side="left", padx=(8, 2))
        self.tj_fixed_h = ttk.Spinbox(size_row, from_=1, to=100000, width=8)
        self.tj_fixed_h.insert(0, "500")
        self.tj_fixed_h.pack(side="left")
        ttk.Button(size_row, text="应用", width=6, command=self._tj_apply_fixed).pack(side="left", padx=6)
        ttk.Label(size_row, text="单位：原图像素；不勾选则自由拖框", foreground="#888").pack(side="left", padx=6)

        self.tj_canvas = _BoxCanvas(f, max_boxes=16)
        self.tj_canvas.grid(row=2, column=0, columnspan=4, sticky="nsew", padx=8, pady=4)
        self.tj_canvas.boxes_changed = self._tj_update_boxes
        f.rowconfigure(2, weight=1)
        f.columnconfigure(1, weight=1)

        self.tj_boxes_info = ttk.Label(f, text="已画 0 个框", foreground="#4dd7ff")
        self.tj_boxes_info.grid(row=3, column=0, columnspan=4, sticky="w", padx=8, pady=(2, 0))

        self.tj_boxes_file = _row(f, "框配置文件", 4, browse=self._browse_file)
        bf = ttk.Frame(f)
        bf.grid(row=4, column=3, padx=4, pady=3)
        ttk.Button(bf, text="保存框", command=self._tj_save_boxes).pack(side="left")
        ttk.Button(bf, text="加载框", command=self._tj_load_boxes).pack(side="left", padx=4)
        ttk.Button(bf, text="清空", command=self._tj_clear_boxes).pack(side="left")

        self.tj_crop_src = _row(f, "输入目录", 5, browse=self._browse_dir)
        self.tj_crop_out = _row(f, "输出目录", 6, browse=self._browse_dir)

        ttk.Button(f, text="批量抠图", command=lambda: self._run_async(self._tj_do_crop, self._log_writer(self.tj_crop_log))).grid(
            row=7, column=0, columnspan=4, pady=6)

        self.tj_crop_log = self._make_log_area(f, 8, expand=False, height=6)

    def _tj_load_ref(self):
        p = self.tj_ref_img.get().strip()
        if not p or not os.path.isfile(p):
            messagebox.showinfo("提示", "请先选择参考图")
            return
        self.tj_canvas.set_image(p)
        self._tj_update_boxes()

    def _tj_apply_fixed(self):
        if self.tj_fixed_var.get():
            try:
                w = int(self.tj_fixed_w.get())
                h = int(self.tj_fixed_h.get())
                if w < 1 or h < 1:
                    raise ValueError
            except ValueError:
                messagebox.showinfo("提示", "固定尺寸必须是大于 0 的整数")
                return
            self.tj_canvas.set_fixed((w, h))
        else:
            self.tj_canvas.set_fixed(None)

    def _tj_update_boxes(self):
        boxes = self.tj_canvas.get_boxes()
        if not boxes:
            self.tj_boxes_info.configure(text="已画 0 个框")
            return
        detail = "   |   ".join("#%d %dx%d" % (i + 1, b[2], b[3]) for i, b in enumerate(boxes))
        self.tj_boxes_info.configure(text="已画 %d 个框   %s" % (len(boxes), detail))

    def _tj_save_boxes(self):
        p = self.tj_boxes_file.get().strip()
        if not p:
            p = filedialog.asksaveasfilename(defaultextension=".json",
                                             filetypes=[("JSON", "*.json")])
            if not p:
                return
            self.tj_boxes_file.delete(0, "end")
            self.tj_boxes_file.insert(0, p)
        boxes = self.tj_canvas.get_boxes()
        if not boxes:
            messagebox.showinfo("提示", "还没有画框")
            return
        save_boxes(p, boxes)
        messagebox.showinfo("提示", "已保存 %d 个框 -> %s" % (len(boxes), p))

    def _tj_load_boxes(self):
        p = self.tj_boxes_file.get().strip()
        if not p or not os.path.isfile(p):
            p = filedialog.askopenfilename(filetypes=[("JSON", "*.json")])
            if not p:
                return
            self.tj_boxes_file.delete(0, "end")
            self.tj_boxes_file.insert(0, p)
        try:
            boxes = load_boxes(p)
            self.tj_canvas.set_boxes(boxes)
            self._tj_update_boxes()
        except Exception as e:
            messagebox.showinfo("提示", "读框配置失败：%s" % repr(e))

    def _tj_clear_boxes(self):
        self.tj_canvas.clear()

    def _tj_do_crop(self, log):
        src = self.tj_crop_src.get().strip()
        out = self.tj_crop_out.get().strip()
        if not (src and out):
            log("请填全：输入目录、输出目录")
            return
        boxes = self.tj_canvas.get_boxes()
        if not boxes:
            log("还没有画框，请先画框或加载框配置")
            return
        n_out, n_skip = crop_batch_dataset(src, boxes, out, log=log)
        log("批量抠图完成：输出 %d 张（自动分 OK/NG），跳过 %d 框 -> %s" % (n_out, n_skip, out))

    # ---------- TOUJING 标签页2：模型训练（复用 GELIQI 引擎） ----------
    def _build_toujing_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")

        ttk.Label(f, text="提示：数据集文件夹直接放已裁剪的单透镜图（OK/、NG/ 两个子目录，TOUJING1+TOUJING2 共 8 颗透镜混一起训练）；引擎与 GELIQI 完全共享（PatchCore，epoch=1、OK 全量、阈值自动标定）。",
                  foreground="#888").grid(row=0, column=0, columnspan=3, sticky="w", padx=8, pady=(2, 8))

        self.tj_tr_data = _row(f, "数据集文件夹", 1, browse=self._browse_dir)
        self.tj_tr_name = _row(f, "模型名", 2)
        self.tj_tr_out = _row(f, "输出位置", 3, browse=self._browse_dir)

        prog = ttk.Frame(f)
        prog.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.tj_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.tj_tr_progress.pack(side="left", fill="x", expand=True)
        self.tj_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.tj_tr_status.pack(side="left", padx=8)

        self.tj_tr_log = self._make_log_area(f, 5)
        self.tj_tr_log.tag_configure("done", foreground="#2ecc71", font=("", 10, "bold"))
        self._tj_train_stop = None

        def go(log):
            data = self.tj_tr_data.get().strip()
            name = self.tj_tr_name.get().strip()
            out = self.tj_tr_out.get().strip()
            if not (data and name and out):
                log("请填全：数据集文件夹、模型名、输出位置")
                return
            model_dir = os.path.join(out, name)
            stop_event = threading.Event()
            self._tj_train_stop = stop_event

            def _start():
                self.tj_tr_progress.start(12)
                self.tj_tr_status.configure(text="训练中…")
            self.root.after(0, _start)
            try:
                train_toujing(data, model_dir, self.config["toujing"], log=log,
                              stop_event=stop_event)
                self._tj_log_done("训练完成！")
                log("模型目录：%s" % model_dir)

                def _done():
                    self.tj_tr_progress.stop()
                    self.tj_tr_status.configure(text="完成")
                self.root.after(0, _done)
            except StoppedError:
                log("训练已停止")

                def _stop():
                    self.tj_tr_progress.stop()
                    self.tj_tr_status.configure(text="已停止")
                self.root.after(0, _stop)
            except Exception:
                def _fail():
                    self.tj_tr_progress.stop()
                    self.tj_tr_status.configure(text="失败")
                self.root.after(0, _fail)
                raise
            finally:
                self._tj_train_stop = None

        def stop():
            if self._tj_train_stop is not None:
                self._tj_train_stop.set()

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=3, pady=6)
        ttk.Button(btns, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.tj_tr_log))).pack(side="left")
        ttk.Button(btns, text="停止", command=stop).pack(side="left", padx=8)

    def _tj_log_done(self, msg):
        def _apply():
            self.tj_tr_log.configure(state="normal")
            self.tj_tr_log.insert("end", msg + "\n", "done")
            self.tj_tr_log.see("end")
            self.tj_tr_log.configure(state="disabled")
        self.root.after(0, _apply)

    # ---------- TOUJING 标签页3：检测推理（原图 + 框 + 复用 GELIQI 引擎） ----------
    def _build_toujing_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.tj_if_paths = []
        self._tj_results = []
        self._tj_single_idx = 0

        self.tj_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.tj_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入图片").pack(side="left")
        self.tj_if_add_btn = ttk.Button(row, text="选择图片", command=self._tj_add_images)
        self.tj_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._tj_clear_images).pack(side="left")
        self.tj_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.tj_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.tj_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.tj_if_mode, value="single",
                        command=self._tj_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.tj_if_mode, value="batch",
                        command=self._tj_switch_view).pack(side="left", padx=4)

        self.tj_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.tj_if_view = ttk.Frame(f)
        self.tj_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(1, weight=1)
        self._tj_build_views()
        self._tj_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._tj_do_infer, self._log_writer(self.tj_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _tj_build_views(self):
        self.tj_single_view = ttk.Frame(self.tj_if_view)
        nav = ttk.Frame(self.tj_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._tj_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._tj_nav(1)).pack(side="left", padx=4)
        self.tj_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.tj_single_nav.pack(side="left", padx=8)
        ttk.Label(self.tj_single_view, text="原图", anchor="center").grid(row=1, column=0)
        ttk.Label(self.tj_single_view, text="叠加图", anchor="center").grid(row=1, column=1)
        self.tj_single_canvas_left = tk.Canvas(self.tj_single_view, bg="#151515", highlightthickness=0)
        self.tj_single_canvas_right = tk.Canvas(self.tj_single_view, bg="#151515", highlightthickness=0)
        self.tj_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.tj_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.tj_single_view.rowconfigure(2, weight=1)
        self.tj_single_view.columnconfigure(0, weight=1)
        self.tj_single_view.columnconfigure(1, weight=1)
        self.tj_single_canvas_left.bind("<Configure>", self._tj_on_resize)
        self.tj_single_canvas_right.bind("<Configure>", self._tj_on_resize)

        self.tj_batch_view = ttk.Frame(self.tj_if_view)
        cols = ("idx", "file", "score", "verdict")
        self.tj_batch_tree = ttk.Treeview(self.tj_batch_view, columns=cols, show="headings", selectmode="browse")
        self.tj_batch_tree.heading("idx", text="#")
        self.tj_batch_tree.heading("file", text="文件名")
        self.tj_batch_tree.heading("score", text="异常分数")
        self.tj_batch_tree.heading("verdict", text="判定")
        self.tj_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.tj_batch_tree.column("file", width=280, anchor="w")
        self.tj_batch_tree.column("score", width=100, anchor="center")
        self.tj_batch_tree.column("verdict", width=80, anchor="center")
        self.tj_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.tj_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.tj_batch_view, orient="vertical", command=self.tj_batch_tree.yview)
        self.tj_batch_tree.configure(yscrollcommand=sb.set)
        self.tj_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.tj_batch_tree.bind("<Double-1>", self._tj_on_batch_double)
        ttk.Label(self.tj_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _tj_switch_view(self):
        if self.tj_if_mode.get() == "batch":
            self.tj_single_view.pack_forget()
            self.tj_batch_view.pack(fill="both", expand=True)
            self.tj_if_add_btn.configure(text="选择文件夹", command=self._tj_add_folder)
        else:
            self.tj_batch_view.pack_forget()
            self.tj_single_view.pack(fill="both", expand=True)
            self.tj_if_add_btn.configure(text="选择图片", command=self._tj_add_images)

    def _tj_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.tj_if_paths:
                self.tj_if_paths.append(p)
        self.tj_if_count.configure(text="(%d 张)" % len(self.tj_if_paths))

    def _tj_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的原图文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.tj_if_paths:
                    self.tj_if_paths.append(p)
                    added += 1
        self.tj_if_count.configure(text="(%d 张)" % len(self.tj_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _tj_clear_images(self):
        self.tj_if_paths.clear()
        self.tj_if_count.configure(text="(0 张)")
        self._tj_results = []
        self._tj_single_idx = 0
        self._tj_update_batch()
        self._tj_update_single()

    def _tj_do_infer(self, log):
        model_dir = self.tj_if_model.get().strip()
        out = self.tj_if_out.get().strip()
        paths = list(self.tj_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入图片")
            return
        log("加载模型...")
        m = GeliqiModel(model_dir, log=log, module_key="toujing")
        log("阈值：%.4f（已内化）" % m.threshold)
        results, skipped = infer_toujing(paths, m, out, log=log)

        def _apply():
            self._tj_results = results
            self._tj_single_idx = 0
            self._tj_update_batch()
            self._tj_update_single()
        self.root.after(0, _apply)

    def _tj_update_batch(self):
        self.tj_batch_tree.delete(*self.tj_batch_tree.get_children())
        for i, r in enumerate(self._tj_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.tj_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"]))

    def _tj_update_single(self):
        if not self._tj_results:
            self.tj_single_nav.configure(text="无结果")
            self._clear_canvas(self.tj_single_canvas_left)
            self._clear_canvas(self.tj_single_canvas_right)
            return
        self._tj_single_idx = max(0, min(self._tj_single_idx, len(self._tj_results) - 1))
        r = self._tj_results[self._tj_single_idx]
        self.tj_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._tj_single_idx + 1, len(self._tj_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.tj_single_canvas_left, r["crop_path"])
        self._show_image(self.tj_single_canvas_right, r["overlay"])

    def _tj_nav(self, step):
        if not self._tj_results:
            return
        self._tj_single_idx = (self._tj_single_idx + step) % len(self._tj_results)
        self._tj_update_single()

    def _tj_on_resize(self, event):
        if self._tj_results and self._tj_single_idx < len(self._tj_results):
            r = self._tj_results[self._tj_single_idx]
            self._show_image(self.tj_single_canvas_left, r["crop_path"])
            self._show_image(self.tj_single_canvas_right, r["overlay"])

    def _tj_on_batch_double(self, event):
        item = self.tj_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._tj_results):
            return
        self.tj_if_mode.set("single")
        self._tj_single_idx = idx
        self._tj_update_single()
        self._tj_switch_view()

    # ================================================================
    # 板块 7：BMJSZ 检测（板面金手指，PatchCore 无监督，复用 GELIQI 引擎）
    # ================================================================
    def _build_bmjsz_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self._build_bmjsz_tab_train(nb)
        self._build_bmjsz_tab_infer(nb)
        return panel

    def _build_bmjsz_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")

        ttk.Label(f, text="提示：无需配准/抠图；直接读单张金手指图（OK/NG 两个子目录）。epoch=1、OK集全量训练、阈值自动标定均已内化，与 GELIQI 共享同一 PatchCore 引擎。",
                  foreground="#888").grid(row=0, column=0, columnspan=3, sticky="w", padx=8, pady=(2, 8))

        self.bm_tr_data = _row(f, "数据集文件夹", 1, browse=self._browse_dir)
        self.bm_tr_name = _row(f, "模型名", 2)
        self.bm_tr_out = _row(f, "输出位置", 3, browse=self._browse_dir)

        prog = ttk.Frame(f)
        prog.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.bm_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.bm_tr_progress.pack(side="left", fill="x", expand=True)
        self.bm_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.bm_tr_status.pack(side="left", padx=8)

        self.bm_tr_log = self._make_log_area(f, 5)
        self.bm_tr_log.tag_configure("done", foreground="#2ecc71", font=("", 10, "bold"))

        self._bm_train_stop = None

        def go(log):
            data = self.bm_tr_data.get().strip()
            name = self.bm_tr_name.get().strip()
            out = self.bm_tr_out.get().strip()
            if not (data and name and out):
                log("请填全：数据集文件夹、模型名、输出位置")
                return
            model_dir = os.path.join(out, name)
            stop_event = threading.Event()
            self._bm_train_stop = stop_event

            def _start():
                self.bm_tr_progress.start(12)
                self.bm_tr_status.configure(text="训练中…")
            self.root.after(0, _start)
            try:
                train_bmjsz(data, model_dir, self.config["bmjsz"], log=log, stop_event=stop_event)
                self._bm_log_done("训练完成！")
                log("模型目录：%s" % model_dir)

                def _done():
                    self.bm_tr_progress.stop()
                    self.bm_tr_status.configure(text="完成")
                self.root.after(0, _done)
            except StoppedError:
                log("训练已停止")

                def _stop():
                    self.bm_tr_progress.stop()
                    self.bm_tr_status.configure(text="已停止")
                self.root.after(0, _stop)
            except Exception:
                def _fail():
                    self.bm_tr_progress.stop()
                    self.bm_tr_status.configure(text="失败")
                self.root.after(0, _fail)
                raise
            finally:
                self._bm_train_stop = None

        def stop():
            if self._bm_train_stop is not None:
                self._bm_train_stop.set()

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=3, pady=6)
        ttk.Button(btns, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.bm_tr_log))).pack(side="left")
        ttk.Button(btns, text="停止", command=stop).pack(side="left", padx=8)

    def _bm_log_done(self, msg):
        def _apply():
            self.bm_tr_log.configure(state="normal")
            self.bm_tr_log.insert("end", msg + "\n", "done")
            self.bm_tr_log.see("end")
            self.bm_tr_log.configure(state="disabled")
        self.root.after(0, _apply)

    def _build_bmjsz_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.bm_if_paths = []
        self._bm_results = []
        self._bm_single_idx = 0

        self.bm_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.bm_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入图片").pack(side="left")
        self.bm_if_add_btn = ttk.Button(row, text="选择图片", command=self._bm_add_images)
        self.bm_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._bm_clear_images).pack(side="left")
        self.bm_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.bm_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.bm_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.bm_if_mode, value="single",
                        command=self._bm_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.bm_if_mode, value="batch",
                        command=self._bm_switch_view).pack(side="left", padx=4)

        self.bm_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.bm_if_view = ttk.Frame(f)
        self.bm_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)
        self._bm_build_views()
        self._bm_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._bm_do_infer, self._log_writer(self.bm_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _bm_build_views(self):
        self.bm_single_view = ttk.Frame(self.bm_if_view)
        nav = ttk.Frame(self.bm_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._bm_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._bm_nav(1)).pack(side="left", padx=4)
        self.bm_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.bm_single_nav.pack(side="left", padx=8)
        ttk.Label(self.bm_single_view, text="原图", anchor="center").grid(row=1, column=0)
        ttk.Label(self.bm_single_view, text="叠加图", anchor="center").grid(row=1, column=1)
        self.bm_single_canvas_left = tk.Canvas(self.bm_single_view, bg="#151515", highlightthickness=0)
        self.bm_single_canvas_right = tk.Canvas(self.bm_single_view, bg="#151515", highlightthickness=0)
        self.bm_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.bm_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.bm_single_view.rowconfigure(2, weight=1)
        self.bm_single_view.columnconfigure(0, weight=1)
        self.bm_single_view.columnconfigure(1, weight=1)
        self.bm_single_canvas_left.bind("<Configure>", self._bm_on_resize)
        self.bm_single_canvas_right.bind("<Configure>", self._bm_on_resize)

        self.bm_batch_view = ttk.Frame(self.bm_if_view)
        cols = ("idx", "file", "score", "verdict")
        self.bm_batch_tree = ttk.Treeview(self.bm_batch_view, columns=cols, show="headings", selectmode="browse")
        self.bm_batch_tree.heading("idx", text="#")
        self.bm_batch_tree.heading("file", text="文件名")
        self.bm_batch_tree.heading("score", text="异常分数")
        self.bm_batch_tree.heading("verdict", text="判定")
        self.bm_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.bm_batch_tree.column("file", width=280, anchor="w")
        self.bm_batch_tree.column("score", width=100, anchor="center")
        self.bm_batch_tree.column("verdict", width=80, anchor="center")
        self.bm_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.bm_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.bm_batch_view, orient="vertical", command=self.bm_batch_tree.yview)
        self.bm_batch_tree.configure(yscrollcommand=sb.set)
        self.bm_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.bm_batch_tree.bind("<Double-1>", self._bm_on_batch_double)
        ttk.Label(self.bm_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _bm_switch_view(self):
        if self.bm_if_mode.get() == "batch":
            self.bm_single_view.pack_forget()
            self.bm_batch_view.pack(fill="both", expand=True)
            self.bm_if_add_btn.configure(text="选择文件夹", command=self._bm_add_folder)
        else:
            self.bm_batch_view.pack_forget()
            self.bm_single_view.pack(fill="both", expand=True)
            self.bm_if_add_btn.configure(text="选择图片", command=self._bm_add_images)

    def _bm_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.bm_if_paths:
                self.bm_if_paths.append(p)
        self.bm_if_count.configure(text="(%d 张)" % len(self.bm_if_paths))

    def _bm_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的图片文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.bm_if_paths:
                    self.bm_if_paths.append(p)
                    added += 1
        self.bm_if_count.configure(text="(%d 张)" % len(self.bm_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _bm_clear_images(self):
        self.bm_if_paths.clear()
        self.bm_if_count.configure(text="(0 张)")
        self._bm_results = []
        self._bm_single_idx = 0
        self._bm_update_batch()
        self._bm_update_single()

    def _bm_do_infer(self, log):
        model_dir = self.bm_if_model.get().strip()
        out = self.bm_if_out.get().strip()
        paths = list(self.bm_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入图片")
            return
        log("加载模型...")
        m = GeliqiModel(model_dir, log=log, module_key="bmjsz")
        log("阈值：%.4f（已内化）" % m.threshold)
        results, skipped = infer_bmjsz(paths, m, out, log=log)

        def _apply():
            self._bm_results = results
            self._bm_single_idx = 0
            self._bm_update_batch()
            self._bm_update_single()
        self.root.after(0, _apply)

    def _bm_update_batch(self):
        self.bm_batch_tree.delete(*self.bm_batch_tree.get_children())
        for i, r in enumerate(self._bm_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.bm_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"]))

    def _bm_update_single(self):
        if not self._bm_results:
            self.bm_single_nav.configure(text="无结果")
            self._clear_canvas(self.bm_single_canvas_left)
            self._clear_canvas(self.bm_single_canvas_right)
            return
        self._bm_single_idx = max(0, min(self._bm_single_idx, len(self._bm_results) - 1))
        r = self._bm_results[self._bm_single_idx]
        self.bm_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._bm_single_idx + 1, len(self._bm_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.bm_single_canvas_left, r["crop_path"])
        self._show_image(self.bm_single_canvas_right, r["overlay"])

    def _bm_nav(self, step):
        if not self._bm_results:
            return
        self._bm_single_idx = (self._bm_single_idx + step) % len(self._bm_results)
        self._bm_update_single()

    def _bm_on_resize(self, event):
        if self._bm_results and self._bm_single_idx < len(self._bm_results):
            r = self._bm_results[self._bm_single_idx]
            self._show_image(self.bm_single_canvas_left, r["crop_path"])
            self._show_image(self.bm_single_canvas_right, r["overlay"])

    def _bm_on_batch_double(self, event):
        item = self.bm_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._bm_results):
            return
        self.bm_if_mode.set("single")
        self._bm_single_idx = idx
        self._bm_update_single()
        self._bm_switch_view()

    # ---------- 工具 ----------
    def _browse_file(self, ent):
        p = filedialog.askopenfilename()
        if p:
            ent.delete(0, "end")
            ent.insert(0, p)

    def _browse_dir(self, ent):
        p = filedialog.askdirectory()
        if p:
            ent.delete(0, "end")
            ent.insert(0, p)

    def _add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.if_paths:
                self.if_paths.append(p)
        self.if_count.configure(text="(%d 张)" % len(self.if_paths))

    def _add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的图片文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.if_paths:
                    self.if_paths.append(p)
                    added += 1
        self.if_count.configure(text="(%d 张)" % len(self.if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")
        else:
            self._log_writer(self.if_log)("已从文件夹添加 %d 张图（共 %d 张）" % (added, len(self.if_paths)))

    def _clear_images(self):
        self.if_paths.clear()
        self.if_count.configure(text="(0 张)")
        self._infer_results = []
        self._infer_skipped = []
        self._single_idx = 0
        self._update_batch_list()
        self._update_single()
        self._log_writer(self.if_log)("已清空输入图片与结果")


    # ================================================================
    # 板块 8：PD 检测（奶嘴，PatchCore + jianjie 条带配准裁剪）
    # 训练读「奶嘴单图」，推理端加载配准+裁剪参数现场配准裁剪后喂引擎（同 TIA 模式）。
    # ================================================================
    def _build_pdn_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self._build_pdn_tab_register(nb)
        self._build_pdn_tab_train(nb)
        self._build_pdn_tab_infer(nb)
        return panel

    # ---------- PD 标签页1：配准参数 ----------
    def _build_pdn_tab_register(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="配准参数")

        self.pdn_ref_img = _row(f, "参考图", 0, browse=self._browse_file)
        ttk.Button(f, text="加载到画布", command=self._pdn_load_ref).grid(row=0, column=3, padx=4, pady=3)

        # 左窗工具条：画工作区 / 撤回
        left_tool = ttk.Frame(f)
        left_tool.grid(row=1, column=0, columnspan=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Button(left_tool, text="画工作区", command=lambda: self.pdn_left.set_mode("polygon")).pack(side="left")
        ttk.Button(left_tool, text="撤回", command=lambda: self.pdn_left._on_undo()).pack(side="left", padx=6)
        ttk.Label(left_tool, text="左键点顶点，回到起点吸附闭合 · 右键拖动平移 · Ctrl+滚轮缩放",
                  foreground="#888").pack(side="left", padx=6)

        # 右窗工具条：撤回
        right_tool = ttk.Frame(f)
        right_tool.grid(row=1, column=2, sticky="w", padx=8, pady=(4, 2))
        ttk.Button(right_tool, text="撤回", command=lambda: self.pdn_right._on_undo()).pack(side="left")

        # 左窗：多边形标注 jianjie_detect
        self.pdn_left = Labeler(f, width=500, height=480)
        self.pdn_left.grid(row=2, column=0, sticky="nsew", padx=(8, 2), pady=4)
        self.pdn_left.on_polygon_done = self._pdn_on_polygon

        # 中间：配准（同 TIA：箭头 + 文字）
        mid = ttk.Frame(f)
        mid.grid(row=2, column=1, padx=2)
        ttk.Button(mid, text="→", width=4, command=self._pdn_do_align).pack(pady=4)
        ttk.Label(mid, text="配准").pack()

        # 右窗：矩形标注 4 奶嘴框（与左窗同宽，避免被挤压）
        self.pdn_right = AnCanvas(f, "boxes", self._pdn_editor_changed, lambda: True,
                                  width=500, height=480)
        self.pdn_right.view = "PD"
        self.pdn_right.grid(row=2, column=2, sticky="nsew", padx=(2, 8), pady=4)

        f.rowconfigure(2, weight=1)
        f.columnconfigure(0, weight=1)
        f.columnconfigure(2, weight=1)

        roi_row = ttk.Frame(f)
        roi_row.grid(row=3, column=0, columnspan=4, sticky="w", padx=8, pady=(6, 2))
        ttk.Label(roi_row, text="波导口框大小").pack(side="left")
        self.pdn_roi_size = ttk.Spinbox(roi_row, from_=50, to=1000, width=8)
        self.pdn_roi_size.insert(0, "60")
        self.pdn_roi_size.pack(side="left", padx=6)
        ttk.Label(roi_row, text="围绕每个波导口框中心裁出的正方形边长", foreground="#888").pack(side="left", padx=6)

        self.pdn_crop_src = _row(f, "原图目录（含 OK/NG）", 4, browse=self._browse_dir)
        self.pdn_crop_out = _row(f, "输出目录（自动分 OK/NG）", 5, browse=self._browse_dir)

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=4, pady=6)
        ttk.Button(btns, text="保存配准参数",
                   command=lambda: self._run_async(self._pdn_save_register, self._log_writer(self.pdn_log))).pack(side="left")
        ttk.Button(btns, text="开始批量配准裁剪",
                   command=lambda: self._run_async(self._pdn_do_crop, self._log_writer(self.pdn_log))).pack(side="left", padx=8)

        # 日志缩小、贴底，腾出空间给可视化窗口
        self.pdn_log = self._make_log_area(f, 7, expand=False, height=4)

    def _pdn_log(self, msg):
        self._log_writer(self.pdn_log)(msg)

    def _pdn_editor_changed(self):
        self._pdn_log("右窗 %d 个波导口框" % len(self.pdn_right.items))

    def _pdn_on_polygon(self, pts):
        self._pdn_log("左窗 jianjie_detect 多边形：%d 个顶点" % len(pts))

    def _pdn_do_align(self):
        """配准按钮：左窗画完 jianjie_detect 多边形后，把该区域（左移含 FA 板）裁到右窗，
        操作人员在右窗框 4 个奶嘴框。"""
        if not self.pdn_left.has_image():
            messagebox.showwarning("提示", "先加载参考图")
            return
        poly = self.pdn_left.polygon
        if not poly or len(poly) < 3:
            messagebox.showwarning("提示", "先在左窗画 jianjie_detect 多边形")
            return
        img = self.pdn_left.get_image()
        H, W = img.shape[:2]
        xs = [p[0] for p in poly]
        ys = [p[1] for p in poly]
        x0, x1 = int(min(xs)), int(max(xs))
        y0, y1 = int(min(ys)), int(max(ys))
        # 左移较多余量显示 FA 板，其余三边小余量
        rx0 = max(0, x0 - 120)
        ry0 = max(0, y0 - 15)
        rx1 = min(W, x1 + 15)
        ry1 = min(H, y1 + 15)
        crop = img[ry0:ry1, rx0:rx1].copy()
        self.pdn_right_offset = (rx0, ry0)
        # 回填已保存的奶嘴框（参考图坐标 -> 裁剪图坐标）
        reg = self.config["pd"].get("register") or {}
        items = []
        if reg.get("reference_image") == self.pdn_ref_img.get().strip():
            for i, b in enumerate(reg.get("boxes") or []):
                items.append({"roi_id": "PD-P%04d" % (i + 1),
                              "box": [b[0] - rx0, b[1] - ry0, b[2] - rx0, b[3] - ry0]})
        self.pdn_right.reset(image=crop, items=items)
        self._pdn_log("配准完成：条带 bbox %s -> 右窗 %d×%d（左移 %dpx 含 FA 板，右窗 %d 个波导口框）"
                      % ([x0, y0, x1, y1], crop.shape[1], crop.shape[0], rx0, len(items)))

    def _pdn_load_ref(self):
        p = self.pdn_ref_img.get().strip()
        if not p:
            messagebox.showwarning("提示", "先选择参考图路径")
            return
        try:
            img = imread_u(p)
            if img is None:
                raise RuntimeError("读图失败")
        except Exception as e:
            messagebox.showerror("错误", str(e))
            return
        self.pdn_left.load_image_array(img)
        self.pdn_left.set_mode("polygon")
        self.pdn_right.reset(image=None)   # 右窗不随加载同步显示图片
        self.pdn_right_offset = (0, 0)
        # 回填已保存的多边形 / roi_size（同一张参考图时）
        reg = self.config["pd"].get("register") or {}
        if reg.get("reference_image") == p:
            poly = reg.get("jianjie_polygon")
            if poly and len(poly) >= 3:
                self.pdn_left.load_polygon(poly)
            self.pdn_roi_size.delete(0, "end")
            self.pdn_roi_size.insert(0, str(reg.get("roi_size", 60)))
        self._pdn_log("已加载参考图 %dx%d（左窗画 jianjie_detect 多边形，再点「配准」看右窗）"
                      % (img.shape[1], img.shape[0]))

    def _pdn_save_register(self, log):
        ref_img = self.pdn_ref_img.get().strip()
        if not ref_img:
            log("先选择并加载参考图")
            return
        poly = self.pdn_left.polygon
        if not poly or len(poly) < 3:
            log("先在左窗画 jianjie_detect 多边形")
            return
        if not self.pdn_right.items:
            log("右窗需要画波导口框（一般 4 个）")
            return
        try:
            roi = int(self.pdn_roi_size.get())
        except ValueError:
            log("ROI 边长必须是整数")
            return
        xs = [p[0] for p in poly]
        ys = [p[1] for p in poly]
        x0, x1 = int(min(xs)), int(max(xs))
        y0, y1 = int(min(ys)), int(max(ys))
        ox, oy = getattr(self, "pdn_right_offset", (0, 0))
        boxes = []
        for r in sorted(self.pdn_right.items, key=lambda r: r["box"][1]):
            b = r["box"]
            boxes.append([int(b[0]) + ox, int(b[1]) + oy, int(b[2]) + ox, int(b[3]) + oy])
        self.config["pd"]["register"] = {
            "reference_image": ref_img,
            "jianjie_bbox": [x0, y0, x1, y1],
            "jianjie_polygon": [[int(a), int(b)] for a, b in poly],
            "boxes": boxes,
            "roi_size": roi,
            "clahe": {"clipLimit": 3.0, "tileGridSize": [16, 16]},
        }
        self._save_config()
        log("已保存配准参数：条带 bbox %s，%d 个波导口框，ROI=%dpx"
            % ([x0, y0, x1, y1], len(boxes), roi))

    def _pdn_do_crop(self, log):
        reg = self.config["pd"].get("register") or {}
        if not (reg.get("reference_image") and reg.get("jianjie_bbox") and reg.get("boxes")):
            log("先保存配准参数")
            return
        src = self.pdn_crop_src.get().strip()
        out = self.pdn_crop_out.get().strip()
        if not (src and out):
            log("请填全：批量配准裁剪、输出文件夹")
            return
        try:
            r = PDRegister(reg)
        except Exception as e:
            log("配准参数无效：%s" % repr(e))
            return
        batch_crop(r, src, out, log=log)

    # ---------- PD 标签页2：模型训练（复用 GELIQI 引擎） ----------
    def _build_pdn_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")

        ttk.Label(f, text="提示：数据集文件夹放已裁剪的波导口单图（OK/、NG/ 两个子目录）；引擎与 GELIQI 共享（PatchCore，epoch=1、OK 全量、阈值自动标定）。",
                  foreground="#888").grid(row=0, column=0, columnspan=3, sticky="w", padx=8, pady=(2, 8))

        self.pdn_tr_data = _row(f, "数据集文件夹", 1, browse=self._browse_dir)
        self.pdn_tr_name = _row(f, "模型名", 2)
        self.pdn_tr_out = _row(f, "输出位置", 3, browse=self._browse_dir)

        prog = ttk.Frame(f)
        prog.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.pdn_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.pdn_tr_progress.pack(side="left", fill="x", expand=True)
        self.pdn_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.pdn_tr_status.pack(side="left", padx=8)

        self.pdn_tr_log = self._make_log_area(f, 5)
        self.pdn_tr_log.tag_configure("done", foreground="#2ecc71", font=("", 10, "bold"))
        self._pdn_train_stop = None

        def go(log):
            data = self.pdn_tr_data.get().strip()
            name = self.pdn_tr_name.get().strip()
            out = self.pdn_tr_out.get().strip()
            if not (data and name and out):
                log("请填全：数据集文件夹、模型名、输出位置")
                return
            model_dir = os.path.join(out, name)
            stop_event = threading.Event()
            self._pdn_train_stop = stop_event

            def _start():
                self.pdn_tr_progress.start(12)
                self.pdn_tr_status.configure(text="训练中…")
            self.root.after(0, _start)
            try:
                train_pd(data, model_dir, self.config["pd"], log=log, stop_event=stop_event)
                self._pdn_log_done("训练完成！")
                log("模型目录：%s" % model_dir)

                def _done():
                    self.pdn_tr_progress.stop()
                    self.pdn_tr_status.configure(text="完成")
                self.root.after(0, _done)
            except StoppedError:
                log("训练已停止")

                def _stop():
                    self.pdn_tr_progress.stop()
                    self.pdn_tr_status.configure(text="已停止")
                self.root.after(0, _stop)
            except Exception:
                def _fail():
                    self.pdn_tr_progress.stop()
                    self.pdn_tr_status.configure(text="失败")
                self.root.after(0, _fail)
                raise
            finally:
                self._pdn_train_stop = None

        def stop():
            if self._pdn_train_stop is not None:
                self._pdn_train_stop.set()

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=3, pady=6)
        ttk.Button(btns, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.pdn_tr_log))).pack(side="left")
        ttk.Button(btns, text="停止", command=stop).pack(side="left", padx=8)

    def _pdn_log_done(self, msg):
        def _apply():
            self.pdn_tr_log.configure(state="normal")
            self.pdn_tr_log.insert("end", msg + "\n", "done")
            self.pdn_tr_log.see("end")
            self.pdn_tr_log.configure(state="disabled")
        self.root.after(0, _apply)

    # ---------- PD 标签页3：检测推理（原图 + 配准裁剪 + 复用 GELIQI 引擎） ----------
    def _build_pdn_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.pdn_if_paths = []
        self._pdn_results = []
        self._pdn_single_idx = 0

        self.pdn_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.pdn_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入原图").pack(side="left")
        self.pdn_if_add_btn = ttk.Button(row, text="选择图片", command=self._pdn_add_images)
        self.pdn_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._pdn_clear_images).pack(side="left")
        self.pdn_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.pdn_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.pdn_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.pdn_if_mode, value="single",
                        command=self._pdn_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.pdn_if_mode, value="batch",
                        command=self._pdn_switch_view).pack(side="left", padx=4)

        self.pdn_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.pdn_if_view = ttk.Frame(f)
        self.pdn_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(1, weight=1)
        self._pdn_build_views()
        self._pdn_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._pdn_do_infer, self._log_writer(self.pdn_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _pdn_build_views(self):
        self.pdn_single_view = ttk.Frame(self.pdn_if_view)
        nav = ttk.Frame(self.pdn_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._pdn_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._pdn_nav(1)).pack(side="left", padx=4)
        self.pdn_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.pdn_single_nav.pack(side="left", padx=8)
        ttk.Label(self.pdn_single_view, text="原图叠加", anchor="center").grid(row=1, column=0)
        ttk.Label(self.pdn_single_view, text="4 波导口框", anchor="center").grid(row=1, column=1)
        self.pdn_single_canvas_left = tk.Canvas(self.pdn_single_view, bg="#151515", highlightthickness=0)
        self.pdn_single_canvas_right = tk.Canvas(self.pdn_single_view, bg="#151515", highlightthickness=0)
        self.pdn_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.pdn_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.pdn_single_view.rowconfigure(2, weight=1)
        self.pdn_single_view.columnconfigure(0, weight=1)
        self.pdn_single_view.columnconfigure(1, weight=1)
        self.pdn_single_canvas_left.bind("<Configure>", self._pdn_on_resize)
        self.pdn_single_canvas_right.bind("<Configure>", self._pdn_on_resize)

        self.pdn_batch_view = ttk.Frame(self.pdn_if_view)
        cols = ("idx", "file", "score", "verdict")
        self.pdn_batch_tree = ttk.Treeview(self.pdn_batch_view, columns=cols, show="headings", selectmode="browse")
        self.pdn_batch_tree.heading("idx", text="#")
        self.pdn_batch_tree.heading("file", text="文件名")
        self.pdn_batch_tree.heading("score", text="异常分数")
        self.pdn_batch_tree.heading("verdict", text="判定")
        self.pdn_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.pdn_batch_tree.column("file", width=280, anchor="w")
        self.pdn_batch_tree.column("score", width=100, anchor="center")
        self.pdn_batch_tree.column("verdict", width=80, anchor="center")
        self.pdn_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.pdn_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.pdn_batch_view, orient="vertical", command=self.pdn_batch_tree.yview)
        self.pdn_batch_tree.configure(yscrollcommand=sb.set)
        self.pdn_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.pdn_batch_tree.bind("<Double-1>", self._pdn_on_batch_double)
        ttk.Label(self.pdn_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _pdn_switch_view(self):
        if self.pdn_if_mode.get() == "batch":
            self.pdn_single_view.pack_forget()
            self.pdn_batch_view.pack(fill="both", expand=True)
            self.pdn_if_add_btn.configure(text="选择文件夹", command=self._pdn_add_folder)
        else:
            self.pdn_batch_view.pack_forget()
            self.pdn_single_view.pack(fill="both", expand=True)
            self.pdn_if_add_btn.configure(text="选择图片", command=self._pdn_add_images)

    def _pdn_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.pdn_if_paths:
                self.pdn_if_paths.append(p)
        self.pdn_if_count.configure(text="(%d 张)" % len(self.pdn_if_paths))

    def _pdn_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的原图文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.pdn_if_paths:
                    self.pdn_if_paths.append(p)
                    added += 1
        self.pdn_if_count.configure(text="(%d 张)" % len(self.pdn_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _pdn_clear_images(self):
        self.pdn_if_paths.clear()
        self.pdn_if_count.configure(text="(0 张)")
        self._pdn_results = []
        self._pdn_single_idx = 0
        self._pdn_update_batch()
        self._pdn_update_single()

    def _pdn_do_infer(self, log):
        model_dir = self.pdn_if_model.get().strip()
        out = self.pdn_if_out.get().strip()
        paths = list(self.pdn_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入原图")
            return
        log("加载模型...")
        m = GeliqiModel(model_dir, log=log, module_key="pd")
        log("阈值：%.4f（已内化）；配准参数已随模型内嵌" % m.threshold)
        results, skipped = infer_pd(paths, m, out, log=log)

        def _apply():
            self._pdn_results = results
            self._pdn_single_idx = 0
            self._pdn_update_batch()
            self._pdn_update_single()
        self.root.after(0, _apply)

    def _pdn_update_batch(self):
        self.pdn_batch_tree.delete(*self.pdn_batch_tree.get_children())
        for i, r in enumerate(self._pdn_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.pdn_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"]))

    def _pdn_update_single(self):
        if not self._pdn_results:
            self.pdn_single_nav.configure(text="无结果")
            self._clear_canvas(self.pdn_single_canvas_left)
            self._clear_canvas(self.pdn_single_canvas_right)
            return
        self._pdn_single_idx = max(0, min(self._pdn_single_idx, len(self._pdn_results) - 1))
        r = self._pdn_results[self._pdn_single_idx]
        self.pdn_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._pdn_single_idx + 1, len(self._pdn_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.pdn_single_canvas_left, r["crop_path"])
        self._show_image(self.pdn_single_canvas_right, r["overlay"])

    def _pdn_nav(self, step):
        if not self._pdn_results:
            return
        self._pdn_single_idx = (self._pdn_single_idx + step) % len(self._pdn_results)
        self._pdn_update_single()

    def _pdn_on_resize(self, event):
        if self._pdn_results and self._pdn_single_idx < len(self._pdn_results):
            r = self._pdn_results[self._pdn_single_idx]
            self._show_image(self.pdn_single_canvas_left, r["crop_path"])
            self._show_image(self.pdn_single_canvas_right, r["overlay"])

    def _pdn_on_batch_double(self, event):
        item = self.pdn_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._pdn_results):
            return
        self.pdn_if_mode.set("single")
        self._pdn_single_idx = idx
        self._pdn_update_single()
        self._pdn_switch_view()


    # ================================================================
    # 板块 9：COCJIBAN（极板）检测 —— 摆正配准 + PatchCore
    # ================================================================
    def _build_cocjiban_panel(self, host):
        panel = ttk.Frame(host)
        nb = ttk.Notebook(panel)
        nb.pack(fill="both", expand=True)
        self._build_cocjiban_tab_register(nb)
        self._build_cocjiban_tab_train(nb)
        self._build_cocjiban_tab_infer(nb)
        return panel

    # ---------- COCJIBAN 标签页1：配准参数 ----------
    def _build_cocjiban_tab_register(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="配准参数")

        self.coc_ref_img = _row(f, "参考图", 0, browse=self._browse_file)
        ttk.Button(f, text="加载（分别摆正）", command=self._coc_load_ref).grid(row=0, column=3, padx=4, pady=3)

        # 左右两个画布：左 = 上长矩形、右 = 下长矩形，各画 1 个芯片框
        cvs = ttk.Frame(f)
        cvs.grid(row=1, column=0, columnspan=4, sticky="nsew", padx=8, pady=(4, 2))
        cvs.columnconfigure(0, weight=1)
        cvs.columnconfigure(1, weight=1)
        cvs.rowconfigure(0, weight=1)

        left = ttk.Frame(cvs)
        left.grid(row=0, column=0, sticky="nsew", padx=(0, 4))
        left.rowconfigure(1, weight=1)
        ttk.Label(left, text="上长矩形 → 画上芯片框（detect_area1）", foreground="#4dd7ff").pack(anchor="w")
        ttk.Button(left, text="撤回", command=lambda: self.coc_canvas_top._on_undo()).pack(anchor="w")
        self.coc_canvas_top = AnCanvas(left, "boxes", self._coc_editor_changed, lambda: True,
                                       width=480, height=340)
        self.coc_canvas_top.view = "COCJIBAN-上"
        self.coc_canvas_top.pack(fill="both", expand=True)

        right = ttk.Frame(cvs)
        right.grid(row=0, column=1, sticky="nsew", padx=(4, 0))
        right.rowconfigure(1, weight=1)
        ttk.Label(right, text="下长矩形 → 画下芯片框（detect_area2）", foreground="#4dd7ff").pack(anchor="w")
        ttk.Button(right, text="撤回", command=lambda: self.coc_canvas_bottom._on_undo()).pack(anchor="w")
        self.coc_canvas_bottom = AnCanvas(right, "boxes", self._coc_editor_changed, lambda: True,
                                          width=480, height=340)
        self.coc_canvas_bottom.view = "COCJIBAN-下"
        self.coc_canvas_bottom.pack(fill="both", expand=True)

        f.rowconfigure(1, weight=1)
        f.columnconfigure(0, weight=1)

        tip = ttk.Label(f, text="两个窗口已按各自长边分别摆正（上下长矩形不平行，故不能整体摆正）。"
                                 "左窗画上芯片框、右窗画下芯片框，框尽量贴合金色芯片边缘、排除绿色外接带。",
                        foreground="#888")
        tip.grid(row=2, column=0, columnspan=4, sticky="w", padx=8, pady=(2, 2))

        self.coc_crop_src = _row(f, "原图目录（含 OK/NG）", 3, browse=self._browse_dir)
        self.coc_crop_out = _row(f, "输出目录（自动分 OK/NG）", 4, browse=self._browse_dir)

        btns = ttk.Frame(f)
        btns.grid(row=5, column=0, columnspan=4, pady=6)
        ttk.Button(btns, text="保存配准参数",
                   command=lambda: self._run_async(self._coc_save_register, self._log_writer(self.coc_log))).pack(side="left")
        ttk.Button(btns, text="开始批量配准裁剪",
                   command=lambda: self._run_async(self._coc_do_crop, self._log_writer(self.coc_log))).pack(side="left", padx=8)

        self.coc_log = self._make_log_area(f, 6, expand=False, height=4)

    def _coc_log(self, msg):
        self._log_writer(self.coc_log)(msg)

    def _coc_editor_changed(self):
        n_top = len(self.coc_canvas_top.items)
        n_bottom = len(self.coc_canvas_bottom.items)
        self._coc_log("已画框：上 %d 个、下 %d 个（各需 1 个）" % (n_top, n_bottom))

    def _coc_load_ref(self):
        p = self.coc_ref_img.get().strip()
        if not p:
            messagebox.showwarning("提示", "先选择参考图路径")
            return
        try:
            img = imread_u(p)
            if img is None:
                raise RuntimeError("读图失败")
        except Exception as e:
            messagebox.showerror("错误", str(e))
            return
        rects = detect_rects(img)
        if len(rects) < 2:
            messagebox.showerror("错误", "参考图找不到两个长矩形（金板），摆正失败")
            return
        for canvas, rect in ((self.coc_canvas_top, rects[0]), (self.coc_canvas_bottom, rects[1])):
            crop, center = rectify_rect(img, rect, MARGIN)
            canvas.reset(image=crop, items=[])
        self._coc_log("已分别摆正：上矩形 %.2f°、下矩形 %.2f°，请左右各画 1 个芯片框"
                      % (rects[0][2], rects[1][2]))

    def _coc_save_register(self, log):
        ref_img = self.coc_ref_img.get().strip()
        if not ref_img:
            log("先选择并加载参考图")
            return
        boxes = []
        for canvas, name in ((self.coc_canvas_top, "上"), (self.coc_canvas_bottom, "下")):
            if len(canvas.items) != 1:
                log("%s窗口需画 1 个框（当前 %d 个）" % (name, len(canvas.items)))
                return
            boxes.append([int(v) for v in canvas.items[0]["box"]])
        reg = {
            "reference_image": ref_img,
            "boxes": boxes,
            "search": 100,
            "score_th": 0.55,
            "margin": MARGIN,
        }
        try:
            cr = CocjibanRegister(reg)
        except Exception as e:
            log("配准参数无效：%s" % repr(e))
            return
        self.config["cocjiban"]["register"] = reg
        self._save_config()
        log("已保存配准参数：上/下各 1 框，摆正 %.2f°/%.2f°，尺寸 %s / %s"
            % (cr.thetas[0], cr.thetas[1],
               "x".join(str(v) for v in cr.sizes[0]),
               "x".join(str(v) for v in cr.sizes[1])))

    def _coc_do_crop(self, log):
        reg = self.config["cocjiban"].get("register") or {}
        if not (reg.get("reference_image") and reg.get("boxes")):
            log("先保存配准参数")
            return
        src = self.coc_crop_src.get().strip()
        out = self.coc_crop_out.get().strip()
        if not (src and out):
            log("请填全：批量配准裁剪、输出文件夹")
            return
        try:
            r = CocjibanRegister(reg)
        except Exception as e:
            log("配准参数无效：%s" % repr(e))
            return
        batch_crop_cocjiban(r, src, out, log=log)

    # ---------- COCJIBAN 标签页2：模型训练（复用 GELIQI 引擎） ----------
    def _build_cocjiban_tab_train(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="模型训练")

        ttk.Label(f, text="提示：数据集文件夹放配准裁剪出的芯片块单图（OK/、NG/ 两个子目录）；引擎与 GELIQI 共享（PatchCore resnet18 layer2/3，832×232，OK 全量、阈值自动标定）。",
                  foreground="#888").grid(row=0, column=0, columnspan=3, sticky="w", padx=8, pady=(2, 8))

        self.coc_tr_data = _row(f, "数据集文件夹", 1, browse=self._browse_dir)
        self.coc_tr_name = _row(f, "模型名", 2)
        self.coc_tr_out = _row(f, "输出位置", 3, browse=self._browse_dir)

        prog = ttk.Frame(f)
        prog.grid(row=4, column=0, columnspan=3, sticky="we", padx=8, pady=(2, 4))
        self.coc_tr_progress = ttk.Progressbar(prog, mode="indeterminate")
        self.coc_tr_progress.pack(side="left", fill="x", expand=True)
        self.coc_tr_status = ttk.Label(prog, text="", foreground="#4dd7ff")
        self.coc_tr_status.pack(side="left", padx=8)

        self.coc_tr_log = self._make_log_area(f, 5)
        self.coc_tr_log.tag_configure("done", foreground="#2ecc71", font=("", 10, "bold"))
        self._coc_train_stop = None

        def go(log):
            data = self.coc_tr_data.get().strip()
            name = self.coc_tr_name.get().strip()
            out = self.coc_tr_out.get().strip()
            if not (data and name and out):
                log("请填全：数据集文件夹、模型名、输出位置")
                return
            model_dir = os.path.join(out, name)
            stop_event = threading.Event()
            self._coc_train_stop = stop_event

            def _start():
                self.coc_tr_progress.start(12)
                self.coc_tr_status.configure(text="训练中…")
            self.root.after(0, _start)
            try:
                train_cocjiban(data, model_dir, self.config["cocjiban"], log=log, stop_event=stop_event)
                self._coc_log_done("训练完成！")
                log("模型目录：%s" % model_dir)

                def _done():
                    self.coc_tr_progress.stop()
                    self.coc_tr_status.configure(text="完成")
                self.root.after(0, _done)
            except StoppedError:
                log("训练已停止")

                def _stop():
                    self.coc_tr_progress.stop()
                    self.coc_tr_status.configure(text="已停止")
                self.root.after(0, _stop)
            except Exception:
                def _fail():
                    self.coc_tr_progress.stop()
                    self.coc_tr_status.configure(text="失败")
                self.root.after(0, _fail)
                raise
            finally:
                self._coc_train_stop = None

        def stop():
            if self._coc_train_stop is not None:
                self._coc_train_stop.set()

        btns = ttk.Frame(f)
        btns.grid(row=6, column=0, columnspan=3, pady=6)
        ttk.Button(btns, text="开始训练", command=lambda: self._run_async(go, self._log_writer(self.coc_tr_log))).pack(side="left")
        ttk.Button(btns, text="停止", command=stop).pack(side="left", padx=8)

    def _coc_log_done(self, msg):
        def _apply():
            self.coc_tr_log.configure(state="normal")
            self.coc_tr_log.insert("end", msg + "\n", "done")
            self.coc_tr_log.see("end")
            self.coc_tr_log.configure(state="disabled")
        self.root.after(0, _apply)

    # ---------- COCJIBAN 标签页3：检测推理（原图 + 摆正配准裁剪 + 复用 GELIQI 引擎） ----------
    def _build_cocjiban_tab_infer(self, nb):
        f = ttk.Frame(nb, padding=6)
        nb.add(f, text="检测推理")

        self.coc_if_paths = []
        self._coc_results = []
        self._coc_single_idx = 0

        self.coc_if_model = _row(f, "模型目录", 0, browse=self._browse_dir)
        self.coc_if_out = _row(f, "输出目录", 1, browse=self._browse_dir)

        row = ttk.Frame(f)
        row.grid(row=2, column=0, columnspan=3, sticky="we", padx=8, pady=3)
        ttk.Label(row, text="输入原图").pack(side="left")
        self.coc_if_add_btn = ttk.Button(row, text="选择图片", command=self._coc_add_images)
        self.coc_if_add_btn.pack(side="left", padx=4)
        ttk.Button(row, text="清空", command=self._coc_clear_images).pack(side="left")
        self.coc_if_count = ttk.Label(row, text="(0 张)", foreground="#4dd7ff")
        self.coc_if_count.pack(side="left", padx=8)
        ttk.Separator(row, orient="vertical").pack(side="left", fill="y", padx=12)
        ttk.Label(row, text="模式").pack(side="left", padx=(0, 4))
        self.coc_if_mode = tk.StringVar(value="single")
        ttk.Radiobutton(row, text="单张推理", variable=self.coc_if_mode, value="single",
                        command=self._coc_switch_view).pack(side="left", padx=4)
        ttk.Radiobutton(row, text="批量推理", variable=self.coc_if_mode, value="batch",
                        command=self._coc_switch_view).pack(side="left", padx=4)

        self.coc_if_log = self._make_log_area(f, 3, expand=False, height=6)

        self.coc_if_view = ttk.Frame(f)
        self.coc_if_view.grid(row=4, column=0, columnspan=3, sticky="nsew", padx=8, pady=(4, 8))
        f.rowconfigure(4, weight=1)
        f.columnconfigure(1, weight=1)
        self._coc_build_views()
        self._coc_switch_view()

        ttk.Button(f, text="开始推理", command=lambda: self._run_async(self._coc_do_infer, self._log_writer(self.coc_if_log))).grid(
            row=5, column=0, columnspan=3, pady=6)

    def _coc_build_views(self):
        self.coc_single_view = ttk.Frame(self.coc_if_view)
        nav = ttk.Frame(self.coc_single_view)
        nav.grid(row=0, column=0, columnspan=2, sticky="we", pady=(0, 4))
        ttk.Button(nav, text="◀", width=3, command=lambda: self._coc_nav(-1)).pack(side="left")
        ttk.Button(nav, text="▶", width=3, command=lambda: self._coc_nav(1)).pack(side="left", padx=4)
        self.coc_single_nav = ttk.Label(nav, text="无结果", foreground="#4dd7ff")
        self.coc_single_nav.pack(side="left", padx=8)
        ttk.Label(self.coc_single_view, text="摆正图叠加", anchor="center").grid(row=1, column=0)
        ttk.Label(self.coc_single_view, text="2 芯片块", anchor="center").grid(row=1, column=1)
        self.coc_single_canvas_left = tk.Canvas(self.coc_single_view, bg="#151515", highlightthickness=0)
        self.coc_single_canvas_right = tk.Canvas(self.coc_single_view, bg="#151515", highlightthickness=0)
        self.coc_single_canvas_left.grid(row=2, column=0, sticky="nsew", padx=(0, 2), pady=(4, 0))
        self.coc_single_canvas_right.grid(row=2, column=1, sticky="nsew", padx=(2, 0), pady=(4, 0))
        self.coc_single_view.rowconfigure(2, weight=1)
        self.coc_single_view.columnconfigure(0, weight=1)
        self.coc_single_view.columnconfigure(1, weight=1)
        self.coc_single_canvas_left.bind("<Configure>", self._coc_on_resize)
        self.coc_single_canvas_right.bind("<Configure>", self._coc_on_resize)

        self.coc_batch_view = ttk.Frame(self.coc_if_view)
        cols = ("idx", "file", "score", "verdict")
        self.coc_batch_tree = ttk.Treeview(self.coc_batch_view, columns=cols, show="headings", selectmode="browse")
        self.coc_batch_tree.heading("idx", text="#")
        self.coc_batch_tree.heading("file", text="文件名")
        self.coc_batch_tree.heading("score", text="异常分数")
        self.coc_batch_tree.heading("verdict", text="判定")
        self.coc_batch_tree.column("idx", width=40, anchor="center", stretch=False)
        self.coc_batch_tree.column("file", width=280, anchor="w")
        self.coc_batch_tree.column("score", width=100, anchor="center")
        self.coc_batch_tree.column("verdict", width=80, anchor="center")
        self.coc_batch_tree.tag_configure("ok", foreground="#2ecc71")
        self.coc_batch_tree.tag_configure("ng", foreground="#ff5252")
        sb = ttk.Scrollbar(self.coc_batch_view, orient="vertical", command=self.coc_batch_tree.yview)
        self.coc_batch_tree.configure(yscrollcommand=sb.set)
        self.coc_batch_tree.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")
        self.coc_batch_tree.bind("<Double-1>", self._coc_on_batch_double)
        ttk.Label(self.coc_batch_view, text="双击某行 -> 跳到「单张推理」看可视化", foreground="#888").pack(side="bottom", anchor="w", pady=(4, 0))

    def _coc_switch_view(self):
        if self.coc_if_mode.get() == "batch":
            self.coc_single_view.pack_forget()
            self.coc_batch_view.pack(fill="both", expand=True)
            self.coc_if_add_btn.configure(text="选择文件夹", command=self._coc_add_folder)
        else:
            self.coc_batch_view.pack_forget()
            self.coc_single_view.pack(fill="both", expand=True)
            self.coc_if_add_btn.configure(text="选择图片", command=self._coc_add_images)

    def _coc_add_images(self):
        ps = filedialog.askopenfilenames(filetypes=[("图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff"), ("所有文件", "*.*")])
        for p in ps:
            if p not in self.coc_if_paths:
                self.coc_if_paths.append(p)
        self.coc_if_count.configure(text="(%d 张)" % len(self.coc_if_paths))

    def _coc_add_folder(self):
        d = filedialog.askdirectory(title="选择要批量推理的原图文件夹")
        if not d:
            return
        exts = ("*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff",
                "*.BMP", "*.PNG", "*.JPG", "*.JPEG", "*.TIF", "*.TIFF")
        added = 0
        for ext in exts:
            for p in glob.glob(os.path.join(d, ext)):
                if p not in self.coc_if_paths:
                    self.coc_if_paths.append(p)
                    added += 1
        self.coc_if_count.configure(text="(%d 张)" % len(self.coc_if_paths))
        if added == 0:
            messagebox.showinfo("提示", "该文件夹下没有图片")

    def _coc_clear_images(self):
        self.coc_if_paths.clear()
        self.coc_if_count.configure(text="(0 张)")
        self._coc_results = []
        self._coc_single_idx = 0
        self._coc_update_batch()
        self._coc_update_single()

    def _coc_do_infer(self, log):
        model_dir = self.coc_if_model.get().strip()
        out = self.coc_if_out.get().strip()
        paths = list(self.coc_if_paths)
        if not (model_dir and out and paths):
            log("请填全：模型目录、输出目录、输入原图")
            return
        log("加载模型...")
        m = GeliqiModel(model_dir, log=log, module_key="cocjiban")
        log("阈值：%.4f（已内化）；配准参数已随模型内嵌" % m.threshold)
        results, skipped = infer_cocjiban(paths, m, out, log=log)

        def _apply():
            self._coc_results = results
            self._coc_single_idx = 0
            self._coc_update_batch()
            self._coc_update_single()
        self.root.after(0, _apply)

    def _coc_update_batch(self):
        self.coc_batch_tree.delete(*self.coc_batch_tree.get_children())
        for i, r in enumerate(self._coc_results):
            tag = "ng" if r["verdict"] == "NG" else "ok"
            self.coc_batch_tree.insert("", "end", iid=str(i), tags=(tag,), values=(
                i + 1, r["file"], "%.4f" % r["score"], r["verdict"]))

    def _coc_update_single(self):
        if not self._coc_results:
            self.coc_single_nav.configure(text="无结果")
            self._clear_canvas(self.coc_single_canvas_left)
            self._clear_canvas(self.coc_single_canvas_right)
            return
        self._coc_single_idx = max(0, min(self._coc_single_idx, len(self._coc_results) - 1))
        r = self._coc_results[self._coc_single_idx]
        self.coc_single_nav.configure(text="%d/%d  %s  score=%.4f  %s" % (
            self._coc_single_idx + 1, len(self._coc_results), r["file"], r["score"], r["verdict"]))
        self._show_image(self.coc_single_canvas_left, r["crop_path"])
        self._show_image(self.coc_single_canvas_right, r["overlay"])

    def _coc_nav(self, step):
        if not self._coc_results:
            return
        self._coc_single_idx = (self._coc_single_idx + step) % len(self._coc_results)
        self._coc_update_single()

    def _coc_on_resize(self, event):
        if self._coc_results and self._coc_single_idx < len(self._coc_results):
            r = self._coc_results[self._coc_single_idx]
            self._show_image(self.coc_single_canvas_left, r["crop_path"])
            self._show_image(self.coc_single_canvas_right, r["overlay"])

    def _coc_on_batch_double(self, event):
        item = self.coc_batch_tree.identify_row(event.y)
        if not item:
            return
        idx = int(item)
        if idx < 0 or idx >= len(self._coc_results):
            return
        self.coc_if_mode.set("single")
        self._coc_single_idx = idx
        self._coc_update_single()
        self._coc_switch_view()


def main():
    root = tk.Tk()
    App(root)
    root.mainloop()


if __name__ == "__main__":
    main()
