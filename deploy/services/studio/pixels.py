# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
The node studio's picture work that needs no model (Pillow, on the CPU): sizes, crops, turns,
colour, filters, two pictures into one, a grid, a frame and words on a picture.

    apply(op, pictures, params) -> a PIL image (RGB, or RGBA where something is see-through)
"""
from __future__ import annotations

from PIL import Image, ImageChops, ImageColor, ImageDraw, ImageEnhance, ImageFilter, ImageFont, ImageOps

MAX_OUT = 8192
RESAMPLE = Image.Resampling.LANCZOS


class Bad(ValueError):
    """What was asked cannot be done; its words are for the person."""


def _number(params: dict, key: str, default: float, least: float, most: float) -> float:
    try:
        value = float(params.get(key) or default)
    except (TypeError, ValueError):
        raise Bad(f"{key} is a number.") from None
    return min(max(value, least), most) if value == value else default


def _colour(params: dict, key: str, default: str) -> tuple[int, int, int]:
    try:
        return ImageColor.getrgb(str(params.get(key) or default))[:3]
    except ValueError:
        raise Bad(f"{key} is a colour such as #ffffff.") from None


def _sized(width: float, height: float) -> tuple[int, int]:
    w, h = max(1, round(width)), max(1, round(height))
    if w > MAX_OUT or h > MAX_OUT:
        raise Bad(f"The result would be larger than {MAX_OUT} pixels a side.")
    return w, h


def _alpha(image: Image.Image) -> Image.Image | None:
    return image.getchannel("A") if image.mode == "RGBA" else None


def _with_alpha(rgb: Image.Image, alpha: Image.Image | None) -> Image.Image:
    if alpha is None:
        return rgb
    out = rgb.convert("RGB").copy()
    out.putalpha(alpha)
    return out


def resize(image: Image.Image, params: dict) -> Image.Image:
    w, h = image.size
    width, height = _number(params, "width", 0, 0, MAX_OUT), _number(params, "height", 0, 0, MAX_OUT)
    if width and height:
        if params.get("fit") == "cover":
            return ImageOps.fit(image, _sized(width, height), RESAMPLE)
        if params.get("fit") == "contain":
            return ImageOps.contain(image, _sized(width, height), RESAMPLE)
        return image.resize(_sized(width, height), RESAMPLE)
    if width:
        return image.resize(_sized(width, h * width / w), RESAMPLE)
    if height:
        return image.resize(_sized(w * height / h, height), RESAMPLE)
    scale = _number(params, "scale", 0.5, 0.05, 8)
    return image.resize(_sized(w * scale, h * scale), RESAMPLE)


SHAPES = {"1:1": 1.0, "16:9": 16 / 9, "9:16": 9 / 16, "4:3": 4 / 3, "3:4": 3 / 4, "3:2": 3 / 2, "2:3": 2 / 3, "21:9": 21 / 9}


def crop(image: Image.Image, params: dict) -> Image.Image:
    w, h = image.size
    shape = SHAPES.get(str(params.get("shape") or "1:1"), 1.0)
    keep = _number(params, "keep", 1, 0.1, 1)
    cw, ch = (h * shape, h) if w / h > shape else (w, w / shape)
    cw, ch = max(1, round(cw * keep)), max(1, round(ch * keep))
    across = _number(params, "across", 0.5, 0, 1)
    down = _number(params, "down", 0.5, 0, 1)
    x, y = round((w - cw) * across), round((h - ch) * down)
    return image.crop((x, y, x + cw, y + ch))


def rotate(image: Image.Image, params: dict) -> Image.Image:
    angle = _number(params, "angle", 90, -360, 360)
    turned = image.convert("RGBA").rotate(-angle, resample=Image.Resampling.BICUBIC, expand=True)
    _sized(*turned.size)
    # Turned by quarters, nothing is see-through; else its corners are.
    return turned.convert(image.mode) if angle % 90 == 0 else turned


def flip(image: Image.Image, params: dict) -> Image.Image:
    return ImageOps.flip(image) if params.get("way") == "upside down" else ImageOps.mirror(image)


def adjust(image: Image.Image, params: dict) -> Image.Image:
    alpha, out = _alpha(image), image.convert("RGB")
    for key, enhancer in (("brightness", ImageEnhance.Brightness), ("contrast", ImageEnhance.Contrast),
                          ("saturation", ImageEnhance.Color), ("sharpness", ImageEnhance.Sharpness)):
        amount = _number(params, key, 1, 0, 3)
        if amount != 1:
            out = enhancer(out).enhance(amount)
    warmth = _number(params, "warmth", 0, -1, 1)
    if warmth:
        r, g, b = out.split()
        r = r.point(lambda v: min(255, max(0, round(v + 40 * warmth))))
        b = b.point(lambda v: min(255, max(0, round(v - 40 * warmth))))
        out = Image.merge("RGB", (r, g, b))
    return _with_alpha(out, alpha)


def filtered(image: Image.Image, params: dict) -> Image.Image:
    alpha, rgb = _alpha(image), image.convert("RGB")
    name = str(params.get("filter") or "grayscale")
    amount = _number(params, "amount", 0.5, 0, 1)
    if name == "grayscale":
        out = ImageOps.grayscale(rgb).convert("RGB")
    elif name == "sepia":
        out = ImageOps.colorize(ImageOps.grayscale(rgb), black="#1f1208", mid="#a5774f", white="#fff4dd")
    elif name == "invert":
        out = ImageOps.invert(rgb)
    elif name == "blur":
        out = rgb.filter(ImageFilter.GaussianBlur(amount * max(rgb.size) / 100))
    elif name == "sharpen":
        out = rgb.filter(ImageFilter.UnsharpMask(radius=2, percent=round(50 + 250 * amount)))
    elif name == "edges":
        out = rgb.filter(ImageFilter.FIND_EDGES)
    elif name == "emboss":
        out = rgb.filter(ImageFilter.EMBOSS)
    elif name == "posterize":
        out = ImageOps.posterize(rgb, round(5 - 4 * amount) or 1)
    elif name == "pixelate":
        block = max(2, round(amount * max(rgb.size) / 40))
        small = rgb.resize((max(1, rgb.width // block), max(1, rgb.height // block)), Image.Resampling.BILINEAR)
        out = small.resize(rgb.size, Image.Resampling.NEAREST)
    elif name == "vignette":
        mask = Image.radial_gradient("L").resize(rgb.size).point(lambda v: max(0, 255 - round(max(0, v - 90) * amount * 2.2)))
        out = ImageChops.multiply(rgb, Image.merge("RGB", (mask, mask, mask)))
    elif name == "autocontrast":
        out = ImageOps.autocontrast(rgb, cutoff=1)
    else:
        raise Bad(f"There is no filter named {name}.")
    return _with_alpha(out, alpha)


MODES = {
    "normal": lambda a, b: b, "multiply": ImageChops.multiply, "screen": ImageChops.screen, "overlay": ImageChops.overlay,
    "soft light": ImageChops.soft_light, "difference": ImageChops.difference, "lighten": ImageChops.lighter, "darken": ImageChops.darker,
    "add": ImageChops.add,
}


def blend(under: Image.Image, over: Image.Image, params: dict) -> Image.Image:
    a = under.convert("RGB")
    b = ImageOps.fit(over.convert("RGB"), a.size, RESAMPLE)
    mode = MODES.get(str(params.get("mode") or "normal"))
    if mode is None:
        raise Bad("There is no such way of blending.")
    return _with_alpha(Image.blend(a, mode(a, b), _number(params, "opacity", 0.5, 0, 1)), _alpha(under))


def overlay(under: Image.Image, over: Image.Image, params: dict) -> Image.Image:
    base, top = under.convert("RGBA"), over.convert("RGBA")
    width = max(1, round(base.width * _number(params, "size", 0.4, 0.02, 2)))
    top = top.resize(_sized(width, top.height * width / top.width), RESAMPLE)
    opacity = _number(params, "opacity", 1, 0, 1)
    if opacity < 1:
        top.putalpha(top.getchannel("A").point(lambda v: round(v * opacity)))
    at = (round((base.width - top.width) * _number(params, "across", 0.5, 0, 1)), round((base.height - top.height) * _number(params, "down", 0.5, 0, 1)))
    layer = Image.new("RGBA", base.size, (0, 0, 0, 0))
    layer.paste(top, at)
    out = Image.alpha_composite(base, layer)
    return out if under.mode == "RGBA" else out.convert("RGB")


def backdrop(image: Image.Image, params: dict) -> Image.Image:
    base = Image.new("RGBA", image.size, (*_colour(params, "colour", "#ffffff"), 255))
    return Image.alpha_composite(base, image.convert("RGBA")).convert("RGB")


def grid(pictures: list[Image.Image], params: dict) -> Image.Image:
    across = int(_number(params, "across", min(len(pictures), 2), 1, len(pictures)))
    gap = int(_number(params, "gap", 8, 0, 200))
    cell_w, cell_h = pictures[0].size
    most = 2048
    scale = min(1.0, most / max(cell_w, cell_h))
    cell_w, cell_h = max(1, round(cell_w * scale)), max(1, round(cell_h * scale))
    down = (len(pictures) + across - 1) // across
    out = Image.new("RGB", _sized(across * cell_w + (across + 1) * gap, down * cell_h + (down + 1) * gap), _colour(params, "colour", "#ffffff"))
    for i, picture in enumerate(pictures):
        cell = backdrop(picture, params) if picture.mode == "RGBA" else picture.convert("RGB")
        out.paste(ImageOps.fit(cell, (cell_w, cell_h), RESAMPLE), (gap + (i % across) * (cell_w + gap), gap + (i // across) * (cell_h + gap)))
    return out


def frame(image: Image.Image, params: dict) -> Image.Image:
    width = round(min(image.size) * _number(params, "width", 0.05, 0.005, 0.5))
    _sized(image.width + 2 * width, image.height + 2 * width)
    rgb = backdrop(image, params) if image.mode == "RGBA" else image.convert("RGB")
    return ImageOps.expand(rgb, border=width, fill=_colour(params, "colour", "#ffffff"))


PLACES = {"top": 0.04, "middle": 0.5, "bottom": 0.96}


def caption(image: Image.Image, params: dict) -> Image.Image:
    words = str(params.get("words") or "").strip()[:500]
    if not words:
        raise Bad("Say the words to put on the picture.")
    out = image.convert("RGBA")
    size = max(8, round(out.width * _number(params, "size", 0.06, 0.02, 0.3)))
    font = ImageFont.load_default(size)
    draw = ImageDraw.Draw(out)
    lines: list[str] = []
    for part in words.split("\n"):
        line = ""
        for word in part.split(" "):
            joined = f"{line} {word}".strip()
            if line and draw.textlength(joined, font=font) > out.width * 0.92:
                lines.append(line)
                line = word
            else:
                line = joined
        lines.append(line)
    text = "\n".join(lines)
    stroke = max(1, size // 16)
    left, top, right, bottom = draw.multiline_textbbox((0, 0), text, font=font, align="center", stroke_width=stroke)
    place = PLACES.get(str(params.get("place") or "bottom"), 0.96)
    at = ((out.width - (right - left)) / 2 - left, (out.height - (bottom - top)) * place - top)
    colour = _colour(params, "colour", "#ffffff")
    edge = (0, 0, 0) if sum(colour) > 380 else (255, 255, 255)
    draw.multiline_text(at, text, font=font, fill=colour, align="center", stroke_width=stroke, stroke_fill=edge)
    return out if image.mode == "RGBA" else out.convert("RGB")


ONE = {"resize": resize, "crop": crop, "rotate": rotate, "flip": flip, "adjust": adjust, "filter": filtered,
       "backdrop": backdrop, "frame": frame, "caption": caption}
TWO = {"blend": blend, "overlay": overlay}


def apply(op: str, pictures: list[Image.Image], params: dict) -> Image.Image:
    pictures = [p if p.mode in ("RGB", "RGBA") else p.convert("RGBA" if "A" in p.getbands() or "transparency" in p.info else "RGB") for p in pictures]
    if op in ONE and len(pictures) == 1:
        return ONE[op](pictures[0], params)
    if op in TWO and len(pictures) == 2:
        return TWO[op](pictures[0], pictures[1], params)
    if op == "grid" and 2 <= len(pictures) <= 4:
        return grid(pictures, params)
    raise Bad(f"{op} is not something this does with {len(pictures)} picture(s).")
