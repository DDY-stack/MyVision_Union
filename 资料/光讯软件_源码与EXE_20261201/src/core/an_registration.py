"""Geometric estimation and raw diagnostics; no camera acceptance thresholds."""


import cv2
import numpy as np


class GeometryUnavailable(ValueError):
    pass


def read_image(path):
    im = cv2.imdecode(np.fromfile(str(path), np.uint8), cv2.IMREAD_COLOR)
    if im is None:
        raise ValueError(f'Unreadable image: {path}')
    return im


def gray(im):
    return cv2.cvtColor(im, cv2.COLOR_BGR2GRAY)


def register(reference, observed, settings):
    """Minimum of four correspondences is mathematical, not quality calibration."""
    max_dim = settings['analysis_max_dimension']
    def small(im):
        h, w = im.shape[:2]
        scale = min(1., max_dim/max(h, w))
        dst = cv2.resize(gray(im), (round(w*scale), round(h*scale)))
        return dst, np.array([dst.shape[1]/w, dst.shape[0]/h])
    a, sa = small(reference)
    b, sb = small(observed)
    sift = cv2.SIFT_create(nfeatures=settings['feature_count'])
    ka, da = sift.detectAndCompute(a, None)
    kb, db = sift.detectAndCompute(b, None)
    if da is None or db is None:
        raise GeometryUnavailable('No usable feature descriptors')
    pairs = cv2.BFMatcher().knnMatch(db, da, k=2)
    good = [pair[0] for pair in pairs if len(pair) == 2 and pair[0].distance < settings['feature_ratio']*pair[1].distance]
    if len(good) < 4:
        raise GeometryUnavailable(f'Fewer than four distinct correspondences: {len(good)}')
    source = np.float32([kb[m.queryIdx].pt for m in good])/sb
    destination = np.float32([ka[m.trainIdx].pt for m in good])/sa
    h, w = reference.shape[:2]
    diagonal = float(np.hypot(w, h))
    error_scale = settings['ransac_error_fraction_of_diagonal']*diagonal
    cv2.setRNGSeed(7)
    H, inliers = cv2.findHomography(source, destination, cv2.USAC_MAGSAC, error_scale)
    if H is None or inliers is None or not np.isfinite(H).all() or abs(np.linalg.det(H)) < 1e-15:
        raise GeometryUnavailable('Finite non-singular homography could not be estimated')
    inside = inliers.ravel().astype(bool)
    if inside.sum() < 4:
        raise GeometryUnavailable('Fewer than four geometrically consistent correspondences')
    projected = cv2.perspectiveTransform(source.astype(np.float32).reshape(-1, 1, 2), H).reshape(-1, 2)
    errors = np.linalg.norm(projected-destination, axis=1)
    support = destination[inside].astype(np.float32)
    coverage = cv2.contourArea(cv2.convexHull(support))/(w*h)
    grid = np.floor(support/[w, h]*4).astype(int).clip(0, 3)
    occupied = len(set(map(tuple, grid)))
    corners = np.float32([[0, 0], [observed.shape[1], 0], [observed.shape[1], observed.shape[0]], [0, observed.shape[0]]])
    warped = cv2.perspectiveTransform(corners.reshape(-1, 1, 2), H).reshape(-1, 2)
    info = {'status': 'ESTIMATED_UNCALIBRATED', 'ratio_matches': len(good),
            'inliers': int(inside.sum()), 'inlier_ratio': float(inside.mean()),
            'support_hull_fraction': float(coverage), 'support_grid_cells_of_16': occupied,
            'median_error_px': float(np.median(errors[inside])),
            'median_error_fraction_diagonal': float(np.median(errors[inside])/diagonal),
            'p95_error_fraction_diagonal': float(np.quantile(errors[inside], .95)/diagonal),
            'projected_frame_is_convex': bool(cv2.isContourConvex(warped.astype(np.float32))),
            'projected_frame_area_ratio': float(abs(cv2.contourArea(warped.astype(np.float32)))/(w*h)),
            'H_observed_to_reference': H.tolist(), 'quality_acceptance_applied': False}
    arrays = {'source_xy': source, 'reference_xy': destination, 'inlier_mask': inside,
              'reprojection_error_px': errors, 'H': H}
    return H, info, arrays
