# Grasshopper component icons

Edit the [SVG files](../../graphics/icons). Each file name matches a key in `igm/Properties/Resources.resx`.
The generator writes the corresponding PNG to `igm/Properties/icons`.
It leaves both `pluginIcon.png` files and the original Illustrator file unchanged.

## Design rules

- Use a transparent 24 × 24 canvas. Keep the outer pixel on all four sides clear.
- Use rounded joins, 1.5 px outlines and 1 px interior lines. Make important marks at least 2 px wide.
- Use dark outlines (`#142F41`) and light blue faces (`#E0F0FA`, `#79BFE5`).
- Use orange (`#FF782F`) for selected geometry and blue (`#4AA9D9`) for normals.
- Use warm and cool bands for scalar fields. Use distinct curves for isolines.
- Keep the axis colors for the plane display. Distinguish related functions by shape and direction.
- Use paths and simple shapes. Avoid text labels, gradients and shadows.
- Inspect each icon at 24 px on light, dark, gray and green backgrounds.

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
