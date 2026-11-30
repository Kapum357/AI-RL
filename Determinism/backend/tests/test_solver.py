"""Formal verification of the A* planner against the official simulator."""

from __future__ import annotations

import copy
import itertools
import math
import sys
from collections import deque
from pathlib import Path
from typing import Any, Callable

import pytest
from fastapi.testclient import TestClient

BACKEND_DIR = Path(__file__).resolve().parents[1]
if str(BACKEND_DIR) not in sys.path:
    sys.path.insert(0, str(BACKEND_DIR))

from src import main, simulator, solver  # noqa: E402

VISUAL_OPS = {"MOVE", "PICKUP", "DROP", "INTERACT"}
INTERACT_ACTIONS = {"OPEN_DOOR", "REPAIR", "ACTIVATE", "RECHARGE"}

# Minimum cost with unrestricted DROP. Obtained with a separate search that
# shares no code with the solver.
OFFICIAL_OPTIMAL_COST = 79

Scenario = dict[str, Any]
State = dict[str, Any]
Step = dict[str, Any]


# --------------------------------------------------------------------------
# Scenario builders and helpers
# --------------------------------------------------------------------------


def make_scenario(**overrides: Any) -> Scenario:
    """Two open zones and one station in Z2 with no prerequisites (cost 6)."""
    base: Scenario = {
        "meta": {"id": "synthetic", "title": "Synthetic", "description": ""},
        "robot": {
            "start": "Z1",
            "battery_max": 100,
            "battery_start": 50,
            "cargo_capacity": 3,
        },
        "zones": [{"id": "Z1"}, {"id": "Z2"}],
        "corridors": [
            {"from": "Z1", "to": "Z2", "cost": 4, "door": None},
            {"from": "Z2", "to": "Z1", "cost": 4, "door": None},
        ],
        "doors": [],
        "keys": [],
        "tools": [],
        "materials": [],
        "panels": [],
        "stations": [
            {"id": "ST", "zone": "Z2", "state": "OFFLINE", "requires": {}}
        ],
        "chargers": [],
        "goal": {"stations_online": ["ST"]},
        "action_costs": {"pickup": 1, "drop": 1, "interact": 2, "recharge": 3},
    }
    return {**base, **overrides}


def repair_mission(
    *,
    corridors: list[dict[str, Any]],
    door_between: list[str],
    key_zone: str,
    tool_zone: str,
    material_zone: str,
    material_count: int = 1,
) -> Scenario:
    """Capacity-2 mission: one door, one panel and one station in Z3."""
    return make_scenario(
        robot={
            "start": "Z1",
            "battery_max": 100,
            "battery_start": 60,
            "cargo_capacity": 2,
        },
        zones=[{"id": "Z1"}, {"id": "Z2"}, {"id": "Z3"}],
        corridors=corridors,
        doors=[
            {
                "id": "D1",
                "color": "cyan",
                "key": "K1",
                "state": "CLOSED",
                "between": door_between,
            }
        ],
        keys=[{"id": "K1", "color": "cyan", "zone": key_zone, "weight": 1}],
        tools=[{"id": "T1", "repairs": "CIRCUIT", "zone": tool_zone, "weight": 1}],
        materials=[
            {
                "type": "CHIP",
                "zone": material_zone,
                "count": material_count,
                "weight": 1,
            }
        ],
        panels=[
            {
                "id": "P1",
                "zone": "Z3",
                "damage": "CIRCUIT",
                "requires": {"tool": "T1", "material": "CHIP"},
                "state": "DAMAGED",
            }
        ],
        stations=[
            {
                "id": "ST",
                "zone": "Z3",
                "state": "OFFLINE",
                "requires": {"panels_ok": ["P1"]},
            }
        ],
    )


def dead_key_scenario() -> Scenario:
    """K1 is dead after opening D1; only dropping it frees room in Z2."""
    return repair_mission(
        corridors=[
            {"from": "Z1", "to": "Z2", "cost": 4, "door": "D1"},
            {"from": "Z2", "to": "Z3", "cost": 4, "door": None},
        ],
        door_between=["Z1", "Z2"],
        key_zone="Z1",
        tool_zone="Z2",
        material_zone="Z2",
    )


def live_drop_scenario(material_count: int = 1) -> Scenario:
    """One-way Z1->Z2: T1 and CHIP fill the cargo before K1 can be taken."""
    return repair_mission(
        corridors=[
            {"from": "Z1", "to": "Z2", "cost": 4, "door": None},
            {"from": "Z2", "to": "Z3", "cost": 4, "door": "D1"},
        ],
        door_between=["Z2", "Z3"],
        key_zone="Z2",
        tool_zone="Z1",
        material_zone="Z1",
        material_count=material_count,
    )


def trajectory(scenario: Scenario, steps: list[Step]) -> list[State]:
    """Every state visited by a plan, replayed on the official simulator."""
    state = simulator.initial_state(scenario)
    states = [copy.deepcopy(state)]
    for step in steps:
        simulator.apply_step(scenario, state, step)
        states.append(copy.deepcopy(state))
    return states


def assert_valid_plan(scenario: Scenario, result: dict[str, Any]) -> State:
    assert set(result) == {"solution_found", "total_cost", "steps", "message"}
    assert result["solution_found"] is True
    for step in result["steps"]:
        assert step["op"] in VISUAL_OPS
        assert type(step["cost"]) is int
        if step["op"] == "INTERACT":
            assert step["action"] in INTERACT_ACTIONS
            assert ("consumes" in step) == (step["action"] == "REPAIR")

    for state in trajectory(scenario, result["steps"]):
        assert 0 <= state["battery"] <= scenario["robot"]["battery_max"]
        assert (
            simulator.payload_weight(state["payload"])
            <= scenario["robot"]["cargo_capacity"]
        )

    final = simulator.simulate(scenario, result["steps"])
    assert simulator.goal_satisfied(scenario, final)
    assert final["energy_spent"] == result["total_cost"]
    assert sum(step["cost"] for step in result["steps"]) == result["total_cost"]
    return final


def assert_failure(result: dict[str, Any]) -> None:
    assert result["solution_found"] is False
    assert result["total_cost"] == 0
    assert result["steps"] == []
    assert isinstance(result["message"], str) and result["message"]


def drops(state: State, scenario: Scenario) -> set[str]:
    index = solver._ScenarioIndex(scenario)
    return {
        step["item"]
        for _, step in solver._successors(state, index)
        if step["op"] == "DROP"
    }


def pickup(item: str) -> Step:
    return {"op": "PICKUP", "item": item, "cost": 1}


def move(frm: str, to: str, cost: int = 4) -> Step:
    return {"op": "MOVE", "from": frm, "to": to, "cost": cost}


def open_door(door: str) -> Step:
    return {"op": "INTERACT", "target": door, "action": "OPEN_DOOR", "cost": 2}


def frozen_clock() -> float:
    """Never stagnates, so the outcome does not depend on the machine."""
    return 0.0


@pytest.fixture(scope="module")
def official() -> Scenario:
    return simulator.load_scenario()


@pytest.fixture(scope="module")
def official_result(official: Scenario) -> dict[str, Any]:
    return solver.solve_agent(official, clock=frozen_clock)


# --------------------------------------------------------------------------
# Official scenario
# --------------------------------------------------------------------------


def test_official_plan_is_legal_and_reaches_goal(
    official: Scenario, official_result: dict[str, Any]
) -> None:
    assert_valid_plan(official, official_result)


def test_official_plan_is_proven_optimal(official_result: dict[str, Any]) -> None:
    assert official_result["total_cost"] == OFFICIAL_OPTIMAL_COST
    assert official_result["message"] == solver.OPTIMAL_MESSAGE


def test_solver_is_deterministic_and_does_not_mutate_input(
    official: Scenario, official_result: dict[str, Any]
) -> None:
    before = copy.deepcopy(official)
    assert solver.solve_agent(official, clock=frozen_clock) == official_result
    assert official == before


# --------------------------------------------------------------------------
# Index and heuristic
# --------------------------------------------------------------------------


def test_floyd_warshall_matches_specification_table(official: Scenario) -> None:
    dist = solver._ScenarioIndex(official).dist_min
    zones = ["Z1", "Z2", "Z3", "Z4", "Z5"]
    assert [[dist[u][v] for v in zones] for u in zones] == [
        [0, 4, 10, 8, 11],
        [4, 0, 6, 11, 12],
        [10, 6, 0, 5, 8],
        [8, 11, 5, 0, 3],
        [11, 12, 8, 3, 0],
    ]


def test_heuristic_initial_value_matches_formula(official: Scenario) -> None:
    index = solver._ScenarioIndex(official)
    # 2*3 stations + 2*3 panels + 1*3 materials + dist(Z1, Z5)=11
    assert solver.h_rel(simulator.initial_state(official), index) == 26


def test_heuristic_discounts_only_required_carried_units(
    official: Scenario,
) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.initial_state(official)
    chip = {"kind": "material", "type": "CHIP", "weight": 1}
    one = {**state, "payload": [chip]}
    two = {**state, "payload": [chip, dict(chip)]}
    assert solver.h_rel(one, index) == 25
    assert solver.h_rel(two, index) == 25


def test_heuristic_is_consistent_and_admissible_along_plan(
    official: Scenario, official_result: dict[str, Any]
) -> None:
    index = solver._ScenarioIndex(official)
    steps = official_result["steps"]
    values = [solver.h_rel(s, index) for s in trajectory(official, steps)]
    remaining = official_result["total_cost"]
    for i, step in enumerate(steps):
        assert values[i] <= step["cost"] + values[i + 1], (i, step)
        assert values[i] <= remaining
        remaining -= step["cost"]
    assert remaining == 0
    assert values[-1] == 0


def test_search_bound_adds_pickups_and_transport(official: Scenario) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.initial_state(official)
    # h_act 15 + three tool pickups + Z1->Z3->Z5 (10 + 8)
    assert solver._search_bound(state, index) == 15 + 3 + 18
    tools_carried = {
        **state,
        "ground_tools": {},
        "payload": [
            {"kind": "tool", "id": tool["id"], "weight": 1}
            for tool in official["tools"]
        ],
    }
    # h_act 15 + materials Z1->Z2->Z5 (4 + 12)
    assert solver._search_bound(tools_carried, index) == 15 + 16


def test_search_bound_counts_mandatory_recharge(official: Scenario) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.initial_state(official)
    assert solver._search_bound({**state, "battery": 36}, index) == 36
    assert solver._search_bound({**state, "battery": 35}, index) == 36 + 3
    # The charger is 10 away and recharging costs 3.
    assert solver._search_bound({**state, "battery": 13}, index) == 36 + 3
    assert solver._search_bound({**state, "battery": 12}, index) == math.inf


def test_search_bound_is_consistent_and_admissible_along_plan(
    official: Scenario, official_result: dict[str, Any]
) -> None:
    index = solver._ScenarioIndex(official)
    steps = official_result["steps"]
    states = trajectory(official, steps)
    values = [solver._search_bound(s, index) for s in states]
    remaining = official_result["total_cost"]
    for i, step in enumerate(steps):
        assert solver.h_rel(states[i], index) <= values[i] <= remaining
        assert values[i] <= step["cost"] + values[i + 1], (i, step)
        remaining -= step["cost"]
    assert values[-1] == 0


def test_explored_transitions_are_consistent_and_match_simulator(
    official: Scenario,
) -> None:
    index = solver._ScenarioIndex(official)
    start = simulator.initial_state(official)
    queue: deque[State] = deque([start])
    seen = {solver._state_key(start, index)}
    expanded = 0
    while queue and expanded < 1500:
        state = queue.popleft()
        expanded += 1
        snapshot = copy.deepcopy(state)
        for child, step in solver._successors(state, index):
            replay = copy.deepcopy(snapshot)
            simulator.apply_step(official, replay, step)
            assert child == replay, step
            for bound in (solver.h_rel, solver._search_bound):
                assert bound(snapshot, index) <= step["cost"] + bound(child, index)
            key = solver._state_key(child, index)
            if key not in seen:
                seen.add(key)
                queue.append(child)
        assert state == snapshot, "successor generation mutated its parent"
    assert expanded == 1500


def test_prerequisites_of_online_goal_are_not_required() -> None:
    scenario = make_scenario(
        stations=[
            {"id": "PRE", "zone": "Z1", "state": "OFFLINE", "requires": {}},
            {
                "id": "ST",
                "zone": "Z2",
                "state": "ONLINE",
                "requires": {"stations_online": ["PRE"]},
            },
        ]
    )
    index = solver._ScenarioIndex(scenario)
    assert solver.h_rel(simulator.initial_state(scenario), index) == 0
    assert solver.solve_agent(scenario)["steps"] == []


# --------------------------------------------------------------------------
# Canonical key and dead items
# --------------------------------------------------------------------------


def test_state_key_ignores_battery_energy_and_payload_order(
    official: Scenario,
) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.simulate(
        official,
        [pickup("KEY1"), open_door("DOOR1"), move("Z1", "Z2"), pickup("CHIP")],
    )
    other = {
        **state,
        "battery": 1,
        "energy_spent": 999,
        "payload": list(reversed(state["payload"])),
    }
    key = solver._state_key(state, index)
    assert key == solver._state_key(other, index)
    assert hash(key) == hash(solver._state_key(other, index))


def test_state_key_drops_dead_floor_items_but_keeps_live_ones(
    official: Scenario,
) -> None:
    index = solver._ScenarioIndex(official)
    base = simulator.initial_state(official)
    opened = {**base, "doors": {**base["doors"], "DOOR1": "OPEN"}}
    relocated = {**opened, "ground_keys": {**opened["ground_keys"], "KEY1": "Z5"}}
    assert solver._state_key(opened, index) == solver._state_key(relocated, index)

    live = {**base, "ground_keys": {**base["ground_keys"], "KEY1": "Z5"}}
    assert solver._state_key(base, index) != solver._state_key(live, index)


def test_dead_item_rules(official: Scenario) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.initial_state(official)
    done = {
        **state,
        "doors": {**state["doors"], "DOOR1": "OPEN"},
        "panels": {**state["panels"], "PANEL_A": "OK"},
    }
    for item in ("KEY1", "MULTITOOL", "FUSE"):
        assert not solver._is_dead_item(item, state, index)
        assert solver._is_dead_item(item, done, index)
    for item in ("KEY2", "SOLDERING", "CHIP"):
        assert not solver._is_dead_item(item, done, index)


def test_item_shared_by_two_targets_stays_alive_until_both_are_done() -> None:
    scenario = dead_key_scenario()
    scenario["doors"].append(
        {"id": "D2", "key": "K1", "state": "CLOSED", "between": ["Z2", "Z3"]}
    )
    scenario["panels"].append({**scenario["panels"][0], "id": "P2"})
    scenario["stations"][0]["requires"]["panels_ok"].append("P2")
    index = solver._ScenarioIndex(scenario)
    state = simulator.initial_state(scenario)
    half = {
        **state,
        "doors": {**state["doors"], "D1": "OPEN"},
        "panels": {**state["panels"], "P1": "OK"},
    }
    for item in ("K1", "T1", "CHIP"):
        assert not solver._is_dead_item(item, half, index)


# --------------------------------------------------------------------------
# Successors and DROP
# --------------------------------------------------------------------------


def test_pickup_never_exceeds_remaining_material_demand(official: Scenario) -> None:
    index = solver._ScenarioIndex(official)
    state = simulator.simulate(
        official,
        [pickup("KEY1"), open_door("DOOR1"), move("Z1", "Z2"), pickup("FUSE")],
    )
    offered = {
        step["item"]
        for _, step in solver._successors(state, index)
        if step["op"] == "PICKUP"
    }
    assert offered == {"KEY2", "CHIP", "CABLE"}


def test_pickup_respects_item_weight() -> None:
    scenario = dead_key_scenario()
    scenario["keys"][0]["weight"] = 3
    index = solver._ScenarioIndex(scenario)
    start = simulator.initial_state(scenario)
    ops = [step["op"] for _, step in solver._successors(start, index)]
    assert "PICKUP" not in ops


def test_recharge_requires_missing_battery_and_enough_charge() -> None:
    scenario = make_scenario(chargers=[{"id": "C1", "zone": "Z1"}])
    index = solver._ScenarioIndex(scenario)
    start = simulator.initial_state(scenario)

    def can_recharge(battery: int) -> bool:
        state = {**start, "battery": battery}
        return any(
            step.get("action") == "RECHARGE"
            for _, step in solver._successors(state, index)
        )

    assert not can_recharge(100)
    assert can_recharge(99)
    assert can_recharge(3)
    assert not can_recharge(2)


def test_live_items_can_be_dropped_in_any_zone_without_full_cargo() -> None:
    scenario = live_drop_scenario()
    start = [pickup("T1")]
    assert drops(simulator.simulate(scenario, start), scenario) == {"T1"}
    moved = simulator.simulate(scenario, [*start, move("Z1", "Z2")])
    assert drops(moved, scenario) == {"T1"}


def test_items_needed_in_current_zone_can_also_be_dropped() -> None:
    scenario = live_drop_scenario()
    scenario["panels"][0]["zone"] = "Z2"
    state = simulator.simulate(
        scenario, [pickup("T1"), pickup("CHIP"), move("Z1", "Z2")]
    )
    assert drops(state, scenario) == {"T1", "CHIP"}


def test_dead_item_is_dropped_only_when_it_blocks_a_useful_item() -> None:
    scenario = dead_key_scenario()
    opened = [pickup("K1"), open_door("D1")]
    assert drops(simulator.simulate(scenario, opened), scenario) == set()
    blocked = simulator.simulate(
        scenario, [*opened, move("Z1", "Z2"), pickup("T1")]
    )
    assert drops(blocked, scenario) == {"K1", "T1"}


def test_dead_item_can_be_dropped_before_recharging() -> None:
    scenario = dead_key_scenario()
    scenario["chargers"] = [{"id": "C1", "zone": "Z1"}]
    state = simulator.simulate(scenario, [pickup("K1"), open_door("D1")])
    assert drops(state, scenario) == {"K1"}
    assert drops({**state, "battery": 100}, scenario) == set()


def test_dead_key_is_dropped_to_make_room() -> None:
    scenario = dead_key_scenario()
    result = solver.solve_agent(scenario)
    assert_valid_plan(scenario, result)
    assert [s["item"] for s in result["steps"] if s["op"] == "DROP"] == ["K1"]
    assert result["total_cost"] == 18


def test_live_item_is_dropped_when_nothing_is_dead() -> None:
    scenario = live_drop_scenario()
    result = solver.solve_agent(scenario)
    assert_valid_plan(scenario, result)
    dropped = [s["item"] for s in result["steps"] if s["op"] == "DROP"]
    assert dropped[0] in {"T1", "CHIP"}
    assert dropped[1:] == ["K1"]
    assert result["total_cost"] == 20


def test_never_drops_material_split_across_zones() -> None:
    scenario = live_drop_scenario(material_count=2)
    state = simulator.simulate(
        scenario, [pickup("T1"), pickup("CHIP"), move("Z1", "Z2")]
    )
    assert state["ground_materials"]["CHIP"]["zone"] == "Z1"
    assert drops(state, scenario) == {"T1"}

    result = solver.solve_agent(scenario)
    final = assert_valid_plan(scenario, result)
    assert final["ground_materials"]["CHIP"] == {
        "type": "CHIP",
        "count": 1,
        "zone": "Z1",
    }


def test_allows_stacking_material_on_same_zone() -> None:
    scenario = live_drop_scenario(material_count=2)
    start = simulator.initial_state(scenario)
    state = {
        **start,
        "zone": "Z2",
        "payload": [
            {"kind": "tool", "id": "T1", "repairs": "CIRCUIT", "weight": 1},
            {"kind": "material", "type": "CHIP", "weight": 1},
        ],
        "ground_tools": {},
        "ground_materials": {"CHIP": {"type": "CHIP", "count": 1, "zone": "Z2"}},
    }
    assert drops(state, scenario) == {"T1", "CHIP"}


# --------------------------------------------------------------------------
# Cost and battery behaviour
# --------------------------------------------------------------------------


def test_cheapest_route_wins_over_fewest_steps() -> None:
    scenario = make_scenario(
        zones=[{"id": "Z1"}, {"id": "Z2"}, {"id": "Z3"}],
        corridors=[
            {"from": "Z1", "to": "Z2", "cost": 10, "door": None},
            {"from": "Z1", "to": "Z3", "cost": 3, "door": None},
            {"from": "Z3", "to": "Z2", "cost": 3, "door": None},
        ],
    )
    result = solver.solve_agent(scenario)
    assert_valid_plan(scenario, result)
    assert result["total_cost"] == 8


def test_pareto_keeps_costlier_label_with_more_battery() -> None:
    # Same physical state with and without RECHARGE: the cheap label strands.
    scenario = make_scenario(
        robot={
            "start": "Z1",
            "battery_max": 30,
            "battery_start": 12,
            "cargo_capacity": 3,
        },
        zones=[{"id": "Z1"}, {"id": "Z2"}, {"id": "Z3"}],
        corridors=[
            {"from": "Z1", "to": "Z2", "cost": 5, "door": None},
            {"from": "Z2", "to": "Z3", "cost": 10, "door": None},
        ],
        chargers=[{"id": "C1", "zone": "Z2"}],
        stations=[{"id": "ST", "zone": "Z3", "state": "OFFLINE", "requires": {}}],
    )
    result = solver.solve_agent(scenario)
    assert_valid_plan(scenario, result)
    assert result["total_cost"] == 20
    assert [s.get("action") for s in result["steps"]].count("RECHARGE") == 1


def test_first_parallel_corridor_rules_like_the_simulator() -> None:
    scenario = make_scenario()
    scenario["corridors"].append({"from": "Z1", "to": "Z2", "cost": 1, "door": None})
    result = solver.solve_agent(scenario)
    assert_valid_plan(scenario, result)
    assert result["total_cost"] == 6


def test_goal_already_satisfied_returns_empty_plan() -> None:
    scenario = make_scenario()
    scenario["stations"][0]["state"] = "ONLINE"
    assert solver.solve_agent(scenario) == {
        "solution_found": True,
        "total_cost": 0,
        "steps": [],
        "message": solver.OPTIMAL_MESSAGE,
    }


# --------------------------------------------------------------------------
# Unsolvable scenarios
# --------------------------------------------------------------------------


def test_exact_battery_is_enough_and_one_less_is_not() -> None:
    scenario = make_scenario()
    scenario["robot"]["battery_start"] = 6
    assert_valid_plan(scenario, solver.solve_agent(scenario))
    scenario["robot"]["battery_start"] = 5
    assert_failure(solver.solve_agent(scenario))


def test_locked_door_without_key_is_unsolvable() -> None:
    scenario = dead_key_scenario()
    scenario["keys"] = []
    assert_failure(solver.solve_agent(scenario))


def test_unreachable_station_is_unsolvable() -> None:
    assert_failure(solver.solve_agent(make_scenario(corridors=[])))


def test_circular_station_dependency_is_unsolvable() -> None:
    scenario = make_scenario()
    scenario["stations"][0]["requires"] = {"stations_online": ["ST"]}
    assert_failure(solver.solve_agent(scenario))


def test_exhausted_search_is_reported_as_unsolvable() -> None:
    result = solver.solve_agent(make_scenario(corridors=[]))
    assert result["message"] == solver.UNSOLVABLE_MESSAGE


# --------------------------------------------------------------------------
# Stagnation limit (one tick of the fake clock per expansion)
# --------------------------------------------------------------------------


def test_stagnation_returns_best_candidate_without_claiming_optimality(
    official: Scenario,
) -> None:
    clock = itertools.count().__next__
    result = solver.solve_agent(official, patience_seconds=2000, clock=clock)
    assert_valid_plan(official, result)
    assert result["total_cost"] > OFFICIAL_OPTIMAL_COST
    assert "not proven" in result["message"]
    assert "2000 s" in result["message"]


def test_each_improvement_restarts_the_stagnation_clock(official: Scenario) -> None:
    # The optimum appears after more ticks than the patience allows in total.
    clock = itertools.count().__next__
    patience = 10_000
    result = solver.solve_agent(official, patience_seconds=patience, clock=clock)
    assert result["total_cost"] == OFFICIAL_OPTIMAL_COST
    assert "not proven" in result["message"]
    assert clock() > 2 * patience


def test_stagnation_without_candidate_is_a_controlled_failure(
    official: Scenario,
) -> None:
    clock = itertools.count().__next__
    result = solver.solve_agent(official, patience_seconds=5, clock=clock)
    assert_failure(result)
    assert "5 s" in result["message"]


# --------------------------------------------------------------------------
# Invalid scenarios
# --------------------------------------------------------------------------


def _set(path: tuple[Any, ...], value: Any) -> Callable[[Scenario], None]:
    def mutate(scenario: Scenario) -> None:
        node: Any = scenario
        for part in path[:-1]:
            node = node[part]
        node[path[-1]] = value

    return mutate


def _drop_field(*path: Any) -> Callable[[Scenario], None]:
    def mutate(scenario: Scenario) -> None:
        node: Any = scenario
        for part in path[:-1]:
            node = node[part]
        del node[path[-1]]

    return mutate


def _repeat(section: str) -> Callable[[Scenario], None]:
    def mutate(scenario: Scenario) -> None:
        scenario[section].append(copy.deepcopy(scenario[section][0]))

    return mutate


@pytest.mark.parametrize(
    "mutate",
    [
        pytest.param(_drop_field("robot"), id="missing-robot"),
        pytest.param(_drop_field("goal"), id="missing-goal"),
        pytest.param(_drop_field("doors"), id="missing-doors"),
        pytest.param(_drop_field("action_costs", "drop"), id="missing-cost"),
        pytest.param(_drop_field("stations", 0, "requires"), id="missing-requires"),
        pytest.param(_drop_field("keys", 0, "weight"), id="missing-weight"),
        pytest.param(_drop_field("keys", 0, "color"), id="missing-color"),
        pytest.param(_drop_field("tools", 0, "repairs"), id="missing-repairs"),
        pytest.param(_set(("robot",), 7), id="robot-not-object"),
        pytest.param(_set(("corridors",), None), id="corridors-null"),
        pytest.param(_set(("zones",), ["Z1"]), id="zones-not-objects"),
        pytest.param(_set(("corridors", 0, "cost"), -1), id="negative-cost"),
        pytest.param(_set(("corridors", 0, "cost"), 1.5), id="fractional-cost"),
        pytest.param(_set(("corridors", 0, "to"), "Z9"), id="unknown-zone"),
        pytest.param(_set(("corridors", 0, "to"), ["Z2"]), id="unhashable-zone"),
        pytest.param(_set(("corridors", 0, "door"), "D9"), id="unknown-door"),
        pytest.param(_set(("doors", 0, "between"), ["Z1"]), id="door-one-side"),
        pytest.param(_set(("robot", "start"), "Z9"), id="unknown-start"),
        pytest.param(_set(("robot", "battery_start"), 101), id="battery-over-max"),
        pytest.param(_set(("keys", 0, "zone"), "Z9"), id="unknown-item-zone"),
        pytest.param(
            _set(("stations", 0, "requires"), {"panels_ok": ["P9"]}),
            id="unknown-panel",
        ),
        pytest.param(
            _set(("stations", 0, "requires"), {"stations_online": ["S9"]}),
            id="unknown-prerequisite",
        ),
        pytest.param(
            _set(("goal", "stations_online"), ["S9"]), id="unknown-goal-station"
        ),
        pytest.param(_repeat("materials"), id="duplicate-material-type"),
        pytest.param(_repeat("keys"), id="duplicate-key"),
        pytest.param(_set(("panels", 0, "state"), "BROKEN"), id="unknown-state"),
    ],
)
def test_broken_contract_is_reported_without_exception(
    mutate: Callable[[Scenario], None],
) -> None:
    scenario = dead_key_scenario()
    mutate(scenario)
    result = solver.solve_agent(scenario)
    assert_failure(result)
    assert result["message"].startswith("Invalid scenario")


# --------------------------------------------------------------------------
# HTTP API
# --------------------------------------------------------------------------


@pytest.fixture(scope="module")
def client() -> TestClient:
    return TestClient(main.app)


def test_api_health(client: TestClient) -> None:
    response = client.get("/api/health")
    assert response.status_code == 200
    assert response.json() == {"status": "ok"}


def test_api_scenario(client: TestClient, official: Scenario) -> None:
    response = client.get("/api/scenario")
    assert response.status_code == 200
    assert response.json() == official


def test_api_solve_official(client: TestClient, official: Scenario) -> None:
    response = client.post("/api/solve", json=official)
    assert response.status_code == 200
    assert_valid_plan(official, response.json())
    assert response.json()["total_cost"] == OFFICIAL_OPTIMAL_COST


def test_api_solve_empty_body_uses_default_scenario(
    client: TestClient, monkeypatch: pytest.MonkeyPatch
) -> None:
    default = make_scenario()
    monkeypatch.setattr(main, "load_scenario", lambda: default)
    response = client.post("/api/solve", json={})
    assert response.status_code == 200
    assert response.json() == solver.solve_agent(default)
    assert response.json()["total_cost"] == 6


def test_api_solve_reports_unsolvable_and_invalid_scenarios(
    client: TestClient,
) -> None:
    for scenario in (make_scenario(corridors=[]), {"robot": {}}):
        response = client.post("/api/solve", json=scenario)
        assert response.status_code == 200
        assert_failure(response.json())
