# Compatibility samples

An earlier version of igMesh saved each Grasshopper file of this folder. A new version must open each file: no component is missing, and each component keeps its inputs, its outputs and its wires. The output values can be different in a new version. The change notes in `.github/README.md` list these differences.

| File | Saved by | Content |
|---|---|---|
| `igmesh-0.6.5-all.gh` | igMesh 0.6.5, Rhino 8.38, macOS | 30 components of igMesh 0.6.5, each one time, without wires |
| `igmesh-0.6.5-wired.gh` | igMesh 0.6.5, Rhino 8.38, macOS | 57 objects: 31 components with 52 wires, and the parameters that give their input values |
| `igmesh-0.6.5-quads.gh` | igMesh 0.6.5, Rhino 8.38, macOS | 66 objects: 40 components with 64 wires, on two meshes that have quad faces |
| `igmesh-0.7.0-mac-all.gh` | igMesh 0.7.0, Rhino 8.38, macOS | 32 components of igMesh 0.7.0, each one time, without wires |
| `igmesh-0.7.0-mac-wired.gh` | igMesh 0.7.0, Rhino 8.38, macOS | The content of `igmesh-0.6.5-wired.gh` |
| `igmesh-0.7.0-mac-quads.gh` | igMesh 0.7.0, Rhino 8.38, macOS | The content of `igmesh-0.6.5-quads.gh` |

A script made the files. Each input value is in its file, so a file needs no other file.

The example files `scripts/Curvature.gh` (saved by igMesh 0.6.3) and `scripts/IGM_examples.gh` (saved by igMesh 0.5.9) are samples of older versions too.

To use a sample, install the package of the new version and open the file in Grasshopper. Grasshopper must report no missing component, and each wire must be there.
