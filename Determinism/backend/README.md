# Backend — Emergency Control

Python API that exposes `POST /api/solve`.

The API plans with anytime A* (`src/solver.py`): canonical state, Pareto dominance
over (cost, battery) and unrestricted `DROP` of live items. It keeps improving the
plan until it is proven optimal or `PATIENCE_SECONDS` pass without improvement;
`message` says which one happened.
Do not «fix» `scenario.json` (capacity, battery, rooms) to
make the search finish. See the root `README.md`.

## Run

```bash
cd project/backend
pip install -r requirements.txt
py -m uvicorn src.main:app --reload --port 8000
```

## Tests

```bash
cd project/backend
py -m pytest tests/test_solver.py -v
```
