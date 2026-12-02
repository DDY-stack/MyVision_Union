"""AN 元件检测板块，Tk 控件只在主线程更新。"""
import hashlib
import json
import os
import queue
import tempfile
import threading
from datetime import datetime
from pathlib import Path
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

import cv2
import numpy as np
from PIL import Image, ImageTk

from an_canvas import AnCanvas
from core.an_components import (BOARD_FORMAT, FRONT_VIEWS, STATUS, TYPES, VIEWS, Template, board_frame,
                                build_template, check_named_view, load_layout, save_result)
from core.an_registration import read_image
from core.an_silver import DEFAULT_AREA, MAX_AREA, MIN_AREA, SilverProfile, edge_call, profile_path

BASE = Path(__file__).resolve().parent
BUILTIN = BASE / "templates" / "AN1_v8.npz"
IMAGES = [("工件图片", "*.bmp *.png *.jpg *.jpeg *.tif *.tiff")]


class AnPanel(ttk.Frame):
    def __init__(self, host, config, save_config):
        super().__init__(host, padding=8)
        self.config_data = config
        self.save_config = save_config
        self.view = tk.StringVar(value=config["view"])
        self.template_file = tk.StringVar()
        self.reference = tk.StringVar()
        self.annotation = tk.StringVar()
        self.ok_label = tk.StringVar()
        self.input_label = tk.StringVar()
        self.output_dir = tk.StringVar(value=config.get("output_dir", ""))
        self.status = tk.StringVar()
        self.events = queue.Queue()
        self.busy = False
        self.controls = []
        self.tasks = {}
        self.run_dir = None
        self.silver = None
        self.silver_error = ""
        self.silver_window = None
        self.edge_area = tk.DoubleVar(value=DEFAULT_AREA)
        self.silver_hint = tk.StringVar()

        bar = ttk.Frame(self)
        bar.pack(fill="x", pady=(0, 6))
        ttk.Label(bar, text="检测视图").pack(side="left")
        self.selector = ttk.Combobox(bar, textvariable=self.view, values=VIEWS,
                                     width=19, state="readonly")
        self.selector.pack(side="left", padx=6)
        self.selector.bind("<<ComboboxSelected>>", lambda _: self._change_view())
        ttk.Entry(bar, textvariable=self.template_file, state="readonly").pack(side="left", fill="x", expand=True)
        self.button(bar, "选择模板", self.choose_template)
        self.button(bar, "内置 AN1", self.use_builtin)
        self.nb = ttk.Notebook(self)
        self.nb.pack(fill="both", expand=True)
        inspect = ttk.Frame(self.nb, padding=6)
        build = ttk.Frame(self.nb, padding=10)
        self.nb.add(build, text="建立模板")
        self.nb.add(inspect, text="检测与复核")
        output = ttk.Frame(inspect)
        output.pack(fill="x", pady=(0, 4))
        ttk.Label(output, text="结果保存目录").pack(side="left")
        ttk.Entry(output, textvariable=self.output_dir, state="readonly").pack(
            side="left", fill="x", expand=True, padx=6)
        self.button(output, "浏览", self.choose_output_dir)
        tools = ttk.Frame(inspect)
        tools.pack(fill="x")
        self.button(tools, "添加待测图", self.add_inputs)
        self.button(tools, "清空", self.clear_inputs)
        ttk.Label(tools, textvariable=self.input_label).pack(side="left", padx=6)
        self.button(tools, "开始检测", self.start_inspect)
        self.open_button = ttk.Button(tools, text="打开结果目录", command=self.open_results)
        self.open_button.pack(side="right")
        silver_bar = ttk.Frame(inspect)
        silver_bar.pack(fill="x", pady=(4, 0))
        ttk.Label(silver_bar, text="轻微边缘灵敏度  低").pack(side="left")
        self.silver_scale = ttk.Scale(silver_bar, from_=MAX_AREA, to=MIN_AREA, length=130,
                                      variable=self.edge_area, command=self.silver_changed)
        self.silver_scale.pack(side="left")
        ttk.Label(silver_bar, text="高").pack(side="left")
        self.try_silver = ttk.Button(silver_bar, text="调节预览", command=self.preview_silver)
        self.try_silver.pack(side="left", padx=4)
        self.save_silver = ttk.Button(silver_bar, text="保存本模板设置", command=self.store_silver)
        self.save_silver.pack(side="left")
        ttk.Label(silver_bar, textvariable=self.silver_hint).pack(side="left", padx=5)
        split = ttk.Panedwindow(inspect, orient="horizontal")
        split.pack(fill="both", expand=True, pady=6)
        left = ttk.Frame(split)
        split.add(left, weight=1)
        self.tree = ttk.Treeview(left, columns=("status",), show="tree headings", selectmode="browse")
        self.tree.heading("#0", text="工件 / 元件位置")
        self.tree.heading("status", text="判定")
        self.tree.column("#0", width=195)
        self.tree.column("status", width=100)
        scroll = ttk.Scrollbar(left, command=self.tree.yview)
        self.tree.configure(yscrollcommand=scroll.set)
        scroll.pack(side="right", fill="y")
        self.tree.pack(fill="both", expand=True)
        self.tree.bind("<<TreeviewSelect>>", self.show_selected)
        right = ttk.Frame(split)
        split.add(right, weight=2)
        self.canvas = tk.Canvas(right, width=390, height=330, background="#202427", highlightthickness=0)
        self.canvas.pack(fill="both", expand=True)
        self.canvas.bind("<Configure>", self.redraw)
        self.detail = ttk.Label(right, wraplength=410)
        self.detail.pack(anchor="w", pady=5)

        row = ttk.Frame(build)
        row.pack(fill="x", pady=3)
        self.button(row, "加载主参考 OK 图", self.pick_reference)
        ttk.Entry(row, textvariable=self.reference, state="readonly").pack(side="left", fill="x", expand=True)
        self.button(row, "导入标注", self.pick_annotation)
        row = ttk.Frame(build)
        row.pack(fill="x", pady=(3, 0))
        self.button(row, "追加已确认 OK 图", self.pick_ok)
        self.button(row, "清空 OK 图", self.clear_ok)
        ttk.Label(row, textvariable=self.ok_label).pack(side="left", padx=6)

        self.canvas_hint = ttk.Label(build)
        self.canvas_hint.pack(anchor="w", pady=(8, 2))
        work = ttk.Frame(build)
        work.pack(fill="both", expand=True)
        work.columnconfigure((0, 2), weight=1, uniform="an")
        work.rowconfigure(1, weight=1)
        self.progress = tk.StringVar()
        self.roi_count = tk.StringVar()
        self.left = AnCanvas(work, "marks", self.editor_changed, lambda: not self.busy)
        self.right = AnCanvas(work, "boxes", self.editor_changed,
                              lambda: not self.busy and self.left.items == self.applied_marks)
        self.left.grid(row=1, column=0, sticky="nsew")
        self.right.grid(row=1, column=2, sticky="nsew")
        for col, var, canvas in [(0, self.progress, self.left), (2, self.roi_count, self.right)]:
            bar = ttk.Frame(work)
            bar.grid(row=0, column=col, sticky="ew", pady=4)
            ttk.Label(bar, textvariable=var).pack(side="left")
            self.button(bar, "撤回", canvas._on_undo)
            self.button(bar, "全图", canvas.fit)
            if col == 2:
                self.button(bar, "删选中框", canvas.delete_selected)
        mid = ttk.Frame(work)
        mid.grid(row=1, column=1, padx=3)
        self.button(mid, "摆正 →", self.apply_marks)
        row = ttk.Frame(build)
        row.pack(fill="x", pady=4)
        self.button(row, "确认并保存标注", self.save_annotation)
        self.button(row, "生成并使用模板", self.start_build)
        ttk.Label(row, text="Ctrl+滚轮缩放 · 右键平移 · Ctrl+Z 撤回 · Shift+拖框或角点调整 · Esc 取消").pack(side="left")
        self.dirty = False
        ttk.Label(self, textvariable=self.status, wraplength=860).pack(fill="x", pady=(5, 0))
        self._change_view(save=False)

    def button(self, parent, title, fn):
        btn = ttk.Button(parent, text=title, command=fn)
        btn.pack(side="left", padx=3)
        self.controls.append(btn)

    def _change_view(self, save=True):
        view = self.view.get()
        if self.dirty and not self.allow_replace():
            self.view.set(self.config_data["view"])
            return
        self.config_data["view"] = view
        hint = ("正面视图自动配准。加载主参考图后直接在右图画框；如需摆正，也可在左图标四点。"
                if view in FRONT_VIEWS else
                "左图按左上、右上、右下、左下点选同一矩形布局上的固定特征。右图点两个对角或拖动绘框。")
        self.canvas_hint.configure(text=hint)
        self.template_file.set(self.config_data["templates"].get(view, ""))
        self.load_silver()
        self.reference.set("")
        self.annotation.set("")
        self.left.reset()
        self.right.reset()
        self.right.view = view
        self.applied_marks = []
        self.dirty = False
        self.update_counts()
        self.ok_paths = []
        self.ok_label.set("0 张")
        self.clear_inputs()
        self.status.set("建立模板请加载主参考 OK 图；使用已有模板可切换到「检测与复核」。")
        if save:
            self.save_config()

    def clear_inputs(self):
        self.inputs = []
        self.input_label.set("0 张")
        self.tree.delete(*self.tree.get_children())
        self.tasks.clear()
        self.preview = None
        self.canvas.delete("all")
        self.detail.configure(text="")
        self.run_dir = None
        self.open_button.state(["disabled"])

    def activate(self, path):
        value = str(path)
        self.config_data["templates"][self.view.get()] = value
        self.template_file.set(value)
        self.load_silver()
        self.save_config()

    def load_silver(self):
        self.close_silver_preview()
        self.silver = None
        self.silver_error = ""
        package = BASE / self.template_file.get()
        if package.is_file() and profile_path(package).is_file():
            try:
                self.silver = SilverProfile(package)
            except Exception as exc:
                self.silver_error = str(exc)
        level = self.config_data.get("silver_area", {}).get(self.silver.key, DEFAULT_AREA) if self.silver else DEFAULT_AREA
        self.edge_area.set(max(MIN_AREA, min(MAX_AREA, level)))
        self.silver_state()

    def silver_state(self):
        enabled = self.silver is not None and not self.busy
        for widget in (self.silver_scale, self.try_silver, self.save_silver):
            widget.state(["!disabled" if enabled else "disabled"])
        self.silver_changed()

    def silver_changed(self, _=None):
        if self.silver:
            self.silver_hint.set(f"面积门槛 {round(self.edge_area.get())} px")
        else:
            self.silver_hint.set(self.silver_error or "当前模板仅检测元件，未载入银胶标定")
        if self.silver_window is not None:
            self.draw_silver_preview()

    def store_silver(self):
        if self.silver:
            self.config_data.setdefault("silver_area", {})[self.silver.key] = round(self.edge_area.get())
            self.save_config()
            self.status.set("已保存当前模板的推理灵敏度")

    def close_silver_preview(self):
        if self.silver_window is not None:
            self.silver_window.destroy()
            self.silver_window = None
            self.silver_sample = None

    def preview_silver(self):
        if not self.silver or self.busy:
            return
        selected = self.tree.selection()
        if selected:
            item = self.tree.parent(selected[0]) or selected[0]
            path = self.inputs[int(item)-1]
        else:
            path = filedialog.askopenfilename(title="选择银胶预览图", filetypes=IMAGES)
        if not path:
            return
        self.close_silver_preview()
        package, view, profile = BASE / self.template_file.get(), self.view.get(), self.silver
        def worker():
            aligned, result = Template(package, view).inspect(path, silver=profile)
            self.events.put(("silver_preview", (path, aligned, result["silver"])))
        self.run(worker)

    def show_silver_preview(self, path, aligned, evidence):
        self.close_silver_preview()
        self.silver_sample = aligned, evidence
        window = self.silver_window = tk.Toplevel(self)
        window.title(f"银胶推理预览 · {self.display_name(path)}")
        window.protocol("WM_DELETE_WINDOW", self.close_silver_preview)
        bar = ttk.Frame(window, padding=5)
        bar.pack(fill="x")
        options = ["PCB 全板"] + [f"E{e['position']} 边缘" for e in evidence["edges"]]
        self.silver_choice = ttk.Combobox(bar, values=options, state="readonly", width=12)
        self.silver_choice.current(len(options)-1)
        self.silver_choice.pack(side="left")
        self.silver_choice.bind("<<ComboboxSelected>>", lambda _: self.draw_silver_preview())
        ttk.Label(bar, text="灵敏度  低").pack(side="left", padx=(10, 0))
        ttk.Scale(bar, from_=MAX_AREA, to=MIN_AREA, variable=self.edge_area, length=180,
                  command=self.silver_changed).pack(side="left")
        ttk.Label(bar, text="高").pack(side="left")
        ttk.Label(bar, textvariable=self.silver_hint).pack(side="left", padx=5)
        ttk.Button(bar, text="保存本模板设置", command=self.store_silver).pack(side="left")
        self.silver_pic = ttk.Label(window, anchor="center")
        self.silver_pic.pack(fill="both", expand=True)
        self.silver_caption = ttk.Label(window, padding=6)
        self.silver_caption.pack()
        self.draw_silver_preview()
        self.status.set("拖动灵敏度可预览当前图；开始检测时使用当前值")

    def draw_silver_preview(self):
        aligned, evidence = self.silver_sample
        idx = self.silver_choice.current()
        level = round(self.edge_area.get())
        if idx > 0:
            edge = evidence["edges"][idx-1]
            x, y, r, b = edge["box"]
            left, top = max(0, x-36), max(0, y-36)
            pic = aligned[top:b+36, left:r+36].copy()
            reason = edge_call(edge, level)
            cv2.rectangle(pic, (x-left, y-top), (r-left-1, b-top-1),
                          (30, 40, 230) if reason else (60, 175, 55), 2)
            if reason and not edge["issue"]:
                if edge.get("outline") and edge["area"] >= level:
                    outline = np.int32(edge["outline"]) - np.int32([left, top])
                    cv2.polylines(pic, [outline], True, (0, 210, 255), 1, cv2.LINE_AA)
                elif edge["segment"]:
                    start, end = np.int32(edge["segment"]) - np.int32([left, top])
                    cv2.line(pic, tuple(start), tuple(end), (0, 210, 255), 2, cv2.LINE_AA)
            area = edge["area"]
            caption = f"E{idx}   {'NG · '+reason if reason else 'OK'}"
            if area is not None:
                caption += f"    差异面积 {area} px"
        else:
            h, w = aligned.shape[:2]
            scale = min(740/w, 450/h)
            pic = cv2.resize(aligned, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA)
            for blob in evidence["blobs"]:
                x, y, r, b = (round(n*scale) for n in blob["box"])
                cv2.rectangle(pic, (x, y), (r, b), (30, 40, 230), 2)
            caption = f"PCB 银胶或异物候选 {len(evidence['blobs'])} 处（固定规则）"
        pil = Image.fromarray(cv2.cvtColor(pic, cv2.COLOR_BGR2RGB))
        factor = min(740/pil.width, 450/pil.height, 2)
        pil = pil.resize((round(pil.width*factor), round(pil.height*factor)), Image.Resampling.BILINEAR)
        self.silver_photo = ImageTk.PhotoImage(pil)
        self.silver_pic.configure(image=self.silver_photo)
        self.silver_caption.configure(text=caption)

    def use_builtin(self):
        if self.view.get() != "AN1":
            self.view.set("AN1")
            self._change_view(save=False)
            if self.view.get() != "AN1":
                return
        self.activate("templates/AN1_v8.npz")
        self.status.set("已选内置 AN1 模板（274 个元件）")

    def choose_template(self):
        path = filedialog.askopenfilename(filetypes=[("AN 模板", "*.npz")])
        if path:
            try:
                Template(path, self.view.get())
            except Exception as exc:
                messagebox.showerror("模板无法载入", str(exc))
                return
            self.activate(path)
            self.status.set("已选择模板")

    def pick_reference(self):
        path = filedialog.askopenfilename(filetypes=IMAGES)
        if path and self.allow_replace():
            try:
                check_named_view(path, self.view.get())
                image = read_image(path)
            except Exception as exc:
                messagebox.showerror("读图失败", str(exc))
                return
            self.reference.set(path)
            self.annotation.set("")
            self.clear_ok()
            self.applied_marks = []
            self.left.reset(image)
            front = self.view.get() in FRONT_VIEWS
            self.right.reset(image if front else None)
            self.dirty = False
            self.update_counts()
            self.status.set("请直接在右图框选元件。" if front else "请在左图点选四个固定参考点，再点击「摆正 →」。")
            for suffix in (".an.json", ".json"):
                paired = Path(path).with_suffix(suffix)
                if paired.is_file():
                    self.import_annotation(paired)
                    break

    def pick_annotation(self):
        if not self.left.has_image():
            messagebox.showinfo("导入标注", "请先加载主参考图")
            return
        path = filedialog.askopenfilename(filetypes=[("AN 或 X-AnyLabeling 标注", "*.json")])
        if path and self.allow_replace():
            self.import_annotation(path)

    def allow_replace(self):
        return not self.dirty or messagebox.askyesno("标注尚未保存", "放弃本次未保存的标注修改？")

    def update_counts(self):
        self.progress.set(f"参考点 {len(self.left.items)}/4")
        self.roi_count.set(f"元件框 {len(self.right.items)}")

    def editor_changed(self):
        self.dirty = True
        self.update_counts()
        self.status.set("参考点已修改，请点击「摆正 →」。" if self.left.items != self.applied_marks
                        else "元件标注有修改，完成后请确认并保存。")

    def import_annotation(self, path):
        image = self.left.get_image()
        try:
            marks, boxes = load_layout(path, self.view.get(), image)
            matrix, size = board_frame(marks, image.shape[1::-1])
            preview = cv2.warpPerspective(image, matrix, size) if marks else image
        except Exception as exc:
            messagebox.showerror("导入标注失败", str(exc))
            return
        self.left.reset(image, marks)
        self.right.reset(preview, boxes)
        self.applied_marks = list(marks)
        self.annotation.set(str(path))
        self.dirty = False
        self.update_counts()
        self.status.set(f"已加载 {len(boxes)} 个框（{'摆正坐标' if marks else '原图坐标'}）  {path}")

    def apply_marks(self):
        image = self.left.get_image()
        marks = self.left.items
        if image is None or len(marks) != 4:
            messagebox.showinfo("生成板坐标图", "请加载主参考图，并按顺序标满四个点")
            return
        if self.applied_marks == marks and self.right.has_image():
            return
        try:
            matrix, size = board_frame(marks, image.shape[1::-1])
            boxes = self.right.items
            if boxes:
                if not messagebox.askyesno("迁移已有元件框", f"把现有 {len(boxes)} 个框投影到新板坐标？请在右图复核投影后的外接矩形。"):
                    return
                old, _ = board_frame(self.applied_marks, image.shape[1::-1])
                transform = matrix @ np.linalg.inv(old)
                moved = []
                for item in boxes:
                    x, y, r, b = item["box"]
                    corners = np.float64([[[x,y],[r,y],[r,b],[x,b]]])
                    pts = cv2.perspectiveTransform(corners, transform)[0]
                    lo = np.maximum(0, np.floor(pts.min(0))).astype(int)
                    hi = np.minimum(size, np.ceil(pts.max(0))).astype(int)
                    if min(hi-lo) < 4:
                        raise ValueError(f"{item['roi_id']} 移出画面，请检查参考点")
                    moved.append(dict(item, box=[int(v) for v in (*lo,*hi)]))
                boxes = moved
            preview = cv2.warpPerspective(image, matrix, size)
        except Exception as exc:
            messagebox.showerror("摆正失败", str(exc))
            return
        self.applied_marks = list(marks)
        self.right.reset(preview, boxes)
        self.editor_changed()
        self.status.set("请在右侧板坐标图框选元件，完成后点击「确认并保存标注」。")

    def save_annotation(self):
        if (not self.right.items or self.left.items != self.applied_marks or self.right.pending):
            messagebox.showinfo("确认标注", "请完成摆正和矩形绘制，或按 Esc 取消未完成的框")
            return
        ref = Path(self.reference.get())
        path = filedialog.asksaveasfilename(defaultextension=".an.json", initialdir=str(ref.parent),
                                            initialfile=ref.with_suffix(".an.json").name,
                                            filetypes=[("AN 板坐标标注", "*.an.json")])
        if not path:
            return
        if not path.lower().endswith(".an.json"):
            messagebox.showinfo("保存标注", "请使用 .an.json 后缀，以区分原图标注")
            return
        h, w = self.right.get_image().shape[:2]
        shapes = [dict(label="component", description=r["roi_id"], shape_type="rectangle",
                       points=[r["box"][:2], r["box"][2:]]) for r in self.right.items]
        layout = dict(format=BOARD_FORMAT, view=self.view.get(), source=ref.name,
                      source_sha256=hashlib.sha256(self.left.get_image()).hexdigest(), marks=self.applied_marks)
        doc = dict(an_board=layout, imageWidth=w, imageHeight=h, shapes=shapes)
        tmp = None
        try:
            with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=Path(path).parent,
                                             delete=False) as out:
                tmp = Path(out.name)
                json.dump(doc, out, ensure_ascii=False, indent=2)
            tmp.replace(path)
        except OSError as exc:
            messagebox.showerror("保存失败", str(exc))
            return
        finally:
            if tmp:
                tmp.unlink(missing_ok=True)
        self.dirty = False
        self.annotation.set(path)
        self.status.set(f"已保存 {len(shapes)} 个元件框  {path}")

    def pick_ok(self):
        paths = filedialog.askopenfilenames(filetypes=IMAGES)
        if paths:
            self.ok_paths = list(dict.fromkeys([*self.ok_paths, *paths]))
            self.ok_label.set(f"{len(self.ok_paths)} 张")

    def clear_ok(self):
        self.ok_paths.clear()
        self.ok_label.set("0 张")

    def add_inputs(self):
        paths = filedialog.askopenfilenames(filetypes=IMAGES)
        for path in paths:
            if path not in self.inputs:
                self.inputs.append(path)
                self.tree.insert("", "end", iid=str(len(self.inputs)), text=self.display_name(path), values=("待检测",))
        self.input_label.set(f"{len(self.inputs)} 张")

    @staticmethod
    def display_name(path):
        p = Path(path)
        return f"{p.parent.name}/{p.name}"

    def start_build(self):
        view, ref, ann, ok = self.view.get(), self.reference.get(), self.annotation.get(), list(self.ok_paths)
        if self.dirty or self.right.pending:
            messagebox.showinfo("建立模板", "请先确认并保存当前标注")
            return
        if not (ref and ann and ok):
            messagebox.showinfo("建立模板", "请选择主参考图、矩形标注和其他 OK 图")
            return
        dest = filedialog.asksaveasfilename(defaultextension=".npz", initialfile=f"{view}_模板.npz",
                                            filetypes=[("AN 模板", "*.npz")])
        if not dest:
            return
        if Path(dest).resolve() == BUILTIN.resolve():
            messagebox.showinfo("建立模板", "请另选文件名，以保留内置研究模板")
            return

        def worker():
            build_template(view, ref, ann, ok, dest, lambda msg: self.events.put(("status", msg)))
            self.events.put(("template", dest))
        self.run(worker)

    def choose_output_dir(self):
        current = self.output_dir.get()
        initial = current if current and Path(current).is_dir() else None
        path = filedialog.askdirectory(title="选择结果保存目录", initialdir=initial, mustexist=True)
        if path:
            self.output_dir.set(path)
            self.config_data["output_dir"] = path
            self.save_config()

    def start_inspect(self):
        view, files, package = self.view.get(), list(self.inputs), self.template_file.get()
        if not (files and package):
            messagebox.showinfo("开始检测", "请选择模板并添加待测图")
            return
        if self.silver_error:
            messagebox.showerror("银胶标定无法载入", self.silver_error)
            return
        parent = self.output_dir.get()
        if not parent or not Path(parent).is_dir():
            self.status.set("请点击上方「浏览」，选择可用的结果保存目录")
            return
        self.close_silver_preview()
        silver, level = self.silver, round(self.edge_area.get())
        self.tree.delete(*self.tree.get_children())
        self.tasks.clear()
        self.preview = None
        self.canvas.delete("all")
        self.detail.configure(text="")
        self.run_dir = None
        self.open_button.state(["disabled"])
        for i, path in enumerate(files, 1):
            self.tree.insert("", "end", iid=str(i), text=self.display_name(path), values=("待检测",))

        def worker():
            template = Template(BASE / package, view)
            stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
            dest = Path(tempfile.mkdtemp(prefix=f"{view}_{stamp}_", dir=parent))
            summary = []
            self.events.put(("directory", dest))
            for i, path in enumerate(files, 1):
                self.events.put(("status", f"正在检测 {i}/{len(files)}  {self.display_name(path)}"))
                folder = dest / f"{i:03d}_{Path(path).stem}"
                try:
                    aligned, result = template.inspect(path, silver=silver, area_limit=level, binary=True)
                    save_result(folder, aligned, result)
                    summary.append(dict(image=path, status=result["status"], counts=result["counts"],
                                        result=f"{folder.name}/result.json"))
                    self.events.put(("result", (str(i), folder, result)))
                except Exception as exc:
                    summary.append(dict(image=path, status="检测失败", reason=str(exc)))
                    self.events.put(("failed", (str(i), str(exc))))
            (dest / "summary.json").write_text(json.dumps(dict(view=view, template=package, images=summary,
                                                          silver_profile=silver.key if silver else None,
                                                          silver_area_limit=level if silver else None),
                                                          ensure_ascii=False, indent=2), encoding="utf-8")
            failures = sum(s["status"] == "检测失败" for s in summary)
            self.events.put(("status", f"完成 {len(files)-failures}/{len(files)} 张，失败 {failures} 张。结果已保存至 {dest}"))
        self.run(worker)

    def run(self, fn):
        if self.busy:
            return
        self.busy = True
        self.silver_state()
        self.selector.configure(state="disabled")
        for btn in self.controls:
            btn.state(["disabled"])
        self.status.set("正在处理…")

        def worker():
            try:
                fn()
            except Exception as exc:
                self.events.put(("status", f"操作失败  {exc}"))
            finally:
                self.events.put(("done", None))
        threading.Thread(target=worker, daemon=True).start()
        self.after(80, self.poll)

    def poll(self):
        while not self.events.empty():
            event, data = self.events.get_nowait()
            if event == "status":
                self.status.set(data)
            elif event == "directory":
                self.run_dir = data
                self.open_button.state(["!disabled"])
            elif event == "template":
                self.activate(data)
                self.status.set(f"模板已生成并启用  {data}")
            elif event == "result":
                self.add_result(*data)
            elif event == "silver_preview":
                self.show_silver_preview(*data)
            elif event == "failed":
                item, error = data
                self.tree.item(item, values=("检测失败",))
                self.tasks[item] = (None, None, error)
            elif event == "done":
                self.busy = False
                self.silver_state()
                self.selector.configure(state="readonly")
                for btn in self.controls:
                    btn.state(["!disabled"])
        if self.busy:
            self.after(80, self.poll)

    def add_result(self, item, folder, result):
        counts = result["counts"]
        self.tree.item(item, values=(result["status"],), open=True)
        img = folder / "result.jpg"
        totals = f"OK {counts.get('OK_CANDIDATE', 0)}   NG {counts.get('NG_CANDIDATE', 0)}"
        self.tasks[item] = (img, None, totals)
        for row in result["rows"]:
            if row["status"] == "OK_CANDIDATE":
                continue
            label = STATUS[row["status"]]
            reason = row.get("reason") or TYPES.get(row["defect_type_candidate"], "外观偏离正常范围")
            node = self.tree.insert(item, "end", text=row["roi_id"], values=(label,))
            self.tasks[node] = (img, row["box"], f"{row['roi_id']}   {label}   {reason}")
        if not self.tree.selection():
            self.tree.selection_set(item)

    def show_selected(self, _=None):
        selected = self.tree.selection()
        if not selected:
            return
        path, box, detail = self.tasks.get(selected[0], (None, None, "待检测"))
        self.detail.configure(text=detail)
        self.preview = None
        if path:
            try:
                with Image.open(path) as im:
                    if box:
                        x, y, r, b = box
                        margin = max(36, int(max(r-x, b-y)*.55))
                        self.preview = im.crop((max(0, x-margin), max(0, y-margin),
                                                min(im.width, r+margin), min(im.height, b+margin)))
                    else:
                        im.thumbnail((1400, 1000))
                        self.preview = im.copy()
            except OSError as exc:
                self.detail.configure(text=str(exc))
        self.redraw()

    def redraw(self, _=None):
        self.canvas.delete("all")
        if self.preview is None:
            return
        w, h = self.canvas.winfo_width(), self.canvas.winfo_height()
        ratio = min(w/self.preview.width, h/self.preview.height, 3)
        size = (max(1, int(self.preview.width*ratio)), max(1, int(self.preview.height*ratio)))
        self.photo = ImageTk.PhotoImage(self.preview.resize(size, Image.Resampling.BILINEAR))
        self.canvas.create_image(w//2, h//2, image=self.photo)

    def open_results(self):
        if self.run_dir and self.run_dir.is_dir():
            os.startfile(self.run_dir)

