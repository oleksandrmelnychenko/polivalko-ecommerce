from bisect import bisect_left
from math import fsum


def _recent_mean(series, index):
    total = 0.0
    count = 0
    for v in series[index - 4 : index]:
        if v is not None:
            total += v
            count += 1
    return (total / count) if count >= 3 else None


def prepare_lag_samples(series, lag):
    """Precompute valid (index, x, z, y) tuples once per series & lag for O(log N) fold slicing."""
    indices = []
    samples = []
    for i in range(max(4, lag), len(series)):
        y = series[i]
        if y is None:
            continue
        lagged = series[i - lag]
        if lagged is None:
            continue
        x = _recent_mean(series, i)
        if x is not None:
            indices.append(i)
            samples.append((x, lagged, y))
    return indices, samples


def lag_regression(history, horizon, lag, *, nonnegative=False, precomputed=None):
    """Fit ridge regression on the recent level and a lagged observation."""
    n = len(history)
    if precomputed is not None:
        indices, all_samples = precomputed
        samples = all_samples[: bisect_left(indices, n)]
    else:
        _, samples = prepare_lag_samples(history, lag)
    count = len(samples)
    if count < 12:
        return None
    inv = 1.0 / count
    x0 = fsum(s[0] for s in samples) * inv
    z0 = fsum(s[1] for s in samples) * inv
    y0 = fsum(s[2] for s in samples) * inv
    # Penalize standardized coefficients by 10% of the feature sum of squares.
    xx_raw = 0.0
    zz_raw = 0.0
    xz = 0.0
    xy = 0.0
    zy = 0.0
    for sx, sz, sy in samples:
        dx = sx - x0
        dz = sz - z0
        dy = sy - y0
        xx_raw += dx * dx
        zz_raw += dz * dz
        xz += dx * dz
        xy += dx * dy
        zy += dz * dy
    xx = 1.1 * xx_raw
    zz = 1.1 * zz_raw
    determinant = xx * zz - xz * xz
    if determinant > 0:
        recent_weight = (zz * xy - xz * zy) / determinant
        season_weight = (xx * zy - xz * xy) / determinant
    else:
        recent_weight = xy / xx if xx else 0
        season_weight = zy / zz if zz else 0
    path = list(history)
    for _ in range(horizon):
        idx = len(path)
        lagged = path[idx - lag]
        if lagged is None:
            return None
        x = _recent_mean(path, idx)
        if x is None:
            return None
        estimate = y0 + recent_weight * (x - x0) + season_weight * (lagged - z0)
        path.append(max(0, estimate) if nonnegative else estimate)
    return path[-horizon:]
