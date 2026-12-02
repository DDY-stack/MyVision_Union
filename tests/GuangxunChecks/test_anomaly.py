"""Offline compatibility check using small fitted anomalib models and synthetic fixtures."""
import json
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path

import cv2
import numpy as np
import torch
from anomalib.data import PredictDataset
from anomalib.engine import Engine
from anomalib.models import Padim, Patchcore
from anomalib.post_processing import PostProcessor

ASSET = Path(__file__).resolve().parents[2] / "MyVision/Assets/Guangxun"
sys.path[:0] = [str(ASSET), str(ASSET / "studio")]

from core.align import imwrite_u
from core.train import _build_preprocessor
import gx_anomaly as gx


class AnomalyChecks(unittest.TestCase):
    def test_incomplete_subregions_fail_before_scoring(self):
        image = np.zeros((128, 128, 3), np.uint8)
        pd = gx.PDRegister.__new__(gx.PDRegister)
        pd.roi_size = 16
        pd.boxes = [[10, 10, 20, 20]] * 3 + [[121, 20, 125, 24]]
        model = gx.AnomalyModel("patchcore", "pd", None, "cpu", 0.5, pd)
        with patch.object(pd, "align", return_value=(0, 0, 1.0)), patch.object(gx, "_predict") as predict:
            with self.assertRaisesRegex(ValueError, "子区 4 超出输入图像边界"):
                gx._inspect_regions(model, image, {}, .5)
            predict.assert_not_called()

        chip = gx._ChipRegister.__new__(gx._ChipRegister)
        chip.search = 0
        chip.score_th = 2  # Force the normal fixed-offset fallback for the synthetic flat image.
        chip.sizes = [(10, 10)] * 2
        chip.tpls = [np.zeros((10, 10), np.float32)] * 2
        model = gx.AnomalyModel("patchcore", "cocjiban", None, "cpu", 0.5, chip)
        lower = (62, 105, 0, 35, 95, 50, 20)
        for rect, margin, offset, error in [
            ((60, 65, 0, 35, 55, 50, 20), 1, (24, 0), "摆正裁图边界"),
            ((3, 32, 45, 0, 22, 25, 20), 30, (0, 0), "输入图像边界"),
        ]:
            chip.margin = margin
            chip.offsets = [offset, (0, 0)]
            with self.subTest(error=error), patch("core.cocjiban_register.detect_rects", return_value=[rect, lower]), \
                    patch.object(gx, "_predict") as predict:
                with self.assertRaisesRegex(ValueError, "芯片 1 子区超出" + error):
                    gx._inspect_regions(model, image, {}, .5)
                predict.assert_not_called()

    def test_unrounded_subregion_score_controls_image_verdict(self):
        image = np.zeros((32, 32, 3), np.uint8)
        crops = [image] * 4
        reg = SimpleNamespace(boxes=[[2, 2, 20, 20]] * 4, roi_size=16,
                              align_and_crop=lambda _: (crops, 0, 0, 1.0))
        model = gx.AnomalyModel("patchcore", "pd", None, "cpu", 0.50003, reg)
        with patch.object(gx, "imread_u", return_value=image), patch.object(
                gx, "_predict", side_effect=[(n, None) for n in [0.2, 0.50004, 0.1, 0.3]]):
            result = gx.inspect(model, {}, "image.png")
        self.assertEqual(result["status"], "NG")
        self.assertEqual(result["score"], 0.50004)
        self.assertEqual(len(result["marks"]), 1)

    def test_configured_inlier_cutoff_reaches_matcher(self):
        board = gx.Board.__new__(gx.Board)
        board.work = 16
        board.ref_gray = np.zeros((16, 16), np.uint8)
        image = cv2.cvtColor(board.ref_gray, cv2.COLOR_GRAY2BGR)
        with patch.object(board, "_match_homography", return_value=(None, 5, 5, -1.0)) as matcher:
            with self.assertRaisesRegex(ValueError, "要求 6"):
                gx._padim_crop(board, image, 6)
            self.assertEqual(matcher.call_args.kwargs["min_inliers"], 6)
            board._homography_at_scale(board.ref_gray)
            self.assertEqual(matcher.call_args.kwargs["min_inliers"], 12)

    def test_field_packages(self):
        torch.manual_seed(47)
        torch.set_num_threads(2)
        target = [64, 64]
        image = np.random.default_rng(47).integers(0, 255, (180, 240, 3), dtype=np.uint8)
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "sample.png"
            imwrite_u(str(path), image)
            annotation = {"shapes": [{"label": "detect", "points": [[24, 22], [219, 22], [219, 154], [24, 154]]}]}
            (root / "ref.json").write_text(json.dumps(annotation))
            (root / "threshold.json").write_text('{"threshold": 0.5}')
            board = {"name": "test", "reference_image": path.name, "reference_json": "ref.json", "inset": 3}
            base = {"backbone": "resnet18", "layers": ["layer1", "layer2"], "target_size": target}
            pd_cfg = {"reference_image": path.name, "jianjie_bbox": [8, 8, 80, 32],
                      "boxes": [[40 + 45*i, 80, 50 + 45*i, 90] for i in range(4)], "roi_size": 32}
            for kind, profile in (("patchcore", "geliqi"), ("padim", "tia")):
                pre = _build_preprocessor(target)
                args = dict(backbone=base["backbone"], layers=base["layers"], pre_trained=False, pre_processor=pre)
                if kind == "padim":
                    trained = Padim(**args, n_features=4)
                    config = {"board": board, "padim": dict(base, n_features=4)}
                else:
                    trained = Patchcore(**args, coreset_sampling_ratio=0.1, num_neighbors=1)
                    pc = dict(base, coreset_sampling_ratio=0.1, num_neighbors=1)
                    config = {profile: {"patchcore": pc}, "active_module": profile}
                with torch.no_grad():
                    trained.model.train()
                    trained.model(pre.transform(torch.rand(6, 3, *target)))
                    trained.fit()
                trained.eval()
                # Populate real normalization buffers, so a raw PaDiM score cannot pass.
                trained.post_processor.image_min.fill_(0)
                trained.post_processor.image_max.fill_(12)
                trained.post_processor.pixel_min.fill_(0)
                trained.post_processor.pixel_max.fill_(12)
                torch.save(trained.state_dict(), root / (kind + ".pt"))
                (root / "config.json").write_text(json.dumps(config))
                settings = {"kind": kind, "profile": profile, "package_path": folder}
                model = gx.load_model(settings)
                result = gx.inspect(model, settings, path)
                self.assertTrue(np.isfinite(result["score"]))
                self.assertEqual(result["status"], "NG" if result["score"] >= .5 else "OK")
                override = gx.inspect(model, dict(settings, threshold=result["score"]), path)
                self.assertEqual(override["status"], "NG")
                if kind == "padim":
                    crop, quality = model.register.align(image)
                    self.assertGreaterEqual(quality["inliers"], 12)
                    refpath = root / "crop.png"
                    imwrite_u(str(refpath), crop)
                else:
                    trained.post_processor = PostProcessor(enable_normalization=False, enable_thresholding=False)
                    refpath = path
                engine = Engine(default_root_dir=folder, accelerator=model.device.replace("cuda", "gpu"),
                                devices=1, logger=False, enable_progress_bar=False)
                expected = engine.predict(model=trained, dataset=PredictDataset(refpath),
                                          return_predictions=True)[0].pred_score.item()
                np.testing.assert_allclose(result["score"], expected, rtol=1e-5, atol=1e-5)

                if kind == "padim":
                    with self.assertRaisesRegex(ValueError, "配准失败"):
                        gx.inspect(model, dict(settings, min_inliers=100000), path)
                    alternate = dict(settings, profile="guiguang_padim")
                    # Both exports store their selected board and PaDiM description at the root.
                    self.assertAlmostEqual(gx.inspect(gx.load_model(alternate), alternate, path)["score"],
                                           result["score"], places=5)
                    config["board"]["name"] = "TIA"
                    (root / "config.json").write_text(json.dumps(config))
                    with self.assertRaisesRegex(ValueError, "属于 TIA"):
                        gx.load_model(alternate)
                    continue
                for variant in ("bmjsz", "toujing", "pd", "cocjiban"):
                    reg = pd_cfg
                    submitted_image = path
                    if variant == "cocjiban":
                        chip = np.zeros((320, 600, 3), np.uint8)
                        for y in (25, 190):
                            chip[y:y+75, 50:550] = (40, 100, 220)
                            chip[y+10:y+48, 110:240, :2] = image[:38, :130, :2]
                        submitted_image = root / "chips.png"
                        imwrite_u(str(submitted_image), chip)
                        reg = {"reference_image": submitted_image.name, "boxes": [[80, 30, 145, 60]]*2,
                               "margin": 16, "search": 8}
                    (root / "config.json").write_text(json.dumps({
                        "active_module": variant, variant: {"patchcore": pc, "register": reg}}))
                    s = dict(settings, profile=variant, threshold=-1.0)
                    m = gx.load_model(s)
                    actual = gx.inspect(m, s, submitted_image)
                    self.assertEqual(actual["status"], "NG")
                    if variant in ("pd", "cocjiban"):
                        self.assertEqual(len(actual["marks"]), 4 if variant == "pd" else 2)
                        for mark in actual["marks"]:
                            self.assertEqual(np.asarray(mark["points"]).shape, (4, 2))
                        if variant == "pd":
                            np.testing.assert_allclose(actual["marks"][0]["points"][0], [29, 69], atol=1)
                            m.register.boxes.pop()
                            with self.assertRaisesRegex(ValueError, "4 个子区"):
                                gx.inspect(m, s, submitted_image)
                        else:
                            # Two independent rectified views; the second mark is back in the lower image.
                            np.testing.assert_allclose(np.asarray(actual["marks"][1]["points"]) -
                                                       np.asarray(actual["marks"][0]["points"]),
                                                       np.tile([0, 165], (4, 1)), atol=1)
                        blank = root / "blank.png"
                        imwrite_u(str(blank), np.zeros_like(image))
                        with self.assertRaisesRegex(ValueError, "配准失败"):
                            gx.inspect(m, s, blank)


if __name__ == "__main__":
    unittest.main()
