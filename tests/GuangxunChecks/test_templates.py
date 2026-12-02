import json
from pathlib import Path
import hashlib
import sys
import tempfile
import unittest
from unittest.mock import patch

import cv2
import numpy as np


ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "MyVision/Assets/Guangxun/studio"
sys.path[:0] = [str(ROOT / "MyVision/Assets/Guangxun"), str(SRC)]
import gx_templates as gx
from core import an_components, diff
from core.align import imwrite_u


def write_image(path, image):
    imwrite_u(str(path), image)
    return str(path)


class TemplatesTest(unittest.TestCase):
    def test_component_template_creation_and_silver_pairing(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            rng = np.random.default_rng(840)
            gray = rng.integers(40, 170, (270, 460), dtype=np.uint8)
            ref = cv2.cvtColor(gray, cv2.COLOR_GRAY2BGR)
            path = write_image(root / "主参考.png", ref)
            second = write_image(root / "独立OK.png", cv2.add(ref, np.full_like(ref, 2)))
            annotation = root / "元件.json"
            annotation.write_text(json.dumps(dict(imageWidth=460, imageHeight=270, shapes=[
                dict(label="component", shape_type="rectangle", points=[[130, 100], [190, 150]])])),
                encoding="utf-8")
            package = root / "AN2.npz"
            settings = dict(kind="components", profile="AN2", package_path=str(package))
            an_components.build_template("AN2", path, str(annotation), [second], str(package))
            self.assertEqual("OK", gx.inspect(gx.load_model(settings), settings, path)["status"])
            sidecar = package.with_suffix(".silver.npz")
            # The production dataset has no silver calibration. Exercise pairing and
            # inference using an empty inspection mask and a small clean reference crop.
            calibration = dict(version=1, template_sha256=hashlib.sha256(package.read_bytes()).hexdigest(),
                               pcb_mask=np.zeros((135, 230), np.uint8), pcb_envelope=np.zeros((135, 230), np.uint8),
                               polygons=np.empty((0, 4, 2), np.int32), limits=[], crop=[0, 0, 40, 40],
                               clean=ref[:40, :40].copy(), board_shape=list(gray.shape))
            np.savez(sidecar, **calibration)
            calibrated = gx.load_model(settings)
            self.assertEqual("OK", gx.inspect(calibrated, settings, path)["status"])
            with self.assertRaisesRegex(ValueError, "100 至 800"):
                gx.inspect(calibrated, dict(settings, silver_area=80), path)
            np.savez(sidecar, **dict(calibration, template_sha256="wrong"))
            with self.assertRaisesRegex(ValueError, "不匹配"):
                gx.load_model(settings)

    def test_real_an1_and_translated_defect(self):
        settings = dict(kind="components", profile="AN1", package_path=str(SRC / "templates/AN1_v8.npz"))
        model = gx.load_model(settings)
        self.assertEqual(274, len(model.template.boxes))
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "工件.png"
            reference = model.template.reference
            ok = gx.inspect(model, settings, write_image(path, reference))
            self.assertEqual(("OK", []), (ok["status"], ok["marks"]))
            modified = reference.copy()
            component = next(row for row in model.template.boxes if row["roi_id"] == "AN1-P0095")
            x, y, right, bottom = component["box"]
            modified[y:bottom, x:right] = (0, 255, 0)
            dx, dy = 17, 12
            image = cv2.copyMakeBorder(modified, dy, 0, dx, 0, cv2.BORDER_CONSTANT)
            ng = gx.inspect(model, settings, write_image(path, image))
            self.assertEqual("NG", ng["status"])
            mark = next(m for m in ng["marks"] if component["roi_id"] in m["label"])
            np.testing.assert_allclose(mark["points"][0], [x+dx, y+dy], atol=2.0)
            with self.assertRaisesRegex(ValueError, "AN2"):
                gx.load_model(dict(settings, profile="AN2"))

    def test_diff_build_and_inspect(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ref_path = root / "参考.png"
            sample_path = root / "待测.png"
            annotation = root / "检测区.json"
            roi = [[125, 75], [454, 75], [454, 328], [252, 328], [125, 251]]
            annotation.write_text(json.dumps(dict(shapes=[dict(label="detect", points=roi)])), encoding="utf-8")
            rng = np.random.default_rng(356)
            gray = rng.integers(50, 150, size=(402, 586), dtype=np.uint8)
            gray = cv2.GaussianBlur(gray, (5, 5), 1)
            ref = cv2.cvtColor(gray, cv2.COLOR_GRAY2BGR)
            write_image(ref_path, ref)
            settings = dict(kind="diff", package_path=str(root / "模板"))
            shield = [[[30, 20], [65, 20], [65, 65], [30, 65]]]
            diff.build_template([str(ref_path)], str(ref_path), str(annotation), "detect",
                                shield, settings["package_path"], params=dict(min_area=45, open_k=3, pct=98),
                                inset=dict(left=12, top=9, bottom=7, right=5), log=lambda _: None)
            model = gx.load_model(settings)
            # Coordinates near lower left are outside the non-rectangular reference ROI.
            self.assertFalse(model.valid[-1, 0])
            self.assertTrue(model.valid[85, 145])
            self.assertFalse(model.valid[35, 35])
            base_settings = dict(settings, min_area=None, pct=None, open_k=None)
            ok = gx.inspect(model, base_settings, str(ref_path))
            self.assertEqual(("OK", []), (ok["status"], ok["marks"]))
            changed = ref.copy()
            changed[190:205, 303:325] = 255
            changed[109:130, 165:179] = 255  # shield polygon in board coordinates
            dx, dy = 18, 10
            translated = cv2.copyMakeBorder(changed, dy, 0, dx, 0, cv2.BORDER_CONSTANT)
            ng = gx.inspect(model, base_settings, write_image(sample_path, translated))
            self.assertEqual("NG", ng["status"])
            self.assertEqual(1, len(ng["marks"]))
            np.testing.assert_allclose(ng["marks"][0]["points"][0], [303+dx, 190+dy], atol=3)
            offline, _ = diff.diff_detect(model, str(sample_path), str(root))
            self.assertEqual(("NG", 1), (offline["verdict"], offline["n_defects"]))
            self.assertEqual("OK", gx.inspect(model, dict(settings, min_area=2000), str(sample_path))["status"])
            with patch.object(diff, "_match_to_ref", return_value=(None, 8, -1)) as match:
                with self.assertRaisesRegex(ValueError, "17"):
                    gx.inspect(model, dict(settings, min_inliers=17), str(sample_path))
                self.assertEqual({"min_inliers": 17}, match.call_args.kwargs)


if __name__ == "__main__":
    unittest.main()
