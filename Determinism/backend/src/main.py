"""FastAPI backend: exposes the A* planner of Emergency Control."""

from __future__ import annotations

from typing import Any

from fastapi import FastAPI
from fastapi.middleware.cors import CORSMiddleware

if __package__:
    from .simulator import load_scenario
    from .solver import solve_agent
else:
    from simulator import load_scenario
    from solver import solve_agent

app = FastAPI(title="Emergency Control API", version="1.0.0")

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)


@app.get("/api/health")
def health() -> dict[str, str]:
    return {"status": "ok"}


@app.get("/api/scenario")
def get_scenario() -> dict[str, Any]:
    return load_scenario()


@app.post("/api/solve")
def solve(scenario: dict[str, Any]) -> dict[str, Any]:
    """Plan the received scenario, or the default one when the body is empty."""
    data = scenario if scenario else load_scenario()
    return solve_agent(data)
