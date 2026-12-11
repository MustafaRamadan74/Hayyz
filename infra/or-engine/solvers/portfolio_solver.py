"""Multi-Objective Mixed-Integer Linear Programming (MILP) Land Portfolio Optimizer."""

from __future__ import annotations

import time
from typing import Any, Dict, List, Optional, Tuple
import numpy as np
from ortools.linear_solver import pywraplp

from .spatial_constraints import (
    compute_anti_cannibalization_pairs,
    compute_mclp_coverage,
)


def _create_solver() -> Tuple[pywraplp.Solver, str]:
    for engine_name in ("HIGHS", "SCIP", "CBC"):
        solver = pywraplp.Solver.CreateSolver(engine_name)
        if solver is not None:
            return solver, engine_name
    raise RuntimeError("No MILP solver backend (HIGHS/SCIP/CBC) available in OR-Tools.")


def solve_portfolio(payload: Dict[str, Any]) -> Dict[str, Any]:
    started = time.perf_counter()

    parcels: List[Dict[str, Any]] = payload.get("parcels", [])
    clusters: List[Dict[str, Any]] = payload.get("clusters", [])
    district_caps_raw: Dict[str, float] = payload.get("district_max_release_area", {})

    w_risk = float(payload.get("w_risk", 0.40))
    w_release = float(payload.get("w_release", 0.35))
    w_service = float(payload.get("w_service", 0.25))
    w_sum = w_risk + w_release + w_service
    if w_sum <= 0:
        w_risk, w_release, w_service = 0.40, 0.35, 0.25
    else:
        w_risk, w_release, w_service = w_risk / w_sum, w_release / w_sum, w_service / w_sum

    k_track = max(0, int(payload.get("max_tracking_capacity", 10)))
    anti_cannib_dist = float(payload.get("anti_cannibalization_dist", 100.0))
    service_radius_m = float(payload.get("service_radius_m", 800.0))
    min_service_coverage_ratio = float(payload.get("min_service_coverage_ratio", 0.0))
    time_limit_ms = int(payload.get("time_limit_ms", 4200))
    deadline = started + time_limit_ms / 1000

    n = len(parcels)
    m = len(clusters)
    if n == 0:
        return {
            "status": "EMPTY",
            "solverBackend": "HIGHS",
            "solveTimeMs": 0,
            "optimalityGap": 0.0,
            "weights": {"w_risk": w_risk, "w_release": w_release, "w_service": w_service},
            "relaxedConstraints": [],
            "assignments": [],
            "coveredClusters": [],
            "summary": {
                "trackedCount": 0,
                "releasedCount": 0,
                "serviceCount": 0,
                "holdCount": 0,
                "totalValueAtRiskAddressed": 0.0,
                "totalReleaseValue": 0.0,
                "totalReleasedAreaSqM": 0.0,
                "populationCovered": 0,
                "clustersCoveredCount": 0,
                "clustersTotalCount": m,
                "antiCannibalizationConflictsPrevented": 0,
            },
        }

    parcel_centroids = np.array(
        [[float(p.get("centroidX", 0.0)), float(p.get("centroidY", 0.0))] for p in parcels],
        dtype=float,
    )
    cluster_centroids = (
        np.array(
            [[float(c.get("centroidX", 0.0)), float(c.get("centroidY", 0.0))] for c in clusters],
            dtype=float,
        )
        if m > 0
        else np.zeros((0, 2), dtype=float)
    )

    eligible_track = np.array(
        [
            float(p.get("healthScore", 100)) < 75
            or float(p.get("valueAtRisk", 0.0)) > 0
            for p in parcels
        ],
        dtype=bool,
    )
    eligible_release = np.array(
        [
            p.get("category") == "untransacted"
            and float(p.get("healthScore", 0)) >= 70
            and int(p.get("violationStatus", 0)) == 0
            for p in parcels
        ],
        dtype=bool,
    )
    eligible_service = np.array(
        [
            p.get("category") in ("untransacted", "utility")
            and int(p.get("violationStatus", 0)) == 0
            for p in parcels
        ],
        dtype=bool,
    )

    # Normalize component contributions so objective weights stay proportional and scale-invariant
    val_risk = np.array([max(0.0, float(p.get("valueAtRisk", 0.0))) for p in parcels], dtype=float)
    val_release = np.array([max(0.0, float(p.get("releaseValue", 0.0))) for p in parcels], dtype=float)
    # Unmeasured clusters still count as potential locations, but add no people to the reported total.
    pop_r = np.array([max(1.0, float(c.get("population", 0))) for c in clusters], dtype=float)

    scale_risk = max(1.0, float(np.sum(val_risk[eligible_track]))) if np.any(eligible_track) else 1.0
    scale_release = max(1.0, float(np.sum(val_release[eligible_release]))) if np.any(eligible_release) else 1.0
    scale_service = max(1.0, float(np.sum(pop_r))) if m > 0 else 1.0

    def run_attempt(
        cap_multiplier: float,
        dist_override: float,
        cov_ratio_override: float,
    ) -> Tuple[Optional[Dict[str, Any]], int, List[Tuple[int, int, float]], Dict[int, List[int]], Dict[int, List[Tuple[int, float]]]]:
        solver, backend = _create_solver()

        a_track = [solver.IntVar(0, 1 if eligible_track[i] else 0, f"t_{i}") for i in range(n)]
        a_release = [solver.IntVar(0, 1 if eligible_release[i] else 0, f"r_{i}") for i in range(n)]
        a_service = [solver.IntVar(0, 1 if eligible_service[i] else 0, f"s_{i}") for i in range(n)]
        z_var = [solver.IntVar(0, 1, f"z_{r}") for r in range(m)]

        # Constraint 1: Mutual exclusivity / Non-duplication per parcel
        for i in range(n):
            solver.Add(a_track[i] + a_release[i] + a_service[i] <= 1, f"non_dup_{i}")

        # Constraint 2: Inspection team capacity
        solver.Add(solver.Sum(a_track) <= k_track, "track_cap")

        # Constraint 3: Spatial Anti-Cannibalization in EPSG:22992 metres
        cannib_pairs, cannib_neighbors = compute_anti_cannibalization_pairs(
            parcel_centroids, eligible_release, dist_override
        )
        for i, j, _dist in cannib_pairs:
            solver.Add(a_release[i] + a_release[j] <= 1, f"cannib_{i}_{j}")

        # Constraint 4: District Utility & Urban Balance (MaxArea per district)
        districts: Dict[str, List[int]] = {}
        for i, p in enumerate(parcels):
            d_name = str(p.get("district") or "غير محدد")
            districts.setdefault(d_name, []).append(i)

        for d_name, idxs in districts.items():
            # Default cap uses 65% of total district parcel area with a 2,500 m² floor,
            # or user override scaled by relaxation multiplier
            raw_total_d = sum(float(parcels[i].get("areaSqM", 0.0)) for i in idxs)
            base_cap = district_caps_raw.get(d_name, max(2500.0, raw_total_d * 0.65))
            cap = float(base_cap) * cap_multiplier
            if cap >= 0:
                solver.Add(
                    solver.Sum(float(parcels[i].get("areaSqM", 0.0)) * a_release[i] for i in idxs) <= cap,
                    f"dist_cap_{hash(d_name)}",
                )

        # Constraint 5: Mandatory Service Coverage (MCLP within 800m)
        cov_map = compute_mclp_coverage(
            parcel_centroids, eligible_service, cluster_centroids, service_radius_m
        )
        for r in range(m):
            serving_indices = [i for i, _ in cov_map[r]]
            if serving_indices:
                solver.Add(
                    z_var[r] <= solver.Sum(a_service[i] for i in serving_indices),
                    f"mclp_{r}",
                )
                for i in serving_indices:
                    solver.Add(z_var[r] >= a_service[i])
            else:
                solver.Add(z_var[r] == 0, f"mclp_empty_{r}")

        if cov_ratio_override > 0 and m:
            needed = int(np.ceil(cov_ratio_override * m))
            solver.Add(
                solver.Sum(z_var) >= needed,
                "min_cluster_coverage",
            )

        # Objective Function (1000-point scaled normalized linear utility for crisp sensitivity to weights)
        obj = solver.Objective()
        for i in range(n):
            c_track = 1000.0 * w_risk * (val_risk[i] / scale_risk)
            c_rel = 1000.0 * w_release * (val_release[i] / scale_release)
            # Favor the smallest set of sites for equal coverage and economic utility.
            c_srv = 0.01 * w_service / n
            if c_track > 0:
                obj.SetCoefficient(a_track[i], c_track)
            if c_rel > 0:
                obj.SetCoefficient(a_release[i], c_rel)
            if c_srv > 0:
                obj.SetCoefficient(a_service[i], -c_srv)

        for r in range(m):
            c_z = 1000.0 * w_service * (pop_r[r] / scale_service)
            if c_z > 0:
                obj.SetCoefficient(z_var[r], c_z)

        obj.SetMaximization()
        remaining_ms = int((deadline - time.perf_counter()) * 1000)
        if remaining_ms <= 0:
            return None, pywraplp.Solver.NOT_SOLVED, cannib_pairs, cannib_neighbors, cov_map
        solver.SetTimeLimit(remaining_ms)
        status_code = solver.Solve()

        if status_code not in (pywraplp.Solver.OPTIMAL, pywraplp.Solver.FEASIBLE):
            return None, status_code, cannib_pairs, cannib_neighbors, cov_map

        best_bound = solver.BestObjectiveBound() if hasattr(solver, "BestObjectiveBound") else obj.Value()
        obj_val = obj.Value()
        gap = 0.0
        if status_code == pywraplp.Solver.FEASIBLE and abs(obj_val) > 1e-6:
            gap = round(abs(best_bound - obj_val) / max(1e-6, abs(obj_val)) * 100.0, 3)

        assignments: List[Dict[str, Any]] = []
        tracked_count = released_count = service_count = hold_count = 0
        risk_addressed = release_val_total = released_area = 0.0

        chosen_releases = {i for i in range(n) if a_release[i].solution_value() > 0.5}
        chosen_services = {i for i in range(n) if a_service[i].solution_value() > 0.5}

        for i, p in enumerate(parcels):
            t_val = a_track[i].solution_value() > 0.5
            r_val = a_release[i].solution_value() > 0.5
            s_val = a_service[i].solution_value() > 0.5

            if t_val:
                action = "track"
                tracked_count += 1
                risk_addressed += float(val_risk[i])
                why_en = (
                    f"Selected for priority engineering follow-up: Health Score {p.get('healthScore')}/100 "
                    f"({p.get('colorBand')}), Value-at-Risk {val_risk[i]:.1f}, within team capacity cap K={k_track}."
                )
                why_ar = (
                    f"أولوية متابعة هندسية وإجرائية: مؤشر الصحة {p.get('healthScore')}/100 "
                    f"({p.get('colorBand')})، قيمة المخاطر {val_risk[i]:.1f}، ضمن سقف قدرة اللجان ({k_track})."
                )
            elif r_val:
                action = "release"
                released_count += 1
                release_val_total += float(val_release[i])
                released_area += float(p.get("areaSqM", 0.0))
                suppressed = [
                    parcels[j].get("parcelNumber")
                    for j in cannib_neighbors.get(i, [])
                    if j not in chosen_releases
                ]
                supp_note_en = (
                    f" Enforced >= {dist_override:.0f}m separation vs excluded neighbor(s): {', '.join(suppressed[:3])}."
                    if suppressed
                    else f" Clear of all release conflicts within {dist_override:.0f}m."
                )
                supp_note_ar = (
                    f" مع فرض التباعد المكاني (>= {dist_override:.0f}م) عن الجيران: {', '.join(suppressed[:3])}."
                    if suppressed
                    else f" خالية من التآكل المكاني ضمن نطاق {dist_override:.0f}م."
                )
                why_en = (
                    f"Recommended for investment release: Ready inventory score {p.get('healthScore')}/100, "
                    f"release priority score {val_release[i]:.1f}, within the modeled district release area cap.{supp_note_en}"
                )
                why_ar = (
                    f"مرشحة للطرح الاستثماري: جاهزية {p.get('healthScore')}/100، "
                    f"مؤشر أولوية الطرح {val_release[i]:.1f} وضمن الحد المحسوب لمساحة الطرح في الحي.{supp_note_ar}"
                )
            elif s_val:
                action = "service"
                service_count += 1
                covered_names = [
                    clusters[r].get("name", f"Cluster-{r}")
                    for r in range(m)
                    if z_var[r].solution_value() > 0.5 and any(pi == i for pi, _ in cov_map[r])
                ]
                why_en = (
                    f"Allocated to public service (radius {service_radius_m:g} m): "
                    f"{', '.join(covered_names) if covered_names else 'no residential cluster in range'}."
                )
                why_ar = (
                    f"مخصصة لخدمة عامة (نطاق {service_radius_m:g} م): "
                    f"{'، '.join(covered_names) if covered_names else 'لا يوجد تجمع سكني ضمن النطاق'}."
                )
            else:
                action = "hold"
                hold_count += 1
                if eligible_release[i]:
                    blocked_by = [
                        parcels[j].get("parcelNumber")
                        for j in cannib_neighbors.get(i, [])
                        if j in chosen_releases
                    ]
                    if blocked_by:
                        why_en = f"Held by Spatial Anti-Cannibalization (<{dist_override:.0f}m to released {blocked_by[0]})."
                        why_ar = f"تم الإبقاء مؤقتاً لمنع التآكل المكاني (<{dist_override:.0f}م من القطعة المطروحة {blocked_by[0]})."
                    else:
                        why_en = "Held due to the district release area cap or lower marginal utility rank."
                        why_ar = "مؤجلة للالتزام بسعة مرافق الحي أو لانخفاض الأولوية الحدية."
                elif eligible_track[i]:
                    why_en = f"Held: Team capacity cap K={k_track} filled by higher Value-at-Risk parcels."
                    why_ar = f"مؤجلة: اكتمال سقف لجان المتابعة ({k_track}) بقطع أعلى خطورة."
                else:
                    why_en = "Stable & compliant — no intervention needed."
                    why_ar = "قطعة مستقرة ومنتظمة — لا تتطلب تدخلاً حالياً."

            assignments.append(
                {
                    "featureId": p.get("featureId"),
                    "parcelNumber": p.get("parcelNumber"),
                    "district": p.get("district"),
                    "category": p.get("category"),
                    "healthScore": p.get("healthScore"),
                    "colorBand": p.get("colorBand"),
                    "areaSqM": p.get("areaSqM"),
                    "valueAtRisk": round(float(val_risk[i]), 2),
                    "releaseValue": round(float(val_release[i]), 2),
                    "action": action,
                    "whySelectedEn": why_en,
                    "whySelectedAr": why_ar,
                }
            )

        covered_clusters = []
        pop_covered = 0
        clusters_covered_count = 0
        for r, c in enumerate(clusters):
            is_cov = z_var[r].solution_value() > 0.5
            serving_parcels = [
                parcels[pi].get("parcelNumber")
                for pi, _ in cov_map[r]
                if pi in chosen_services
            ]
            pop = int(c.get("population", 0))
            if is_cov:
                pop_covered += pop
                clusters_covered_count += 1
            covered_clusters.append(
                {
                    "clusterId": c.get("clusterId"),
                    "name": c.get("name"),
                    "population": pop,
                    "covered": is_cov,
                    "servingParcels": serving_parcels,
                }
            )

        res = {
            "status": "OPTIMAL" if status_code == pywraplp.Solver.OPTIMAL else "FEASIBLE",
            "solverBackend": backend,
            "objectiveValue": round(float(obj_val), 3),
            "optimalityGap": gap,
            "weights": {
                "w_risk": round(w_risk, 4),
                "w_release": round(w_release, 4),
                "w_service": round(w_service, 4),
            },
            "assignments": assignments,
            "coveredClusters": covered_clusters,
            "summary": {
                "trackedCount": tracked_count,
                "releasedCount": released_count,
                "serviceCount": service_count,
                "holdCount": hold_count,
                "totalValueAtRiskAddressed": round(risk_addressed, 2),
                "totalReleaseValue": round(release_val_total, 2),
                "totalReleasedAreaSqM": round(released_area, 2),
                "totalReleasedAreaFeddan": round(released_area / 4200.8335, 4),
                "populationCovered": pop_covered,
                "clustersCoveredCount": clusters_covered_count,
                "clustersTotalCount": m,
                "antiCannibalizationConflictsPrevented": len(cannib_pairs),
                "usedAntiCannibalizationDistM": dist_override,
                "usedCapacityMultiplier": cap_multiplier,
            },
        }
        return res, status_code, cannib_pairs, cannib_neighbors, cov_map

    # Primary strict optimization solve; on INFEASIBLE progressively relax soft constraints
    relaxation_schedule = [
        (1.0, anti_cannib_dist, min_service_coverage_ratio, []),
        (1.5, anti_cannib_dist, min_service_coverage_ratio, ["district_utility_cap_x1.5"]),
        (2.5, anti_cannib_dist * 0.7, max(0.0, min_service_coverage_ratio * 0.5), ["district_utility_cap_x2.5", "anti_cannibalization_0.7x", "service_coverage_relaxed"]),
        (10.0, 0.0, 0.0, ["district_utility_cap_x10", "anti_cannibalization_relaxed", "service_coverage_softened"]),
    ]

    final_result: Optional[Dict[str, Any]] = None
    applied_relaxations: List[str] = []
    last_status = pywraplp.Solver.NOT_SOLVED

    for cap_mult, dist_m, cov_r, relaxed_labels in relaxation_schedule:
        res, last_status, _, _, _ = run_attempt(cap_mult, dist_m, cov_r)
        if res is not None:
            final_result = res
            applied_relaxations = relaxed_labels
            if relaxed_labels and final_result["status"] == "OPTIMAL":
                final_result["status"] = "OPTIMAL_WITH_RELAXATION"
            break
        if last_status != pywraplp.Solver.INFEASIBLE:
            break

    elapsed_ms = int(round((time.perf_counter() - started) * 1000))
    if final_result is None:
        status = {
            pywraplp.Solver.INFEASIBLE: "INFEASIBLE",
            pywraplp.Solver.NOT_SOLVED: "TIME_LIMIT",
        }.get(last_status, "SOLVER_ERROR")
        return {
            "status": status,
            "solverBackend": "HIGHS",
            "solveTimeMs": elapsed_ms,
            "optimalityGap": 100.0,
            "weights": {"w_risk": w_risk, "w_release": w_release, "w_service": w_service},
            "relaxedConstraints": [],
            "assignments": [],
            "coveredClusters": [],
            "summary": {
                "trackedCount": 0,
                "releasedCount": 0,
                "serviceCount": 0,
                "holdCount": n,
                "totalValueAtRiskAddressed": 0.0,
                "totalReleaseValue": 0.0,
                "totalReleasedAreaSqM": 0.0,
                "totalReleasedAreaFeddan": 0.0,
                "populationCovered": 0,
                "clustersCoveredCount": 0,
                "clustersTotalCount": m,
                "antiCannibalizationConflictsPrevented": 0,
            },
        }

    final_result["solveTimeMs"] = elapsed_ms
    final_result["relaxedConstraints"] = applied_relaxations
    return final_result


if __name__ == "__main__":
    import json
    import os
    import sys

    # Keep native solver logs off the JSON response channel.
    output_fd = os.dup(sys.stdout.fileno())
    os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
    with os.fdopen(output_fd, "w", encoding="utf-8") as output:
        json.dump(solve_portfolio(json.load(sys.stdin)), output)
