"""Export Clutch's full-size transparent HEIC sequences for WPF as optimized PNG8+alpha frames.

Development only:
  uv run --with pillow --with imagequant --with pyoxipng python scripts/convert-support-assets.py --optimize-existing
  uv run --with pillow --with pillow-heif --with imagequant --with pyoxipng python scripts/convert-support-assets.py D:/project/Clutch
Normal builds use the checked-in PNGs.
"""

import argparse
import hashlib
import io
import json
import shutil
from pathlib import Path

from PIL import Image
import imagequant
import oxipng


def save_optimized_png(frame: Image.Image, destination: Path) -> None:
    rgba = frame.convert("RGBA")
    if rgba.getchannel("A").getextrema()[0] != 0:
        raise ValueError(f"Every frame must preserve a transparent canvas: {destination}")
    quantized = imagequant.quantize_pil_image(
        rgba, dithering_level=0.0, max_colors=128, min_quality=0, max_quality=100
    )
    buffer = io.BytesIO()
    quantized.save(buffer, format="PNG", compress_level=6)
    optimized = oxipng.optimize_from_memory(
        buffer.getvalue(), level=4, strip=oxipng.StripChunks.safe()
    )
    destination.write_bytes(optimized)


def optimize_existing(output: Path) -> None:
    metadata = json.loads((output / "frames.json").read_text(encoding="utf-8"))
    before_bytes = 0
    after_bytes = 0
    for clip in ("A", "B"):
        clip_dir = output / clip
        expected = metadata["clips"][clip]
        expected_size = (expected["width"], expected["height"])
        files = sorted(clip_dir.glob("*.png"))
        if len(files) != expected["frames"]:
            raise ValueError(
                f"Clip {clip} expected {expected['frames']} frames, found {len(files)}."
            )
        for frame_path in files:
            before_bytes += frame_path.stat().st_size
            with Image.open(frame_path) as image:
                if image.size != expected_size:
                    raise ValueError(
                        f"Frame {frame_path} has size {image.size}, expected {expected_size}."
                    )
                save_optimized_png(image, frame_path)
            after_bytes += frame_path.stat().st_size
        print(f"Optimized clip {clip}: {len(files)} frames")
    shutil.copyfile(output / "A" / f"{metadata['clips']['A']['frames'] - 1:03}.png", output / "happy.png")
    shutil.copyfile(output / "B" / "000.png", output / "thanks.png")
    print(
        f"Total clip size: {before_bytes / 1048576:.2f} MiB -> {after_bytes / 1048576:.2f} MiB "
        f"({after_bytes / before_bytes * 100:.1f}%)"
    )


def export_from_clutch(clutch: Path, output: Path) -> None:
    import pillow_heif

    source = clutch / "Clutch"
    pillow_heif.register_heif_opener()
    metadata = {"fps": 24, "clips": {}}
    canvas = None
    for clip in ("A", "B"):
        original = source / "Mascot" / f"Mascot{clip}.heic"
        destination = output / clip
        destination.mkdir(exist_ok=True)
        with Image.open(original) as sequence:
            if canvas is not None and sequence.size != canvas:
                raise ValueError("Both clips must share the original canvas.")
            canvas = sequence.size
            for index in range(sequence.n_frames):
                sequence.seek(index)
                frame = sequence.convert("RGBA")
                if frame.size != canvas:
                    raise ValueError("Every frame must preserve the original canvas.")
                save_optimized_png(frame, destination / f"{index:03}.png")
            metadata["clips"][clip] = {
                "frames": sequence.n_frames,
                "width": canvas[0],
                "height": canvas[1],
                "sourceSha256": hashlib.sha256(original.read_bytes()).hexdigest(),
            }
            shutil.copyfile(
                destination / (f"{sequence.n_frames - 1:03}.png" if clip == "A" else "000.png"),
                output / ("happy.png" if clip == "A" else "thanks.png"),
            )
        print(f"Clip {clip}: {metadata['clips'][clip]}")
    for asset, filename in (
        ("WeChatQRCode", "wechat.jpg"),
        ("AlipayQRCode", "alipay.jpg"),
        ("PayPalQRCode", "paypal.png"),
    ):
        shutil.copyfile(source / "Assets.xcassets" / f"{asset}.imageset" / filename, output / filename)
    (output / "frames.json").write_text(json.dumps(metadata, indent=2) + "\n", encoding="utf-8")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("clutch", type=Path, nargs="?", help="Path to the Clutch repository")
    parser.add_argument(
        "--optimize-existing",
        action="store_true",
        help="Re-compress the existing checked-in PNG frames in place.",
    )
    args = parser.parse_args()
    output = Path(__file__).resolve().parents[1] / "src/KotobaSenpai.App/Assets/Support"
    output.mkdir(parents=True, exist_ok=True)
    if args.optimize_existing:
        optimize_existing(output)
        return
    if args.clutch is None:
        parser.error("Provide the Clutch repository path or pass --optimize-existing.")
    export_from_clutch(args.clutch, output)


if __name__ == "__main__":
    main()
