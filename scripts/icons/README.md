# Grasshopper component icons

Edit the [SVG files](../../graphics/icons). Each file name matches a key in `igm/Properties/Resources.resx`.
The generator writes the corresponding PNG to `igm/Properties/icons`.
It leaves both `pluginIcon.png` files and the original Illustrator file unchanged.

## Design rules for Grasshopper 1

- Use a transparent 24 × 24 canvas. Keep the outer pixel on all four sides clear.
- Use rounded joins. Start with a 1.1 px outline in dark blue (`#193449`). Use thinner lines inside the mesh.
- Light the mesh from the upper left. Use a short gradient on each face to show its orientation.
- Use blue for normal vectors and orange for selected geometry. Keep the axis colors for the plane display.
- Use continuous gradients for scalar fields. Keep the contour lines distinct from the field.
- For HeatGeo, center the radial gradient on the source. For Winding Number, keep both query points visible.
- Use shape and direction to distinguish related operations. Avoid text and drop shadows.
- Inspect the 24 px PNGs on light, dark, gray and green backgrounds.

The generator writes truecolor PNGs with 8 bits per RGBA channel. The PNGs have no indexed palette.
Use the full SVG for large previews. Keep all gradient definitions inside each SVG.

## Export and check

Run these commands from the repository root in a Python 3.12 virtual environment.
The Python packages are only necessary for icon development.

```sh
python -m pip install resvg-py==0.5.0 Pillow==11.3.0
python scripts/icons/generate.py
python scripts/icons/generate.py --check
```

The last command reads the files without changing them.
It checks the resource paths, file names, dimensions, transparency, clipping and duplicate images.
It also compares each PNG with the pixels from its SVG.

Commit each changed SVG with its PNG. Update the [component overview](../../graphics/overview_img.png) when the icons change.

## Grasshopper 2 icons

Keep the full-color SVGs for Grasshopper 1. For a Rhino 9 port, reuse their geometry and prepare separate resources.[1][2]
The standard layout sets `IconSize` to 24 and `IconPadding` to 2.[3]
The padding belongs to the layout. The transparent border above is an igMesh export rule.

### Native vector icons

1. Load Grasshopper 2 with `GH2`. Run `GH2IconSetup` in Rhino.[1]
2. Draw or select the curves. Assign edges and fills in the **GH2 Icon** panel.[1]
3. Select color roles for the active theme. Save the preview as a `.ghicon` file.[1]
4. Give the file the same name as the component class. Embed it as a resource.[1][4]

For example, if the class stays `IGM_heat_geodesic_dist`, use `IGM_heat_geodesic_dist.ghicon`.
Grasshopper 2 can load this resource automatically. The plug-in icon needs a separate assignment.[1]
For continuous gradients, evaluate `VectorIcon` with the linear and radial overloads of `Fill.Make`.[5][6]
Check the color stops in Rhino before you replace a multicolor field.

### Theme colors in SVG files

The current `SvgIcon` importer skips gradient definitions. It can display an unsupported `url(#...)` paint in deep pink.[2]
Use a separate SVG with flat fills and roles such as `gh:InputLight` and `gh:Analysis`.[2]
Use a `viewBox` that starts at `0 0`. Convert arcs to Bézier curves and apply transforms to the coordinates.[2]
Avoid masks and clipping paths.[2]

Embed the role SVG. In `IconInternal`, call `Grasshopper2.UI.Icon.Vector.SvgIcon.FromResource` with the assembly and a unique file name.[1][2]
For example, use `meshHeatGeodesic.svg` if that name occurs only once in the assembly.
Check both themes in Rhino 9. Compilation alone cannot verify how the importer draws the icon.

## Sources

[1] https://developer.rhino3d.com/guides/grasshopper2/getting-started
[2] https://developer.rhino3d.com/api/gh2/type/grasshopper2.ui.icon.vector.svgicon
[3] https://developer.rhino3d.com/api/gh2/type/grasshopper2.doc.attributes.standardlayout
[4] https://developer.rhino3d.com/guides/grasshopper2/migrating-components-to-gh2
[5] https://developer.rhino3d.com/api/gh2/type/grasshopper2.ui.icon.vector.vectoricon
[6] https://developer.rhino3d.com/api/gh2/type/grasshopper2.ui.icon.vector.fill