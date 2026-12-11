"""Isolated FastAPI Optimization Service powered by Google OR-Tools."""

from __future__ import annotations

import json
from os import environ
from subprocess import DEVNULL, PIPE, SubprocessError, run
import sys
from threading import BoundedSemaphore
from typing import Any, Dict, List
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field

app = FastAPI(title="ACUD Advanced OR-Tools Engine", version="1.0.0")
solve_slot = BoundedSemaphore(1)


class ParcelCandidate(BaseModel):
    featureId: str
    parcelNumber: str
    district: str = "غير محدد"
    category: str = "transacted"
    healthScore: int = Field(default=50, ge=0, le=100)
    colorBand: str = "Yellow"
    licenseStatus: int = 0
    violationStatus: int = 0
    areaSqM: float = 0.0
    centroidX: float = 0.0
    centroidY: float = 0.0
    valueAtRisk: float = 0.0
    releaseValue: float = 0.0


class ClusterDemand(BaseModel):
    clusterId: str
    name: str
    centroidX: float
    centroidY: float
    population: int = Field(default=0, ge=0)


class OptimizeRequest(BaseModel):
    parcels: List[ParcelCandidate]
    clusters: List[ClusterDemand] = Field(default_factory=list)
    district_max_release_area: Dict[str, float] = Field(default_factory=dict)
    w_risk: float = Field(default=0.40, ge=0.0, le=1.0)
    w_release: float = Field(default=0.35, ge=0.0, le=1.0)
    w_service: float = Field(default=0.25, ge=0.0, le=1.0)
    max_tracking_capacity: int = Field(default=10, ge=0, le=5000)
    anti_cannibalization_dist: float = Field(default=100.0, ge=0.0, le=50000.0)
    service_radius_m: float = Field(default=800.0, ge=10.0, le=50000.0)
    min_service_coverage_ratio: float = Field(default=0.0, ge=0.0, le=1.0)
    time_limit_ms: int = Field(default=4200, ge=100, le=20000)


@app.get("/health")
def health() -> Dict[str, Any]:
    return {"status": "ok", "engine": "ortools-milp"}


@app.post("/solve")
def solve(request: OptimizeRequest) -> Dict[str, Any]:
    if environ.get("ACUD_OR_ISOLATE_SOLVES") != "1":
        from solvers.portfolio_solver import solve_portfolio

        return solve_portfolio(request.model_dump())

    if not solve_slot.acquire(blocking=False):
        raise HTTPException(status_code=503, detail="The optimization worker is busy.")
    try:
        result = run(
            [sys.executable, "-m", "solvers.portfolio_solver"],
            input=request.model_dump_json().encode("utf-8"),
            stdout=PIPE,
            stderr=DEVNULL,
            timeout=request.time_limit_ms / 1000 + 10,
            check=True,
        )
        return json.loads(result.stdout)
    except (OSError, SubprocessError, ValueError) as error:
        raise HTTPException(status_code=503, detail="The optimization worker did not complete.") from error
    finally:
        solve_slot.release()
