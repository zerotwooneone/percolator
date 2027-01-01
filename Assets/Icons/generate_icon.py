#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = [
#     "pillow>=10.0.0",
# ]
# ///
"""Convert an image (e.g. PNG) into a multi-size Windows .ico file.

Usage:  uv run generate_icon.py <input_image> [output_ico] [--sizes 16 24 32 48 64 128 256]
"""

import argparse
import sys
from pathlib import Path
from PIL import Image

# Standard Windows / Avalonia multi-frame icon sizes
DEFAULT_ICO_SIZES: list[int] = [16, 24, 32, 48, 64, 128, 256]
MAX_ICO_SIZE = 256


def to_square_rgba(img: Image.Image) -> Image.Image:
    """Convert image to RGBA and pad onto a transparent square canvas if non-square."""
    rgba = img.convert("RGBA")
    w, h = rgba.size
    if w == h:
        return rgba

    side = max(w, h)
    canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    canvas.paste(rgba, ((side - w) // 2, (side - h) // 2), rgba)
    return canvas


def convert_to_ico(input_path: Path, output_path: Path, sizes: list[int]) -> list[tuple[int, int]]:
    """Convert input_path to a multi-size Windows .ico file at output_path."""
    ico_sizes = [(s, s) for s in sorted(set(sizes))]
    max_size = max(sizes)

    with Image.open(input_path) as src:
        master = to_square_rgba(src)
        if master.width < max_size:
            master = master.resize((max_size, max_size), Image.Resampling.LANCZOS)

        output_path.parent.mkdir(parents=True, exist_ok=True)
        master.save(output_path, format="ICO", sizes=ico_sizes)

    return ico_sizes


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Convert an image (PNG, etc.) into a multi-size Windows .ico file."
    )
    parser.add_argument(
        "input",
        type=Path,
        help="Input image file path (e.g. icon.png)",
    )
    parser.add_argument(
        "output",
        nargs="?",
        type=Path,
        default=None,
        help="Output .ico file path (default: <input_stem>.ico next to input)",
    )
    parser.add_argument(
        "--sizes",
        type=int,
        nargs="+",
        default=DEFAULT_ICO_SIZES,
        help=f"Icon pixel sizes to include, 1..{MAX_ICO_SIZE} (default: {' '.join(map(str, DEFAULT_ICO_SIZES))})",
    )
    return parser.parse_args()


def main() -> None:
    args = parse_args()

    input_path: Path = args.input
    if not input_path.is_file():
        print(f"Error: input file not found: {input_path}", file=sys.stderr)
        sys.exit(1)

    for s in args.sizes:
        if not (1 <= s <= MAX_ICO_SIZE):
            print(f"Error: icon size must be between 1 and {MAX_ICO_SIZE}, got {s}", file=sys.stderr)
            sys.exit(1)

    output_path: Path = args.output if args.output is not None else input_path.with_suffix(".ico")
    ico_sizes = convert_to_ico(input_path, output_path, args.sizes)

    size_list = ", ".join(f"{w}x{h}" for w, h in ico_sizes)
    print(f"Generated {output_path} ({len(ico_sizes)} sizes: {size_list})")


if __name__ == "__main__":
    main()
