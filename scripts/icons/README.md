# Grasshopper component icons

Edit the [SVG files](../../graphics/icons). Each file name matches a key in `igm/Properties/Resources.resx`.
The generator writes the corresponding PNG to `igm/Properties/icons`.
It leaves both `pluginIcon.png` files and the original Illustrator file unchanged.

## Design rules

- Use a transparent 24 × 24 canvas. Keep the outer pixel on all four sides clear.
- Use rounded joins, 1.4 px outlines and 1 px interior lines. Make important marks at least 2 px wide.
- Use dark outlines (`#153843`) and light blue faces (`#DCECF2`, `#92CBE2`).
- Mark the selected geometry or result in orange (`#FF8A36`). Use blue for direction and contrast.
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
