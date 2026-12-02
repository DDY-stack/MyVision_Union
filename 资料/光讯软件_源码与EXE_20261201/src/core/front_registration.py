"""Image-to-reference similarity transform for the two long front-side camera views."""
import cv2
import numpy as np


def _analysis_image(image, scale):
    h, w = image.shape[:2]
    size = (max(1, round(w * scale)), max(1, round(h * scale)))
    gray = cv2.cvtColor(cv2.resize(image, size, interpolation=cv2.INTER_AREA), cv2.COLOR_BGR2GRAY)
    return gray, np.diag([size[0] / w, size[1] / h, 1.0])


def register_front(reference, observed):
    h, w = reference.shape[:2]
    oh, ow = observed.shape[:2]
    if abs((ow / oh) / (w / h) - 1) > .12:
        raise ValueError("正面图长宽比与当前模板不符，请检查视图或拍摄范围")
    # Bring the two frames to the same width while retaining their aspect ratios.
    width = min(2160, w, ow)
    ref, ref_scale = _analysis_image(reference, width / w)
    obs, obs_scale = _analysis_image(observed, width / ow)
    rh, rw = ref.shape
    tw, th = max(16, round(rw * .10)), max(16, round(rh * .40))
    rx, ry = round(rw * .08), round(rh * .22)
    source, target = [], []
    for y in np.linspace(0, rh - th, 3).astype(int):
        for x in np.linspace(0, rw - tw, 10).astype(int):
            patch = ref[y:y+th, x:x+tw]
            if patch.size == 0 or patch.std() < 8:
                continue
            sx, sy = max(0, x-rx), max(0, y-ry)
            search = obs[sy:y+th+ry, sx:x+tw+rx]
            if search.shape[0] < patch.shape[0] or search.shape[1] < patch.shape[1]:
                continue
            scores = cv2.matchTemplate(search, patch, cv2.TM_CCOEFF_NORMED)
            _, best, _, (px, py) = cv2.minMaxLoc(scores)
            if best < .58:
                continue
            # A competing peak one component away is common on view 2.
            radius = max(3, min(tw, th)//12)
            scores[max(0, py-radius):py+radius+1, max(0, px-radius):px+radius+1] = -1
            if best - scores.max() < .035:
                continue
            target.append((x+tw/2, y+th/2))
            source.append((sx+px+tw/2, sy+py+th/2))
    if len(source) < 6:
        raise ValueError(f"正面图可区分的局部匹配过少（{len(source)}）")
    source, target = np.asarray(source, np.float64), np.asarray(target, np.float64)
    tol = max(2.0, rw * .0025)
    affine, mask = cv2.estimateAffinePartial2D(source, target, method=cv2.RANSAC,
                                              ransacReprojThreshold=tol, maxIters=2000)
    if affine is None or mask is None or not np.isfinite(affine).all():
        raise ValueError("正面图无法估计平移、旋转和尺度")
    matched = mask.ravel().astype(bool)
    used = target[matched]
    # Require distributed support: a repeated run in the middle cannot set the pose.
    thirds = np.minimum((used[:, 0]*3/rw).astype(int), 2)
    scale = np.hypot(*affine[0, :2])
    if (len(used) < 6 or matched.mean() < .55 or
            np.min(np.bincount(thirds, minlength=3)) < 1 or np.ptp(used[:, 0]) < .64*rw
            or not .94 <= scale <= 1.06 or abs(np.arctan2(affine[1, 0], affine[0, 0])) > .10):
        raise ValueError(f"正面图配准不可靠（左中右一致匹配 {len(used)}/{len(source)}）")
    matrix = np.linalg.inv(ref_scale) @ np.vstack((affine, [0, 0, 1])) @ obs_scale
    residual = source[matched] @ affine[:, :2].T + affine[:, 2] - used
    errors = np.linalg.norm(residual / np.diag(ref_scale)[:2], axis=1)
    return matrix, dict(status="ESTIMATED", method="distributed_patch_similarity",
                        matches=len(source), inliers=len(used),
                        inliers_left_center_right=np.bincount(thirds, minlength=3).tolist(),
                        median_error_px=float(np.median(errors)), p95_error_px=float(np.quantile(errors,.95)),
                        H_observed_to_reference=matrix.tolist())
