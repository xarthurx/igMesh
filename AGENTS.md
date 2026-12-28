# igMesh agent instructions

## Acceptance

Read `core/AGENTS.md` before work in this repository. The main acceptance command is:

```sh
python3 core/tools/gsp.py check
```

Run the Rhino test separately after a build:

```sh
python3 core/tools/gsp_rhino.py
```

## Layout

- `igm/` contains the Rhino 8 Grasshopper plug-in and builds `igm.gha`.
- `native/` contains the C++ functions and CMake presets.
- `tests/` contains native tests, case files and `rhino_smoke.py`.
- `tests/compat/` contains Grasshopper files that earlier versions saved. Its README gives their content and their use. Before and after a release, run the install test with the installed package: `python3 core/tools/gsp_install_test.py run --version X.Y.Z`.
- `core/` is the upstream GeoSharPlus core. Do not change it here.
- `artifacts/plugin/` is build output.

## Rules

- Do not change `core/` or `gsp.lock` in this repository.
- A component with a v1 GUID must keep its v1 inputs and outputs in count, order, parameter type, access and optional state. `tests/v1_components.json` is the reference, and the Rhino test checks it.
- Correct spelling in user-visible text. Keep nicknames unchanged unless a task says otherwise.
- Keep each source file below 2,000 lines. `tests/rhino_smoke.py` has 1,841 lines. Before you add a test to it, move its tests for invalid meshes and for the quad split to a second file that the main script loads.
- Do not commit generated build output.
