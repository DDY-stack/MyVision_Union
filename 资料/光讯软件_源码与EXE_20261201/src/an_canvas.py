"""双画布共用原有 Labeler 的坐标换算、缩放和平移。"""
from PIL import Image, ImageTk

from core.labeler import Labeler


class AnCanvas(Labeler):
    def __init__(self, parent, role, changed, enabled, width=300, height=260):
        self.role = role
        self.changed = changed
        self.enabled = enabled
        self.items = []
        self.history = []
        self.selected = None
        self.pending = None
        self.gesture = None
        self.next_id = 1
        self.view = "AN1"
        self.full_image = None
        super().__init__(parent, width=width, height=height)
        self.canvas.bind("<Escape>", lambda _: self.cancel())
        self.canvas.bind("<Delete>", self.delete_selected)

    def reset(self, image=None, items=()):
        self.items = list(items)
        self.history.clear()
        self.selected = self.pending = self.gesture = None
        self.next_id = (1 + max((int(r["roi_id"].split("-P")[1]) for r in items), default=0)
                        if self.role == "boxes" else 1)
        self.full_image = None
        self._photo = None
        if image is None:
            self._img_cv = self._img_rgb = self._disp_rgb = None
            self.canvas.delete("all")
        else:
            self.load_image_array(image)
            self.full_image = Image.fromarray(self._img_rgb)
            self._render()

    def _render(self):
        if self.full_image is None:
            return
        # 只渲染可见窗口，放大时直接取原图像素。
        cw, ch = max(1, self._canvas_w), max(1, self._canvas_h)
        self._scale = self._fit_scale * self._zoom
        s = self._scale / self._disp_factor
        w, h = self.full_image.size
        self._offset_x = (cw - w*s)/2 + self._pan_x
        self._offset_y = (ch - h*s)/2 + self._pan_y
        x, y = -self._offset_x/s, -self._offset_y/s
        tile = self.full_image.transform((cw, ch), Image.Transform.EXTENT,
                                         (x, y, x+cw/s, y+ch/s), Image.Resampling.BILINEAR,
                                         fillcolor="#202020")
        self._photo = ImageTk.PhotoImage(tile)
        self.canvas.delete("all")
        self.canvas.create_image(0, 0, anchor="nw", image=self._photo)
        self.overlays()

    def fit(self):
        self._zoom = 1
        self._pan_x = self._pan_y = 0
        self._render()

    def cancel(self):
        self.pending = self.gesture = None
        self.overlays()

    def _on_undo(self, _=None):
        if not self.enabled():
            return
        if self.pending or self.gesture:
            self.cancel()
        elif self.history:
            self.items = self.history.pop()
            self.selected = None
            self.changed()
            self.overlays()
        elif self.role == "marks" and self.items:
            self.items.pop()
            self.changed()
            self.overlays()
        return "break"

    def delete_selected(self, _=None):
        if self.enabled() and self.role == "boxes" and self.selected is not None:
            self.history.append(self.items.copy())
            self.items.pop(self.selected)
            self.selected = None
            self.cancel()
            self.changed()

    def _on_press(self, e):
        self.canvas.focus_set()
        if not self.has_image() or not self.enabled():
            return
        point = self._to_img(e.x, e.y)
        if max(abs(a-b) for a, b in zip(self._to_canvas(*point), (e.x, e.y))) > 2:
            return
        if self.role == "marks":
            if len(self.items) < 4:
                self.history.append(self.items.copy())
                self.items.append(list(point))
                self.changed()
            self.overlays()
            return
        if e.state & 1:  # Shift 选框，拖动时平移或调整靠近的角。
            self.cancel()
            self._cursor_xy = (e.x, e.y)
            x, y = point
            self.selected = None
            tolerance = 6*self._disp_factor/self._scale
            for i in reversed(range(len(self.items))):
                a, b, c, d = self.items[i]["box"]
                if a-tolerance <= x <= c+tolerance and b-tolerance <= y <= d+tolerance:
                    self.selected = i
                    near_x = min((a, c), key=lambda v: abs(v-x))
                    near_y = min((b, d), key=lambda v: abs(v-y))
                    corner = abs(near_x-x)<=tolerance and abs(near_y-y)<=tolerance
                    opposite = (c if near_x==a else a, d if near_y==b else b)
                    self.gesture = ("resize" if corner else "move", point, opposite)
                    break
            self.overlays()
        elif self.pending:
            self.finish(self.pending, point)
        else:
            self.selected = None
            self.pending = point
            self.gesture = ("draw", point, (e.x, e.y))
            self._cursor_xy = (e.x, e.y)
            self.overlays()

    def finish(self, first, last):
        x, r = sorted((first[0], last[0]))
        y, b = sorted((first[1], last[1]))
        if min(r-x, b-y) < 4:
            self.gesture = None
            return
        self.history.append(self.items.copy())
        self.items.append(dict(roi_id=f"{self.view}-P{self.next_id:04d}", box=[x,y,r,b]))
        self.next_id += 1
        self.selected = len(self.items)-1
        self.cancel()
        self.changed()

    def _on_motion(self, e):
        self._cursor_xy = (e.x, e.y)
        if self.pending or self.gesture:
            self.overlays()

    def edited_box(self, point):
        mode, start, opposite = self.gesture
        x, y, r, b = self.items[self.selected]["box"]
        if mode == "move":
            h, w = self.get_image().shape[:2]
            dx = max(-x, min(w-r, point[0]-start[0]))
            dy = max(-y, min(h-b, point[1]-start[1]))
            return [x+dx, y+dy, r+dx, b+dy]
        ax, bx = sorted((point[0], opposite[0]))
        ay, by = sorted((point[1], opposite[1]))
        return [ax, ay, bx, by]

    def _on_release(self, e):
        if not self.gesture or not self.enabled():
            return
        mode, start, extra = self.gesture
        point = self._to_img(e.x,e.y)
        if mode == "draw":
            if max(abs(e.x-extra[0]), abs(e.y-extra[1])) >= 4:
                self.finish(start, point)
        elif start != point:
            box = self.edited_box(point)
            if min(box[2]-box[0], box[3]-box[1]) >= 4:
                self.history.append(self.items.copy())
                self.items[self.selected] = dict(self.items[self.selected], box=box)
                self.changed()
        self.gesture = None
        self.overlays()

    def overlays(self):
        self.canvas.delete("overlay")
        def rect(box, color):
            self.canvas.create_rectangle(*self._to_canvas(*box[:2]), *self._to_canvas(*box[2:]),
                                         outline=color, width=2, tags="overlay")
        if self.role == "marks":
            pts = [self._to_canvas(*p) for p in self.items]
            if len(pts) > 1:
                self.canvas.create_line(*(pts + ([pts[0]] if len(pts)==4 else [])),
                                        fill="#50d7ff", tags="overlay")
            for i, (x,y) in enumerate(pts, 1):
                self.canvas.create_oval(x-4,y-4,x+4,y+4, fill="#50d7ff", tags="overlay")
                self.canvas.create_text(x+10,y-10,text=str(i), fill="white", tags="overlay")
        else:
            for i, item in enumerate(self.items):
                box = item["box"]
                if i == self.selected and self.gesture and self.gesture[0] != "draw" and self._cursor_xy:
                    box = self.edited_box(self._to_img(*self._cursor_xy))
                rect(box, "#ffcf60" if i==self.selected else "#38dc89")
                if i == self.selected:
                    x,y = self._to_canvas(*box[:2])
                    self.canvas.create_text(x,y, text=item["roi_id"], anchor="sw",
                                            fill="#ffcf60", tags="overlay")
            if self.pending and self._cursor_xy:
                rect([*self.pending, *self._to_img(*self._cursor_xy)], "#63ceff")

