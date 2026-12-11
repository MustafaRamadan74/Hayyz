"""EPSG:22992 Euclidean distance & spatial constraint builders for ACUD MILP solver."""

from __future__ import annotations

from typing import Dict, List, Tuple
import numpy as np


def compute_anti_cannibalization_pairs(
    centroids: np.ndarray,
    eligible_release_mask: np.ndarray,
    min_distance_m: float,
) -> Tuple[List[Tuple[int, int, float]], Dict[int, List[int]]]:
    """Return unordered (i, j, dist_m) pairs closer than min_distance_m in EPSG:22992 metres."""
    n = centroids.shape[0]
    if n < 2 or min_distance_m <= 0:
        return [], {i: [] for i in range(n)}

    pairs: List[Tuple[int, int, float]] = []
    neighbors: Dict[int, List[int]] = {i: [] for i in range(n)}

    eligible = np.flatnonzero(eligible_release_mask)
    for position, index in enumerate(eligible):
        remaining = eligible[position + 1:]
        delta = centroids[remaining] - centroids[index]
        distances = np.hypot(delta[:, 0], delta[:, 1])
        for match in np.flatnonzero(distances < min_distance_m):
            i, j = int(index), int(remaining[match])
            pairs.append((i, j, round(float(distances[match]), 2)))
            neighbors[i].append(j)
            neighbors[j].append(i)

    return pairs, neighbors


def compute_mclp_coverage(
    parcel_centroids: np.ndarray,
    eligible_service_mask: np.ndarray,
    cluster_centroids: np.ndarray,
    service_radius_m: float = 800.0,
) -> Dict[int, List[Tuple[int, float]]]:
    """Map each residential cluster index r -> list of (parcel_index i, distance_m) within radius."""
    m = cluster_centroids.shape[0]
    coverage: Dict[int, List[Tuple[int, float]]] = {r: [] for r in range(m)}
    if m == 0 or parcel_centroids.shape[0] == 0:
        return coverage

    eligible = np.flatnonzero(eligible_service_mask)
    sites = parcel_centroids[eligible]
    for r in range(m):
        delta = sites - cluster_centroids[r]
        distances = np.hypot(delta[:, 0], delta[:, 1])
        coverage[r] = [(int(eligible[i]), round(float(distances[i]), 2))
                       for i in np.flatnonzero(distances <= service_radius_m)]
        coverage[r].sort(key=lambda pair: pair[1])
    return coverage
