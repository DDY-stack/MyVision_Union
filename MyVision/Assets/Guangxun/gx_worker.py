"""MyVision's line-oriented inference worker and offline recipe editor entry point."""
import json
import os
from pathlib import Path
import sys

STUDIO = Path(__file__).resolve().parent / "studio"
sys.path.insert(0, str(STUDIO))


def package_revision(path):
    # Replacing an export at the same path must invalidate the loaded model.
    if path.is_file():
        files = [path]
        silver = path.with_suffix(".silver.npz")
        if silver.is_file():
            files.append(silver)
    else:
        entries = ("config.json", "threshold.json", "padim.pt", "patchcore.pt", "template.png",
                   "align_ref.png", "board_mask.png", "shield_mask.png", "params.json", "build_meta.json")
        files = [path / name for name in entries if (path / name).is_file()]
        files.extend(sorted(f for f in (path / "reference").glob("*") if f.is_file()))
    return tuple((str(f), s.st_size, s.st_mtime_ns) for f in files for s in [f.stat()])


def serve():
    # Reserve the original pipe for JSON, even if a native library writes to stdout.
    response = os.fdopen(os.dup(sys.stdout.fileno()), "w", encoding="utf-8")
    os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
    sys.stdout = sys.stderr
    key = model = None
    for line in sys.stdin:
        try:
            request = json.loads(line)
            settings = request["settings"]
            kind = settings["kind"]
            if kind in ("padim", "patchcore"):
                import gx_anomaly as backend
            elif kind in ("diff", "components"):
                import gx_templates as backend
            else:
                raise ValueError("未知视觉工具")
            path = Path(settings["package_path"])
            if not path.exists():
                raise FileNotFoundError(f"模型或模板包不存在：{path}")
            new_key = (kind, settings["profile"], str(path), package_revision(path))
            if key != new_key:
                key = model = None
                model = backend.load_model(settings)
                if new_key[-1] != package_revision(path):
                    model = None
                    raise RuntimeError("模型包正在更新，请等待保存完成后重新检测")
                key = new_key
            if request["op"] == "load":
                result = {"status": "OK", "message": "模型已载入", "marks": []}
            elif request["op"] == "inspect":
                result = backend.inspect(model, settings, request["image"])
            else:
                raise ValueError("未知请求")
            reply = {"result": result}
            payload = json.dumps(reply, ensure_ascii=False, allow_nan=False)
        except Exception as exc:
            payload = json.dumps({"error": f"{type(exc).__name__}: {exc}"}, ensure_ascii=False)
        response.write(payload + "\n")
        response.flush()


def open_studio(profile):
    import copy
    import tkinter as tk
    import app
    from core.an_components import VIEWS

    module = "bmdianqiyuanjian" if profile in VIEWS else profile
    config_dir = Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "MyVision" / "Guangxun"
    config_dir.mkdir(parents=True, exist_ok=True)
    # Each recipe editor keeps its own last selection outside the application directory.
    app.CONFIG_PATH = str(config_dir / (profile + ".json"))
    cfg = app.load_config(app.CONFIG_PATH) if Path(app.CONFIG_PATH).is_file() else copy.deepcopy(app.DEFAULT_CONFIG)
    cfg["active_module"] = module
    if profile in VIEWS:
        cfg[module]["view"] = profile
    app.save_config(cfg, app.CONFIG_PATH)
    root = tk.Tk()
    app.App(root)
    root.mainloop()


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--studio":
        try:
            open_studio(sys.argv[2])
        except Exception as exc:
            import ctypes
            ctypes.windll.user32.MessageBoxW(None, str(exc), "光讯配方工作台", 0x10)
            raise
    else:
        serve()
