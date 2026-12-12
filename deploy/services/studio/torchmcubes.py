# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""What TripoSR asks of torchmcubes (a CUDA extension built from source), done by scikit-image."""
import numpy as np
import torch
from skimage.measure import marching_cubes as _cubes


def marching_cubes(level, threshold: float):
    points, faces, _, _ = _cubes(level.detach().float().cpu().numpy(), threshold)
    # Its points come in (z, y, x): the caller turns them round.
    return torch.from_numpy(points[:, [2, 1, 0]].copy()).float(), torch.from_numpy(np.ascontiguousarray(faces)).long()
