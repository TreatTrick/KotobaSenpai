# Clutch support assets

Generated from the owner's `Clutch/Mascot/MascotA.heic` and `MascotB.heic`.
Both sequences have **121 frames, 249 × 560 pixels, 24 fps**. Frames are stored as
full-resolution 8-bit palette RGBA PNGs (`libimagequant` 128 colors + `oxipng`) that
retain the original transparent canvas and frame order; they are not resized website
atlases. `frames.json` records source hashes, dimensions and counts.

Regenerate from the repository root (development only):

```powershell
uv run --with pillow --with pillow-heif --with imagequant --with pyoxipng python scripts/convert-support-assets.py D:/project/Clutch
```

Re-optimize the checked-in frames in place:

```powershell
uv run --with pillow --with imagequant --with pyoxipng python scripts/convert-support-assets.py --optimize-existing
```

`happy.png` is the last A frame; `thanks.png` is the first B frame. The three
payment images are unchanged copies of Clutch's original resources. Normal
builds and releases copy these generated files and require no HEIC decoder.
