"""Rasterize the SVG icons in this folder into Unity-ready PNG variants.

If resvg-py or Pillow is missing, the script asks before installing them with pip.

Filename forms:
    wfIcon.svg             -> wfIcon-light.png, wfIcon-dark.png, wfIcon.png
    wfIcon-24.svg          -> wfIcon-light.png, wfIcon-dark.png, wfIcon.png
    wfIcon-LDC-24.svg      -> wfIcon-light.png, wfIcon-dark.png, wfIcon.png

L recolors visible pixels white, D recolors them black, and C preserves colors.
"""

from __future__ import annotations

from io import BytesIO
import importlib
import os
from pathlib import Path
import subprocess
import sys

DEFAULT_SIZE = 16
INCLUDE_SIZE_IN_OUTPUT_FILENAMES = False
LIGHT_TARGET = "L"
DARK_TARGET = "D"
COLOR_TARGET = "C"
TARGETS = frozenset((LIGHT_TARGET, DARK_TARGET, COLOR_TARGET))
DEFAULT_TARGETS = TARGETS
LIGHT_FILENAME_SUFFIX = "-light"
DARK_FILENAME_SUFFIX = "-dark"
LIGHT_RGB = (255, 255, 255)
DARK_RGB = (20, 20, 20)
SVG_DIRECTORY = Path(__file__).resolve().parent
os.chdir(SVG_DIRECTORY)


def wait_for_close() -> None:
    try:
        input("\nPress Enter to close this window...")
    except EOFError:
        pass


def load_rendering_libraries():
    resvg_module = importlib.import_module("resvg_py")
    image_module = importlib.import_module("PIL.Image")
    return resvg_module, image_module


try:
    resvg, Image = load_rendering_libraries()
except (ImportError, OSError) as error:
    try:
        import tkinter as tk
        from tkinter import messagebox
    except ImportError:
        print(f"Could not load SVG rendering dependency: {error}")
        print("Install the required packages with: python -m pip install resvg_py pillow")
        wait_for_close()
        raise SystemExit(1)

    dialog_root = tk.Tk()
    dialog_root.withdraw()
    dialog_root.attributes("-topmost", True)
    install_confirmed = messagebox.askyesno(
        "WorldFlow SVG Icon Renderer",
        "The required SVG rendering packages could not be imported.\n\n"
        "Install the required Python packages now with pip?",
        parent=dialog_root,
    )
    dialog_root.destroy()

    if not install_confirmed:
        print("Python dependency installation was cancelled.")
        wait_for_close()
        raise SystemExit(1)

    install_result = subprocess.run(
        [sys.executable, "-m", "pip", "install", "resvg_py", "pillow"],
        cwd=SVG_DIRECTORY,
        check=False,
    )
    if install_result.returncode != 0:
        print("pip could not install the SVG rendering dependencies.")
        wait_for_close()
        raise SystemExit(install_result.returncode)

    try:
        resvg, Image = load_rendering_libraries()
    except (ImportError, OSError) as error:
        print(f"The dependencies were installed, but could not be imported: {error}")
        wait_for_close()
        raise SystemExit(1)


def parse_filename(svg_path: Path) -> tuple[str, set[str], int]:
    parts = svg_path.stem.split("-")
    name = parts[0]
    targets = set(DEFAULT_TARGETS)
    size = DEFAULT_SIZE

    if len(parts) == 1:
        return name, targets, size

    if parts[-1].isdigit():
        size = int(parts.pop())
        if size <= 0:
            raise ValueError(f"Icon size must be positive: {svg_path.name}")

    if len(parts) == 1:
        return name, targets, size

    if len(parts) != 2 or not parts[1] or any(target not in TARGETS for target in parts[1]):
        raise ValueError(
            f"Expected NAME[-LDC][-SIZE].svg with L, D, and/or C targets: {svg_path.name}"
        )

    targets = set(parts[1])
    return name, targets, size


def recolor(image: Image.Image, rgb: tuple[int, int, int]) -> Image.Image:
    rgba = image.convert("RGBA")
    recolored = Image.new("RGBA", rgba.size, rgb + (0,))
    recolored.putalpha(rgba.getchannel("A"))
    return recolored


def render(svg_path: Path) -> list[Path]:
    name, targets, size = parse_filename(svg_path)
    png_bytes = resvg.svg_to_bytes(
        svg_string=svg_path.read_text(encoding="utf-8"),
        width=size,
        height=size,
    )

    with Image.open(BytesIO(png_bytes)) as source:
        image = source.convert("RGBA")

    outputs = []
    size_suffix = f"-{size}" if INCLUDE_SIZE_IN_OUTPUT_FILENAMES else ""
    variants = (
        (LIGHT_TARGET, f"{name}{size_suffix}{LIGHT_FILENAME_SUFFIX}.png", LIGHT_RGB),
        (DARK_TARGET, f"{name}{size_suffix}{DARK_FILENAME_SUFFIX}.png", DARK_RGB),
        (COLOR_TARGET, f"{name}{size_suffix}.png", None),
    )

    for target, filename, rgb in variants:
        if target not in targets:
            continue

        output_path = SVG_DIRECTORY / filename
        output = image if rgb is None else recolor(image, rgb)
        output.save(output_path, format="PNG")
        outputs.append(output_path)

    return outputs


def main() -> None:
    svg_paths = sorted(SVG_DIRECTORY.glob("*.svg"))
    if not svg_paths:
        print(f"No SVG files found in {SVG_DIRECTORY}")
        return

    for svg_path in svg_paths:
        for output_path in render(svg_path):
            print(output_path.name)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(f"SVG rendering failed: {error}", file=sys.stderr)
        wait_for_close()
        raise SystemExit(1) from error

    wait_for_close()
