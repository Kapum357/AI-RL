"""Anytime A* planner with Pareto (g, battery) dominance for Emergency Control.

The search runs in stages of decreasing heuristic weight that share the best plan
found so far. Early stages find a good candidate quickly; the last one is plain A*
and proves optimality. It stops earlier when the candidate has not improved for
``patience_seconds``, so the effort adapts to the speed of the machine.
"""

from __future__ import annotations

import heapq
import math
import time
from collections import Counter
from itertools import count
from typing import Any, Callable, Iterable, Iterator, NamedTuple

if __package__:
    from . import simulator
else:
    import simulator

# Longest wait for a better plan. See README section 5.3 for its calibration.
PATIENCE_SECONDS = 15.0
# Any decreasing sequence ending in 1 is correct; weights only change how soon good
# candidates appear.
STAGE_WEIGHTS = (5, 3, 2, 1)

OPTIMAL_MESSAGE = "Optimal plan: the search proved that no cheaper plan exists."
UNSOLVABLE_MESSAGE = "No legal plan exists: the search space was exhausted."

Scenario = dict[str, Any]
State = dict[str, Any]
Step = dict[str, Any]
StateKey = tuple[Any, ...]
Label = tuple[int, int]
Path = tuple[Step, Any] | None  # last step linked to the path before it
Clock = Callable[[], float]


# --------------------------------------------------------------------------
# Scenario contract
# --------------------------------------------------------------------------


def _require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def _require_amount(value: Any, name: str) -> None:
    valid = isinstance(value, int) and not isinstance(value, bool) and value >= 0
    _require(valid, f"{name} must be a non-negative integer, got {value!r}")


def _unique_ids(rows: Iterable[dict[str, Any]], field: str, section: str) -> set[str]:
    values = [row[field] for row in rows]
    _require(
        all(isinstance(value, str) for value in values),
        f"{section} identifiers must be strings",
    )
    _require(len(set(values)) == len(values), f"duplicate identifier in {section}")
    return set(values)


def _validate_robot_and_costs(scenario: Scenario, zones: set[str]) -> None:
    robot = scenario["robot"]
    for field in ("battery_start", "battery_max", "cargo_capacity"):
        _require_amount(robot[field], f"robot.{field}")
    _require(robot["start"] in zones, f"unknown start zone {robot['start']!r}")
    _require(
        robot["battery_start"] <= robot["battery_max"],
        "battery_start exceeds battery_max",
    )
    for action in ("pickup", "drop", "interact", "recharge"):
        _require_amount(scenario["action_costs"][action], f"action_costs.{action}")


def _validate_map(scenario: Scenario, zones: set[str]) -> None:
    doors = _unique_ids(scenario["doors"], "id", "doors")
    for corridor in scenario["corridors"]:
        _require(
            corridor["from"] in zones and corridor["to"] in zones,
            f"corridor {corridor['from']}->{corridor['to']} uses an unknown zone",
        )
        _require_amount(corridor["cost"], "corridor cost")
        door = corridor.get("door")
        _require(not door or door in doors, f"unknown corridor door {door!r}")
    for door in scenario["doors"]:
        _require(
            len(door["between"]) == 2 and set(door["between"]) <= zones,
            f"door {door['id']} must join two known zones",
        )
        _require(isinstance(door["key"], str), f"door {door['id']} has no valid key")
        _require(
            door["state"] in ("OPEN", "CLOSED"), f"invalid state in door {door['id']}"
        )
    _unique_ids(scenario["chargers"], "id", "chargers")
    for charger in scenario["chargers"]:
        _require(charger["zone"] in zones, f"charger {charger['id']} in unknown zone")


def _validate_items(scenario: Scenario, zones: set[str]) -> None:
    keys, tools, materials = (
        scenario["keys"],
        scenario["tools"],
        scenario["materials"],
    )
    # The simulator addresses items by a single name and keeps one floor entry
    # per material type, so any repeated name would silently lose stock.
    _unique_ids(
        [{"id": row["id"]} for row in [*keys, *tools]]
        + [{"id": row["type"]} for row in materials],
        "id",
        "keys, tools and materials",
    )
    for row in [*keys, *tools, *materials]:
        _require(row["zone"] in zones, f"item in unknown zone {row['zone']!r}")
    for row in [*keys, *tools]:
        _require_amount(row["weight"], f"weight of {row['id']}")
    for row in materials:
        _require_amount(row["count"], f"count of {row['type']}")
    _require(all("color" in row for row in keys), "key without color")
    _require(all("repairs" in row for row in tools), "tool without repairs")


def _validate_targets(scenario: Scenario, zones: set[str]) -> None:
    panels = _unique_ids(scenario["panels"], "id", "panels")
    stations = _unique_ids(scenario["stations"], "id", "stations")
    for panel in scenario["panels"]:
        _require(panel["zone"] in zones, f"panel {panel['id']} in unknown zone")
        _require(
            panel["state"] in ("DAMAGED", "OK"), f"invalid state in {panel['id']}"
        )
        requires = panel["requires"]
        _require(
            isinstance(requires["tool"], str)
            and isinstance(requires["material"], str),
            f"invalid requirements in panel {panel['id']}",
        )
    for station in scenario["stations"]:
        _require(station["zone"] in zones, f"station {station['id']} in unknown zone")
        _require(
            station["state"] in ("OFFLINE", "ONLINE"),
            f"invalid state in {station['id']}",
        )
        requires = station["requires"]
        _require(
            set(requires.get("panels_ok", [])) <= panels
            and set(requires.get("stations_online", [])) <= stations,
            f"station {station['id']} depends on an unknown panel or station",
        )
    _require(
        set(scenario["goal"]["stations_online"]) <= stations,
        "goal references an unknown station",
    )


def _validate(scenario: Scenario) -> None:
    """Raise when the scenario breaks a precondition of the simulator contract."""
    zones = _unique_ids(scenario["zones"], "id", "zones")
    _validate_robot_and_costs(scenario, zones)
    _validate_map(scenario, zones)
    _validate_items(scenario, zones)
    _validate_targets(scenario, zones)


# --------------------------------------------------------------------------
# Static index
# --------------------------------------------------------------------------


def _group(pairs: Iterable[tuple[str, Any]]) -> dict[str, tuple[Any, ...]]:
    grouped: dict[str, tuple[Any, ...]] = {}
    for key, value in pairs:
        grouped[key] = (*grouped.get(key, ()), value)
    return grouped


def _required_stations(scenario: Scenario) -> frozenset[str]:
    """Goal stations still OFFLINE plus their transitive OFFLINE prerequisites."""
    by_id = {station["id"]: station for station in scenario["stations"]}
    pending = list(scenario["goal"]["stations_online"])
    required: set[str] = set()
    while pending:
        station_id = pending.pop()
        station = by_id[station_id]
        if station_id in required or station["state"] == "ONLINE":
            continue
        required.add(station_id)
        pending.extend(station["requires"].get("stations_online", []))
    return frozenset(required)


def _floyd_warshall(
    zones: list[str], edges: dict[tuple[str, str], int]
) -> dict[str, dict[str, float]]:
    dist: dict[str, dict[str, float]] = {
        u: {v: 0 if u == v else edges.get((u, v), math.inf) for v in zones}
        for u in zones
    }
    for k in zones:
        for u in zones:
            for v in zones:
                dist[u][v] = min(dist[u][v], dist[u][k] + dist[k][v])
    return dist


class _ScenarioIndex:
    """Immutable lookup tables derived from one scenario.

    Only panels and stations needed by the goal are indexed as targets; the rest
    can never be part of a cheaper plan.
    """

    def __init__(self, scenario: Scenario) -> None:
        self.scenario = scenario
        self.battery_max: int = scenario["robot"]["battery_max"]
        self.cargo_capacity: int = scenario["robot"]["cargo_capacity"]
        self.costs: dict[str, int] = scenario["action_costs"]

        # simulator.find_corridor honours the first corridor of each pair.
        first: dict[tuple[str, str], dict[str, Any]] = {}
        for corridor in scenario["corridors"]:
            first.setdefault((corridor["from"], corridor["to"]), corridor)
        self.corridors_from = _group(
            (u, (v, c["cost"], c.get("door"))) for (u, v), c in first.items()
        )
        self.dist_min = _floyd_warshall(
            [zone["id"] for zone in scenario["zones"]],
            {pair: corridor["cost"] for pair, corridor in first.items()},
        )

        self.doors_in_zone = _group(
            (zone, door) for door in scenario["doors"] for zone in door["between"]
        )
        self.chargers_in_zone = _group(
            (charger["zone"], charger["id"]) for charger in scenario["chargers"]
        )

        # The simulator demands one free unit of capacity even for weightless items.
        self.item_weight: dict[str, int] = {
            row["id"]: max(1, row["weight"])
            for row in [*scenario["keys"], *scenario["tools"]]
        }
        self.item_weight.update({row["type"]: 1 for row in scenario["materials"]})

        required = _required_stations(scenario)
        self.stations = tuple(s for s in scenario["stations"] if s["id"] in required)
        required_panels = {
            panel_id
            for station in self.stations
            for panel_id in station["requires"].get("panels_ok", [])
        }
        self.panels = tuple(
            p for p in scenario["panels"] if p["id"] in required_panels
        )
        self.progress_cache: dict[StateKey, _Progress] = {}


# --------------------------------------------------------------------------
# Canonical state
# --------------------------------------------------------------------------


def _item_name(item: dict[str, Any]) -> str:
    return item["type"] if item["kind"] == "material" else item["id"]


class _Progress(NamedTuple):
    """Facts that depend only on which doors, panels and stations are done."""

    live_items: frozenset[str]
    demand: dict[str, int]
    panel_needs: tuple[tuple[str, str, str], ...]  # (tool, material, panel zone)
    pending_zones: tuple[str, ...]


def _progress_key(state: State) -> StateKey:
    # Doors, panels and stations never gain or lose entries, so their values alone
    # are already in canonical order.
    return (
        *state["doors"].values(),
        *state["panels"].values(),
        *state["stations"].values(),
    )


def _compute_progress(state: State, index: _ScenarioIndex) -> _Progress:
    panels = [p for p in index.panels if state["panels"][p["id"]] != "OK"]
    stations = [s for s in index.stations if state["stations"][s["id"]] != "ONLINE"]
    needs = tuple(
        (p["requires"]["tool"], p["requires"]["material"], p["zone"]) for p in panels
    )
    demand = Counter(material for _, material, _ in needs)
    keys = {
        door["key"]
        for door in index.scenario["doors"]
        if state["doors"][door["id"]] != "OPEN"
    }
    return _Progress(
        live_items=frozenset(keys | {tool for tool, _, _ in needs} | demand.keys()),
        demand=dict(demand),
        panel_needs=needs,
        pending_zones=tuple(target["zone"] for target in (*stations, *panels)),
    )


def _progress(state: State, index: _ScenarioIndex) -> _Progress:
    """Memoized ``_compute_progress``; at most one entry per progress combination."""
    key = _progress_key(state)
    cached = index.progress_cache.get(key)
    if cached is None:
        cached = index.progress_cache[key] = _compute_progress(state, index)
    return cached


def _is_dead_item(item: str, state: State, index: _ScenarioIndex) -> bool:
    """True when no pending door or panel can still use the item."""
    return item not in _progress(state, index).live_items


def _state_key(state: State, index: _ScenarioIndex) -> StateKey:
    """Hashable physical state, without battery, spent energy or dead floor items."""
    live = _progress(state, index).live_items
    floor = [
        (item, zone, 1)
        for ground in (state["ground_keys"], state["ground_tools"])
        for item, zone in ground.items()
        if item in live
    ]
    floor += [
        (material, stock["zone"], stock["count"])
        for material, stock in state["ground_materials"].items()
        if stock["count"] > 0 and material in live
    ]
    floor.sort()
    return (
        state["zone"],
        tuple(sorted([_item_name(item) for item in state["payload"]])),
        tuple(floor),
        _progress_key(state),
    )


def _bound_parts(
    carried: list[str], state: State, progress: _Progress, index: _ScenarioIndex
) -> tuple[int, float]:
    """Components (h_act, h_move) of ``h_rel``."""
    missing_units = sum(
        [max(0, n - carried.count(material)) for material, n in progress.demand.items()]
    )
    h_act = (
        index.costs["interact"] * len(progress.pending_zones)
        + index.costs["pickup"] * missing_units
    )
    distances = index.dist_min[state["zone"]]
    return h_act, max([distances[zone] for zone in progress.pending_zones], default=0)


def h_rel(state: State, index: _ScenarioIndex) -> float:
    """Admissible and consistent lower bound on the remaining cost."""
    carried = [_item_name(item) for item in state["payload"]]
    h_act, h_move = _bound_parts(carried, state, _progress(state, index), index)
    return h_act + h_move


def _search_bound(state: State, index: _ScenarioIndex) -> float:
    """``h_rel`` tightened with item transport and mandatory recharges.

    - A tool on the floor still needs one PICKUP.
    - A required item on the floor forces a trip to it and then to its panel. Every
      floor unit of a material is in one zone, so that trip is unavoidable.
    - If the battery does not cover the bound, a RECHARGE is mandatory; if it does
      not even reach a charger, the state is a dead end.

    Every term is admissible and consistent.
    """
    progress = _progress(state, index)
    carried = [_item_name(item) for item in state["payload"]]
    h_act, distance = _bound_parts(carried, state, progress, index)
    tools, materials = state["ground_tools"], state["ground_materials"]
    dist = index.dist_min
    here = dist[state["zone"]]

    missing_tools: set[str] = set()
    for tool, material, panel_zone in progress.panel_needs:
        sources = []
        if tool in tools:
            missing_tools.add(tool)
            sources.append(tools[tool])
        if material not in carried and material in materials:
            sources.append(materials[material]["zone"])
        for source in sources:
            distance = max(distance, here[source] + dist[source][panel_zone])
    h_act += index.costs["pickup"] * len(missing_tools)

    if state["battery"] >= h_act + distance:
        return h_act + distance
    recharge = index.costs["recharge"]
    to_charger = min((here[z] for z in index.chargers_in_zone), default=math.inf)
    if state["battery"] < to_charger + recharge:
        return math.inf
    return h_act + recharge + max(distance, to_charger)


# --------------------------------------------------------------------------
# Successors
# --------------------------------------------------------------------------


_CHANGED_BY_ACTION = {
    "OPEN_DOOR": ("doors",),
    "REPAIR": ("panels", "payload"),
    "ACTIVATE": ("stations",),
    "RECHARGE": (),
}
_CHANGED_BY_CARGO = ("payload", "ground_keys", "ground_tools")


def _apply(state: State, step: Step, index: _ScenarioIndex) -> State:
    """Apply a step with the official simulator, sharing untouched containers."""
    child: State = dict(state)
    if step["op"] in ("PICKUP", "DROP"):
        changed = _CHANGED_BY_CARGO
        child["ground_materials"] = {
            material: dict(stock)
            for material, stock in state["ground_materials"].items()
        }
    else:
        changed = _CHANGED_BY_ACTION.get(step.get("action", ""), ())
    for container in changed:
        child[container] = state[container].copy()
    simulator.apply_step(index.scenario, child, step)
    return child


def _useful_items_in_zone(state: State, index: _ScenarioIndex) -> list[str]:
    """Floor items of the current zone that can still contribute to the goal."""
    zone, progress = state["zone"], _progress(state, index)
    carried = [_item_name(item) for item in state["payload"]]
    items = [
        item
        for ground in (state["ground_keys"], state["ground_tools"])
        for item, item_zone in ground.items()
        if item_zone == zone and item in progress.live_items
    ]
    materials = [
        material
        for material, stock in state["ground_materials"].items()
        if stock["zone"] == zone
        and stock["count"] > 0
        and carried.count(material) < progress.demand.get(material, 0)
    ]
    return sorted(items + materials)


def _splits_stock(item: dict[str, Any], state: State) -> bool:
    """True when dropping here would overwrite a floor stock of another zone."""
    if item["kind"] != "material":
        return False
    stock = state["ground_materials"].get(item["type"])
    return (
        stock is not None and stock["count"] > 0 and stock["zone"] != state["zone"]
    )


def _move_steps(state: State, index: _ScenarioIndex) -> Iterator[Step]:
    zone = state["zone"]
    for target, cost, door in index.corridors_from.get(zone, ()):
        if not door or state["doors"][door] == "OPEN":
            yield {"op": "MOVE", "from": zone, "to": target, "cost": cost}


def _pickup_steps(
    useful: list[str], free_cargo: int, index: _ScenarioIndex
) -> Iterator[Step]:
    for item in useful:
        if index.item_weight[item] <= free_cargo:
            yield {"op": "PICKUP", "item": item, "cost": index.costs["pickup"]}


def _drop_steps(
    state: State, useful: list[str], free_cargo: int, index: _ScenarioIndex
) -> Iterator[Step]:
    """Live items anywhere; dead items only where dropping them can matter.

    Dropping a dead item can always be postponed until it blocks a useful item or
    until the next recharge, without changing the cost or the final battery.
    """
    dead_drop_matters = any(index.item_weight[item] > free_cargo for item in useful) or (
        state["zone"] in index.chargers_in_zone
        and state["battery"] < index.battery_max
    )
    droppable = {
        _item_name(item)
        for item in state["payload"]
        if not _splits_stock(item, state)
    }
    for item in sorted(droppable):
        if dead_drop_matters or not _is_dead_item(item, state, index):
            yield {"op": "DROP", "item": item, "cost": index.costs["drop"]}


def _interact_steps(state: State, index: _ScenarioIndex) -> Iterator[Step]:
    zone, cost = state["zone"], index.costs["interact"]
    carried = {_item_name(item) for item in state["payload"]}

    def interact(target: str, action: str, **extra: str) -> Step:
        return {
            "op": "INTERACT",
            "target": target,
            "action": action,
            **extra,
            "cost": cost,
        }

    for door in index.doors_in_zone.get(zone, ()):
        if state["doors"][door["id"]] == "CLOSED" and door["key"] in carried:
            yield interact(door["id"], "OPEN_DOOR")

    for panel in index.panels:
        tool, material = panel["requires"]["tool"], panel["requires"]["material"]
        if (
            panel["zone"] == zone
            and state["panels"][panel["id"]] == "DAMAGED"
            and tool in carried
            and material in carried
        ):
            yield interact(panel["id"], "REPAIR", consumes=material)

    for station in index.stations:
        requires = station["requires"]
        if (
            station["zone"] == zone
            and state["stations"][station["id"]] == "OFFLINE"
            and all(state["panels"][p] == "OK" for p in requires.get("panels_ok", []))
            and all(
                state["stations"][s] == "ONLINE"
                for s in requires.get("stations_online", [])
            )
        ):
            yield interact(station["id"], "ACTIVATE")


def _recharge_steps(state: State, index: _ScenarioIndex) -> Iterator[Step]:
    if state["battery"] < index.battery_max:
        for charger in index.chargers_in_zone.get(state["zone"], ()):
            yield {
                "op": "INTERACT",
                "target": charger,
                "action": "RECHARGE",
                "cost": index.costs["recharge"],
            }


def _successors(state: State, index: _ScenarioIndex) -> list[tuple[State, Step]]:
    """Legal transitions that can be part of an optimal plan, in stable order."""
    useful = _useful_items_in_zone(state, index)
    free_cargo = index.cargo_capacity - simulator.payload_weight(state["payload"])
    steps = (
        *_move_steps(state, index),
        *_pickup_steps(useful, free_cargo, index),
        *_drop_steps(state, useful, free_cargo, index),
        *_interact_steps(state, index),
        *_recharge_steps(state, index),
    )
    return [
        (_apply(state, step, index), step)
        for step in steps
        if step["cost"] <= state["battery"]
    ]


# --------------------------------------------------------------------------
# Anytime A* search
# --------------------------------------------------------------------------


class _Plan(NamedTuple):
    cost: float
    path: Path


class _Stagnated(Exception):
    """The best plan has not improved within the allowed time."""


class _StagnationTimer:
    """Raises ``_Stagnated`` when too long passes without an improvement."""

    def __init__(self, patience_seconds: float, clock: Clock) -> None:
        self._patience = patience_seconds
        self._clock = clock
        self._last_improvement = clock()

    def improved(self) -> None:
        self._last_improvement = self._clock()

    def check(self) -> None:
        if self._clock() - self._last_improvement > self._patience:
            raise _Stagnated


def _steps(path: Path) -> list[Step]:
    steps: list[Step] = []
    while path is not None:
        step, path = path
        steps.append(step)
    return steps[::-1]


def _result(found: bool, cost: float, path: Path, message: str) -> dict[str, Any]:
    return {
        "solution_found": found,
        "total_cost": int(cost) if found else 0,
        "steps": _steps(path),
        "message": message,
    }


def _failure(message: str) -> dict[str, Any]:
    return _result(False, 0, None, message)


def _is_dominated(labels: Iterable[Label], g: int, battery: int) -> bool:
    for old_g, old_battery in labels:
        if old_g <= g and old_battery >= battery:
            return True
    return False


def _insert_label(labels: Iterable[Label], g: int, battery: int) -> list[Label]:
    """Pareto frontier after adding the non-dominated label (g, battery)."""
    kept = [
        (old_g, old_battery)
        for old_g, old_battery in labels
        if old_g < g or old_battery > battery
    ]
    return [*kept, (g, battery)]


def _search_stage(
    index: _ScenarioIndex, weight: int, best_cost: float, timer: _StagnationTimer
) -> _Plan | None:
    """First plan cheaper than ``best_cost`` in weighted order, or None.

    Only nodes that cannot beat ``best_cost`` are pruned, so None proves that no
    cheaper plan exists. With weight 1 the plan returned is optimal.
    """
    start = simulator.initial_state(index.scenario)
    battery = start["battery"]
    tie_ids = count()
    start_key = _state_key(start, index)
    labels: dict[StateKey, list[Label]] = {start_key: [(0, battery)]}
    frontier: list[tuple[float, int, int, int, State, Path, StateKey]] = []
    h_start = _search_bound(start, index)
    if h_start < best_cost:
        frontier = [
            (weight * h_start, 0, -battery, next(tie_ids), start, None, start_key)
        ]

    while frontier:
        _, g, negative_battery, _, state, path, key = heapq.heappop(frontier)
        if (g, -negative_battery) not in labels[key]:
            continue
        if simulator.goal_satisfied(index.scenario, state):
            return _Plan(g, path)
        timer.check()

        for child, step in _successors(state, index):
            child_g, child_battery = g + step["cost"], child["battery"]
            child_key = _state_key(child, index)
            known = labels.get(child_key, ())
            if _is_dominated(known, child_g, child_battery):
                continue
            h_child = _search_bound(child, index)
            if child_g + h_child >= best_cost:
                continue
            labels[child_key] = _insert_label(known, child_g, child_battery)
            heapq.heappush(
                frontier,
                (
                    child_g + weight * h_child,
                    child_g,
                    -child_battery,
                    next(tie_ids),
                    child,
                    (step, path),
                    child_key,
                ),
            )
    return None


def _search(
    index: _ScenarioIndex, patience_seconds: float, clock: Clock
) -> dict[str, Any]:
    """Improve the plan stage by stage until it is proven optimal or stagnates."""
    timer = _StagnationTimer(patience_seconds, clock)
    best = _Plan(math.inf, None)
    try:
        for weight in STAGE_WEIGHTS:
            improved = _search_stage(index, weight, best.cost, timer)
            if improved is None:
                break
            best = improved
            timer.improved()
    except _Stagnated:
        if best.cost == math.inf:
            return _failure(
                f"Search stopped after {patience_seconds:g} s without finding a plan; "
                "one may still exist."
            )
        return _result(
            True,
            best.cost,
            best.path,
            f"Best plan found: search stopped after {patience_seconds:g} s without "
            "improvement; optimality not proven.",
        )
    if best.cost == math.inf:
        return _failure(UNSOLVABLE_MESSAGE)
    return _result(True, best.cost, best.path, OPTIMAL_MESSAGE)


def solve_agent(
    scenario: Scenario,
    patience_seconds: float = PATIENCE_SECONDS,
    clock: Clock = time.monotonic,
) -> dict[str, Any]:
    """Plan a mission; failures are reported in the result, never raised."""
    try:
        _validate(scenario)
        index = _ScenarioIndex(scenario)
    except KeyError as exc:
        return _failure(f"Invalid scenario: missing field {exc}.")
    except (AttributeError, IndexError, TypeError, ValueError) as exc:
        return _failure(f"Invalid scenario: {exc}.")
    return _search(index, patience_seconds, clock)
