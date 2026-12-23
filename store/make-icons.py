#!/usr/bin/env python3
"""Regenerate the MSIX / Store tile images from app.ico.

Usage:  python store/make-icons.py
Requires Pillow (pip install pillow).

Outputs into store/assets (shipped inside the MSIX package) and
store/listing (Store listing logo, uploaded in Partner Center).
"""
import os
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
SRC = os.path.join(ROOT, "app.ico")
ASSETS = os.path.join(HERE, "assets")
LISTING = os.path.join(HERE, "listing")

# name -> (width, height, icon_fraction)
TILES = {
    "StoreLogo.png": (50, 50, 0.92),
    "Square44x44Logo.png": (44, 44, 0.92),
    "Square150x150Logo.png": (150, 150, 0.72),
    "Wide310x150Logo.png": (310, 150, 0.64),
}

# Android-style target sizes Windows asks for in the taskbar / start list
TARGET_SIZES = [16, 24, 32, 48, 256]


def icon(size):
    im = Image.open(SRC).convert("RGBA")
    # the .ico has a 256px frame; use the largest one
    if hasattr(im, "ico") and im.ico.sizes():
        best = max(im.ico.sizes(), key=lambda s: s[0])
        im = Image.open(SRC)
        im.size = best
        im = im.convert("RGBA")
    return im.resize((size, size), Image.LANCZOS)


def tile(w, h, frac):
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    s = int(min(w, h) * frac)
    ic = icon(s)
    canvas.paste(ic, ((w - s) // 2, (h - s) // 2), ic)
    return canvas


def main():
    os.makedirs(ASSETS, exist_ok=True)
    os.makedirs(LISTING, exist_ok=True)
    for name, (w, h, frac) in TILES.items():
        tile(w, h, frac).save(os.path.join(ASSETS, name))
        print("wrote", os.path.join("store", "assets", name), (w, h))
    for s in TARGET_SIZES:
        name = "Square44x44Logo.targetsize-%d.png" % s
        icon(s).save(os.path.join(ASSETS, name))
        print("wrote", os.path.join("store", "assets", name), (s, s))
    # Store listing logo uploaded in Partner Center
    tile(300, 300, 0.72).save(os.path.join(LISTING, "StoreLogo-300x300.png"))
    print("wrote", os.path.join("store", "listing", "StoreLogo-300x300.png"), (300, 300))


if __name__ == "__main__":
    main()
