#!/usr/bin/env python3
"""Generate TheaterLog App Store and Google Play screenshot compositions and original brand art."""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont


ROOT = Path(__file__).resolve().parent
OUT = ROOT / "ios"
SOURCES = OUT / "source-captures"
ANDROID = ROOT / "android"
ANDROID_SOURCES = ANDROID / "source-captures"
APP_ICON = ROOT.parent / "ios" / "App" / "Assets.xcassets" / "AppIcon.appiconset" / "AppIcon.png"

GOLD = (255, 194, 92)
INK = (7, 9, 15)
WHITE = (250, 247, 241)
MUTED = (166, 169, 179)


def system_font(mac_name: str, windows_name: str) -> str:
    """Use the macOS Supplemental font, falling back to the same family from Windows (also via WSL)."""
    for candidate in (Path("/System/Library/Fonts/Supplemental") / mac_name,
                      Path("C:/Windows/Fonts") / windows_name,
                      Path("/mnt/c/Windows/Fonts") / windows_name):
        if candidate.exists():
            return str(candidate)
    raise FileNotFoundError(f"Install {mac_name} (or {windows_name}) to generate store assets")


GEORGIA = system_font("Georgia.ttf", "georgia.ttf")
GEORGIA_BOLD = system_font("Georgia Bold.ttf", "georgiab.ttf")
ARIAL = system_font("Arial.ttf", "arial.ttf")
ARIAL_BOLD = system_font("Arial Bold.ttf", "arialbd.ttf")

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
     "A log of every movie night.",
     "Keep your personal movie story close."),
    ("05-find-your-next-film", "iphone-discover", "ipad-discover",
     "The next movie night starts here.",
     "Discover something great to watch together."),
]


# Android captures paired with SCREENS by position; titles break into two lines so every Play screenshot lines up.
ANDROID_SCREENS = [
    ("phone-circle", "Your movie nights,\nmade memorable."),
    ("phone-movie-detail", "See what your\nfriends loved."),
    ("phone-log-form", "Make every viewing\na memory."),
    ("phone-diary", "A log of every\nmovie night."),
    ("phone-discover", "The next movie night\nstarts here."),
]
PLAY_PHONE = (1080, 1920)
ANDROID_STATUS_BAR = 142
DEMO_BANNER = (60, 47, 27)
DEMO_BANNER_HEIGHT = 110
NAV_BAR = (24, 26, 34)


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


def draw_ticket(draw: ImageDraw.ImageDraw, x: int, y: int, size: int,
                notch: tuple[int, ...] = INK, color: tuple[int, int, int] = GOLD) -> None:
    radius = size * 0.16
    draw.rounded_rectangle((x, y, x + size, y + size * 0.66),
                           radius=radius, fill=color)
    draw.ellipse((x - size * 0.055, y + size * 0.22,
                  x + size * 0.12, y + size * 0.39), fill=notch)
    draw.ellipse((x + size * 0.88, y + size * 0.22,
                  x + size * 1.055, y + size * 0.39), fill=notch)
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
              "A PRIVATE MOVIE LOG  •  YOUR CIRCLE  •  EVERY VIEWING",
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


def close_to(color: tuple[int, int, int], target: tuple[int, int, int], tolerance: int) -> bool:
    return all(abs(a - b) <= tolerance for a, b in zip(color, target))


def load_android_capture(stem: str) -> Image.Image:
    """Drop the status bar and the demo-mode banner so every capture shares one height."""
    source = Image.open(ANDROID_SOURCES / f"{stem}.png").convert("RGB")
    width, height = source.size
    edges = (8, width - 9)
    banner = [y for y in range(ANDROID_STATUS_BAR, height // 3)
              if all(close_to(source.getpixel((x, y)), DEMO_BANNER, 10) for x in edges)]
    if banner:
        cut = (banner[0], banner[-1] + 1)
    else:
        # Screens without the banner (movie detail) give up the same height just above the navigation bar.
        nav_top = next(y for y in range(height // 2, height)
                       if all(close_to(source.getpixel((x, y)), NAV_BAR, 2) for x in edges))
        cut = (nav_top - DEMO_BANNER_HEIGHT, nav_top)
    if cut[1] - cut[0] != DEMO_BANNER_HEIGHT or cut[0] < ANDROID_STATUS_BAR:
        raise ValueError(f"{stem}: unexpected demo banner rows {cut}")
    clean = Image.new("RGB", (width, height - ANDROID_STATUS_BAR - DEMO_BANNER_HEIGHT))
    clean.paste(source.crop((0, ANDROID_STATUS_BAR, width, cut[0])), (0, 0))
    clean.paste(source.crop((0, cut[1], width, height)), (0, cut[0] - ANDROID_STATUS_BAR))
    return clean


def play_composition(stem: str, title: str, subtitle: str) -> Image.Image:
    width, height = PLAY_PHONE
    canvas = gradient(PLAY_PHONE).convert("RGBA")
    add_glow(canvas, (round(width * 0.84), round(height * 0.52)),
             round(width * 0.5), (106, 60, 24), 43)
    draw = ImageDraw.Draw(canvas)

    left = 76
    copy_width = width - 2 * left
    draw_ticket(draw, left, 76, 38)
    draw.text((left + 54, 73), "THEATERLOG", font=font(ARIAL_BOLD, 22), fill=GOLD)
    draw.text((left, 128), "THE GOOD STUFF, TOGETHER", font=font(ARIAL_BOLD, 17), fill=GOLD)
    after_title = draw_wrapped(draw, title, (left, 164), font(GEORGIA_BOLD, 64),
                               WHITE, copy_width, 76)
    copy_bottom = draw_wrapped(draw, subtitle, (left, after_title + 10), font(ARIAL, 27),
                               MUTED, copy_width, 36)

    frame_top, frame_bottom, corner, inset = 456, height - 52, 40, 12
    if copy_bottom > frame_top - 40:
        raise ValueError(f"{stem}: copy runs into the screenshot")
    capture = load_android_capture(stem)
    frame_height = frame_bottom - frame_top
    frame_width = round(capture.width * frame_height / capture.height)
    frame_x = (width - frame_width) // 2
    draw.rounded_rectangle((frame_x - inset, frame_top - inset,
                            frame_x + frame_width + inset, frame_bottom + inset),
                           radius=corner + inset, fill=(3, 4, 8, 255),
                           outline=(71, 61, 47, 255), width=2)
    screenshot = capture.resize((frame_width, frame_height), Image.Resampling.LANCZOS)
    mask = Image.new("L", screenshot.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, frame_width - 1, frame_height - 1),
                                           radius=corner, fill=255)
    canvas.paste(screenshot.convert("RGBA"), (frame_x, frame_top), mask)
    return canvas.convert("RGB")


def ticket_tile(size: int, angle: float = 0, color: tuple[int, int, int] = GOLD) -> Image.Image:
    """A ticket on a transparent tile, so its notches show the background behind it."""
    tile = Image.new("RGBA", (size + 30, round(size * 0.86)), (0, 0, 0, 0))
    draw_ticket(ImageDraw.Draw(tile), 12, 12, size, notch=(0, 0, 0, 0), color=color)
    return tile.rotate(angle, resample=Image.Resampling.BICUBIC, expand=False)


def paste_with_shadow(canvas: Image.Image, tile: Image.Image, xy: tuple[int, int]) -> None:
    shadow = Image.new("RGBA", tile.size, (12, 6, 24, 0))
    shadow.putalpha(tile.getchannel("A").point(lambda a: a * 150 // 255).filter(ImageFilter.GaussianBlur(7)))
    canvas.alpha_composite(shadow, (xy[0] + 5, xy[1] + 8))
    canvas.alpha_composite(tile, xy)


def feature_graphic() -> Image.Image:
    width, height = size = (1024, 500)
    # Play recommends against near-black feature graphics, so this leans into the indigo placeholder tone.
    canvas = gradient(size, (52, 44, 110), (20, 16, 44)).convert("RGBA")
    add_glow(canvas, (round(width * 0.8), round(height * 0.5)), 420, (196, 110, 36), 92)

    light = Image.new("RGBA", size, (0, 0, 0, 0))
    light_draw = ImageDraw.Draw(light)
    light_draw.polygon([(600, 0), (760, 0), (930, height), (690, height)], fill=(255, 196, 92, 18))
    light_draw.ellipse((650, 96, 950, 404), outline=(255, 194, 92, 56), width=2)
    light_draw.ellipse((700, 146, 900, 354), outline=(255, 194, 92, 38), width=2)
    canvas = Image.alpha_composite(canvas, light)

    shades = ((206, 140, 58), (232, 166, 72), GOLD)
    for i, (angle, shade) in enumerate(zip((-15, -3, 10), shades)):
        paste_with_shadow(canvas, ticket_tile(104, angle, shade), (712 + i * 34, 184 + i * 14))

    left = 76
    canvas.alpha_composite(ticket_tile(44), (left - 12, 80))
    draw = ImageDraw.Draw(canvas)
    draw.text((left + 62, 90), "THEATERLOG", font=font(ARIAL_BOLD, 27), fill=GOLD)
    draw.text((left, 166), "The good stuff,", font=font(GEORGIA_BOLD, 64), fill=WHITE)
    draw.text((left, 240), "together.", font=font(GEORGIA_BOLD, 64), fill=WHITE)
    draw.text((left, 344), "A private movie log for your circle.",
              font=font(ARIAL, 25), fill=(222, 216, 236))
    return canvas.convert("RGB")


def generate_play_assets() -> None:
    out = ANDROID / "play-store"
    screens: list[Image.Image] = []
    assert len(SCREENS) == len(ANDROID_SCREENS)
    for (slug, _, _, _, subtitle), (stem, title) in zip(SCREENS, ANDROID_SCREENS):
        image = play_composition(stem, title, subtitle)
        save_png(image, out / "phone" / f"{slug}.png")
        screens.append(image)
    graphic = feature_graphic()
    save_png(graphic, out / "feature-graphic-1024x500.png")
    icon = Image.open(APP_ICON).convert("RGBA").resize((512, 512), Image.Resampling.LANCZOS)
    save_png(icon, out / "icon-512.png")

    cell_width, gap = 300, 20
    thumb_height = round(cell_width * PLAY_PHONE[1] / PLAY_PHONE[0])
    sheet_width = len(screens) * (cell_width + gap) + gap
    feature_width = sheet_width - 3 * gap - 220
    feature_height = round(feature_width * graphic.height / graphic.width)
    sheet = Image.new("RGB", (sheet_width, thumb_height + feature_height + 3 * gap), "#10121b")
    for index, image in enumerate(screens):
        sheet.paste(image.resize((cell_width, thumb_height), Image.Resampling.LANCZOS),
                    (gap + index * (cell_width + gap), gap))
    row_y = thumb_height + 2 * gap
    sheet.paste(graphic.resize((feature_width, feature_height), Image.Resampling.LANCZOS), (gap, row_y))
    sheet.paste(icon.resize((220, 220), Image.Resampling.LANCZOS).convert("RGB"),
                (sheet_width - gap - 220, row_y))
    sheet.save(ANDROID / "play-store-preview.jpg", format="JPEG", quality=91, optimize=True)


if __name__ == "__main__":
    generate_screens()
    generate_brand_assets()
    generate_play_assets()
    print("Generated App Store and Google Play screenshots, headers, search art, and the feature graphic.")
