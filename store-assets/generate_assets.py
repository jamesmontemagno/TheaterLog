#!/usr/bin/env python3
"""Generate TheaterLog App Store screenshot compositions and original brand art."""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parent
SOURCES = ROOT / "source-captures"
OUT = ROOT

GOLD = (255, 194, 92)
INK = (7, 9, 15)
WHITE = (250, 247, 241)
MUTED = (166, 169, 179)
GEORGIA = "/System/Library/Fonts/Supplemental/Georgia.ttf"
GEORGIA_BOLD = "/System/Library/Fonts/Supplemental/Georgia Bold.ttf"
ARIAL = "/System/Library/Fonts/Supplemental/Arial.ttf"
ARIAL_BOLD = "/System/Library/Fonts/Supplemental/Arial Bold.ttf"

SCREENS = [
    ("01-private-circle", "iphone-circle", "ipad-circle",
     "Your movie nights,\nmade memorable.",
     "A private circle turns movie nights into shared memories."),
    ("02-friends-reactions", "iphone-circle-detail", "ipad-detail",
     "See what your friends loved.",
     "Ratings, reactions and reviews from your circle."),
    ("03-log-a-viewing", "iphone-log-form", "ipad-log-form",
     "Make every viewing a memory.",
     "Log a movie night, at the cinema or at home."),
    ("04-personal-diary", "iphone-diary", "ipad-diary",
     "A diary of every movie night.",
     "Keep your personal movie story close."),
    ("05-find-your-next-film", "iphone-discover", "ipad-discover",
     "The next movie night starts here.",
     "Discover something great to watch together."),
]


def font(path: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(path, size=size)


def gradient(size: tuple[int, int], top: tuple[int, int, int] = (13, 14, 23),
             bottom: tuple[int, int, int] = INK) -> Image.Image:
    width, height = size
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(height):
        t = y / max(1, height - 1)
        eased = t * t * (3 - 2 * t)
        color = tuple(round(a + (b - a) * eased) for a, b in zip(top, bottom))
        draw.line((0, y, width, y), fill=color)
    return image


def add_glow(image: Image.Image, center: tuple[int, int], radius: int,
             color: tuple[int, int, int], strength: int = 50) -> None:
    width, height = image.size
    scale = min(1.0, 900 / max(width, height))
    small_size = (max(1, round(width * scale)), max(1, round(height * scale)))
    glow = Image.new("RGBA", small_size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(glow)
    cx, cy = round(center[0] * scale), round(center[1] * scale)
    r = max(1, round(radius * scale))
    for step in range(18, 0, -1):
        fraction = step / 18
        alpha = round(strength * (1 - fraction) ** 1.55)
        radius_at_step = round(r * fraction)
        draw.ellipse((cx - radius_at_step, cy - radius_at_step,
                      cx + radius_at_step, cy + radius_at_step),
                     fill=(*color, alpha))
    glow = glow.resize(image.size, Image.Resampling.BILINEAR)
    image.alpha_composite(glow)


def text_width(draw: ImageDraw.ImageDraw, text: str, font_obj: ImageFont.FreeTypeFont) -> float:
    return draw.textlength(text, font=font_obj)


def wrap_text(draw: ImageDraw.ImageDraw, text: str, font_obj: ImageFont.FreeTypeFont,
              max_width: int) -> list[str]:
    lines: list[str] = []
    for paragraph in text.split("\n"):
        words = paragraph.split()
        line = ""
        for word in words:
            candidate = f"{line} {word}".strip()
            if line and text_width(draw, candidate, font_obj) > max_width:
                lines.append(line)
                line = word
            else:
                line = candidate
        lines.append(line)
    return lines


def draw_wrapped(draw: ImageDraw.ImageDraw, text: str, xy: tuple[int, int],
                 font_obj: ImageFont.FreeTypeFont, fill: tuple[int, int, int],
                 max_width: int, line_spacing: int) -> int:
    x, y = xy
    for line in wrap_text(draw, text, font_obj, max_width):
        draw.text((x, y), line, font=font_obj, fill=fill, stroke_width=0)
        y += line_spacing
    return y


def draw_ticket(draw: ImageDraw.ImageDraw, x: int, y: int, size: int) -> None:
    radius = size * 0.16
    draw.rounded_rectangle((x, y, x + size, y + size * 0.66),
                           radius=radius, fill=GOLD)
    draw.ellipse((x - size * 0.055, y + size * 0.22,
                  x + size * 0.12, y + size * 0.39), fill=INK)
    draw.ellipse((x + size * 0.88, y + size * 0.22,
                  x + size * 1.055, y + size * 0.39), fill=INK)
    draw.line((x + size * 0.5, y + size * 0.12,
               x + size * 0.5, y + size * 0.54),
              fill=(132, 87, 39), width=max(2, size // 35))


def load_clean_capture(stem: str, crop_top: int, size: tuple[int, int]) -> Image.Image:
    source = Image.open(SOURCES / f"{stem}.png").convert("RGB")
    if source.width > source.height:
        raise ValueError(f"{stem} must be a portrait capture, got {source.size}")
    clean = source.crop((0, crop_top, source.width, source.height))
    clean.thumbnail(size, Image.Resampling.LANCZOS)
    return clean


def screenshot_composition(device: str, source_name: str, title: str,
                           subtitle: str, size: tuple[int, int]) -> Image.Image:
    width, height = size
    canvas = gradient(size)
    canvas = canvas.convert("RGBA")
    add_glow(canvas, (round(width * 0.84), round(height * 0.46)),
             round(width * 0.43), (106, 60, 24), 43)
    draw = ImageDraw.Draw(canvas)

    scale = width / (1206 if device == "iphone" else 2064)
    left = round(width * 0.075)
    draw_ticket(draw, left, round(height * 0.054), round(42 * scale))
    draw.text((left + round(58 * scale), round(height * 0.053)),
              "THEATERLOG", font=font(ARIAL_BOLD, round(24 * scale)),
              fill=GOLD, spacing=0)
    draw.text((left, round(height * 0.113)),
              "THE GOOD STUFF, TOGETHER",
              font=font(ARIAL_BOLD, round((17 if device == "iphone" else 20) * scale)),
              fill=GOLD)

    title_font = font(GEORGIA_BOLD, round((66 if device == "iphone" else 76) * scale))
    subtitle_font = font(ARIAL, round((26 if device == "iphone" else 31) * scale))
    copy_width = round(width * (0.83 if device == "iphone" else 0.88))
    title_y = round(height * (0.148 if device == "iphone" else 0.15))
    line_spacing = round((78 if device == "iphone" else 91) * scale)
    after_title = draw_wrapped(draw, title, (left, title_y), title_font,
                               WHITE, copy_width, line_spacing)
    subtitle_y = after_title + round((13 if device == "iphone" else 18) * scale)
    subtitle_bottom = draw_wrapped(draw, subtitle, (left, subtitle_y), subtitle_font,
                                   MUTED, copy_width, round((36 if device == "iphone" else 42) * scale))

    if device == "iphone":
        frame_width = round(width * 0.84)
        frame_height = round(height * 0.70)
        frame_x = (width - frame_width) // 2
        frame_y = max(round(height * 0.29), subtitle_bottom + round(60 * scale))
        frame_y = min(frame_y, height - frame_height - round(height * 0.025))
        crop_top = 340
        inner_inset = round(15 * scale)
        corner = round(56 * scale)
    else:
        frame_width = round(width * 0.72)
        frame_height = round(height * 0.68)
        frame_x = (width - frame_width) // 2
        frame_y = max(round(height * 0.27), subtitle_bottom + round(45 * scale))
        frame_y = min(frame_y, height - frame_height - round(height * 0.025))
        crop_top = 280
        inner_inset = round(18 * scale)
        corner = round(54 * scale)

    draw.rounded_rectangle((frame_x - inner_inset, frame_y - inner_inset,
                            frame_x + frame_width + inner_inset,
                            frame_y + frame_height + inner_inset),
                           radius=corner + inner_inset,
                           fill=(3, 4, 8, 255), outline=(71, 61, 47, 255),
                           width=max(2, round(2 * scale)))
    screenshot = load_clean_capture(source_name, crop_top,
                                    (frame_width, frame_height))
    screenshot_rgba = screenshot.convert("RGBA")
    mask = Image.new("L", screenshot_rgba.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, screenshot.width - 1, screenshot.height - 1),
        radius=corner, fill=255)
    screenshot_x = frame_x + (frame_width - screenshot.width) // 2
    screenshot_y = frame_y + (frame_height - screenshot.height) // 2
    canvas.paste(screenshot_rgba, (screenshot_x, screenshot_y), mask)
    return canvas.convert("RGB")


def save_png(image: Image.Image, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    image.save(destination, format="PNG", optimize=True)


def marketing_art(size: tuple[int, int]) -> Image.Image:
    width, height = size
    canvas = gradient(size, (16, 17, 28), (5, 7, 12)).convert("RGBA")
    add_glow(canvas, (round(width * 0.78), round(height * 0.48)),
             round(height * 0.8), (119, 67, 22), 67)

    # Original stage-light geometry, rather than third-party film artwork.
    light = Image.new("RGBA", size, (0, 0, 0, 0))
    light_draw = ImageDraw.Draw(light)
    light_draw.polygon([(round(width * 0.56), 0), (round(width * 0.76), 0),
                        (round(width * 0.94), height), (round(width * 0.66), height)],
                       fill=(255, 196, 92, 13))
    light_draw.ellipse((round(width * 0.64), round(height * 0.22),
                        round(width * 0.94), round(height * 0.76)),
                       outline=(255, 194, 92, 48), width=max(2, height // 360))
    light_draw.ellipse((round(width * 0.69), round(height * 0.29),
                        round(width * 0.89), round(height * 0.69)),
                       outline=(255, 194, 92, 32), width=max(2, height // 500))
    canvas = Image.alpha_composite(canvas, light)
    draw = ImageDraw.Draw(canvas)

    ticket_size = round(height * 0.15)
    ticket_x = round(width * 0.77)
    ticket_y = round(height * 0.36)
    for i, angle in enumerate((-15, -3, 10)):
        tile = Image.new("RGBA", (ticket_size + 30, round(ticket_size * 0.86)), (0, 0, 0, 0))
        tile_draw = ImageDraw.Draw(tile)
        draw_ticket(tile_draw, 12, 12, ticket_size)
        tile = tile.rotate(angle, resample=Image.Resampling.BICUBIC, expand=False)
        canvas.alpha_composite(tile, (ticket_x + i * round(ticket_size * 0.28),
                                      ticket_y + i * round(ticket_size * 0.11)))

    draw = ImageDraw.Draw(canvas)
    margin = round(width * 0.09)
    draw_ticket(draw, margin, round(height * 0.18), round(height * 0.12))
    text_x = margin + round(height * 0.17)
    draw.text((text_x, round(height * 0.175)), "THEATERLOG",
              font=font(ARIAL_BOLD, round(height * 0.057)), fill=GOLD)
    draw.text((margin, round(height * 0.36)), "The good stuff,",
              font=font(GEORGIA_BOLD, round(height * 0.11)), fill=WHITE)
    draw.text((margin, round(height * 0.49)), "together.",
              font=font(GEORGIA_BOLD, round(height * 0.11)), fill=WHITE)
    draw.text((margin, round(height * 0.68)),
              "A private circle turns movie nights into shared memories.",
              font=font(ARIAL, round(height * 0.041)), fill=MUTED)
    draw.text((margin, round(height * 0.83)),
              "A PRIVATE MOVIE DIARY  •  YOUR CIRCLE  •  EVERY VIEWING",
              font=font(ARIAL_BOLD, round(height * 0.022)), fill=GOLD)
    return canvas.convert("RGB")


def generate_screens() -> None:
    targets = {
        "iphone-6.3": (1206, 2622),
        "iphone-6.1": (1179, 2556),
        "ipad-13": (2064, 2752),
        "ipad-12.9": (2048, 2732),
    }
    previews: list[tuple[str, Image.Image]] = []
    for slug, iphone_capture, ipad_capture, title, subtitle in SCREENS:
        for device, source in (("iphone", iphone_capture), ("ipad", ipad_capture)):
            for folder, size in targets.items():
                if not folder.startswith(device):
                    continue
                image = screenshot_composition(device, source, title, subtitle, size)
                save_png(image, OUT / "app-store" / folder / f"{slug}.png")
                if folder in ("iphone-6.3", "ipad-13"):
                    preview = image.copy()
                    preview.thumbnail((360, 780), Image.Resampling.LANCZOS)
                    previews.append((f"{folder} · {slug}", preview))
    columns = 4
    cell_width, cell_height = 380, 830
    rows = math.ceil(len(previews) / columns)
    sheet = Image.new("RGB", (columns * cell_width, rows * cell_height), "#10121b")
    draw = ImageDraw.Draw(sheet)
    for index, (label, image) in enumerate(previews):
        x = (index % columns) * cell_width + 10
        y = (index // columns) * cell_height + 32
        draw.text((x, y - 22), label, font=font(ARIAL_BOLD, 16), fill=WHITE)
        sheet.paste(image, (x, y))
    sheet.save(OUT / "app-store-preview.jpg", format="JPEG", quality=91, optimize=True)


def generate_brand_assets() -> None:
    for filename, size in (
        ("product-page/header-5244x2950.png", (5244, 2950)),
        ("product-page/header-3840x1646.png", (3840, 1646)),
    ):
        save_png(marketing_art(size), OUT / filename)
    for filename, size in (
        ("search-art/search-5244x2950.png", (5244, 2950)),
        ("search-art/search-3840x2560.png", (3840, 2560)),
        ("search-art/search-1920x1280.png", (1920, 1280)),
    ):
        save_png(marketing_art(size), OUT / filename)


if __name__ == "__main__":
    generate_screens()
    generate_brand_assets()
    print("Generated App Store screenshots, product-page headers, and search art.")
