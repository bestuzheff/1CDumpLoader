"""Генератор иконки 1CDumpLoader.

Рисует векторные элементы при 2x суперсэмплинге, затем сохраняет:
  src/OneCDumpLoader.App/Assets/app.ico  (мультиразмерный ICO для Windows)
  assets/app-icon-1024.png               (мастер-картинка)
  assets/app-icon-preview.png            (лист предпросмотра на светлом/тёмном фоне)
"""

from __future__ import annotations

import math
import os

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ICO_PATH = os.path.join(ROOT, "src", "OneCDumpLoader.App", "Assets", "app.ico")
MASTER_PATH = os.path.join(ROOT, "assets", "app-icon-1024.png")
ICON_256_PATH = os.path.join(ROOT, "assets", "app-icon-256.png")
PREVIEW_PATH = os.path.join(ROOT, "assets", "app-icon-preview.png")

SIZE = 1024
SS = 2                      # суперсэмплинг
N = SIZE * SS
K = N / SIZE


def p(value: float) -> int:
    return int(round(value * K))


def box(x0: float, y0: float, x1: float, y1: float) -> tuple[int, int, int, int]:
    return p(x0), p(y0), p(x1), p(y1)


def vertical_gradient(top_rgb: tuple[int, int, int], bottom_rgb: tuple[int, int, int],
                      y0: int, y1: int) -> Image.Image:
    """RGBA-градиент по вертикали от y0 до y1 (в координатах N)."""
    rows = np.arange(N, dtype=np.float32)
    t = np.clip((rows - y0) / max(1, y1 - y0), 0.0, 1.0)[:, None]
    top = np.array(top_rgb, dtype=np.float32)
    bottom = np.array(bottom_rgb, dtype=np.float32)
    rgb = (top[None, :] * (1.0 - t) + bottom[None, :] * t).astype(np.uint8)
    rgb = np.repeat(rgb[:, None, :], N, axis=1)
    alpha = np.full((N, N, 1), 255, dtype=np.uint8)
    return Image.fromarray(np.concatenate([rgb, alpha], axis=2), "RGBA")


def draw_tile() -> Image.Image:
    # Фон: глубокий синий с мягким переходом от верхнего левого угла к нижнему правому.
    ys, xs = np.mgrid[0:N, 0:N].astype(np.float32)
    t = (xs + ys) / (2 * (N - 1))
    c1 = np.array([34, 82, 137], dtype=np.float32)     # #225289
    c2 = np.array([11, 31, 59], dtype=np.float32)      # #0B1F3B
    rgb = (c1[None, None, :] * (1 - t[..., None]) + c2[None, None, :] * t[..., None]).astype(np.uint8)
    alpha = np.full((N, N, 1), 255, dtype=np.uint8)
    background = Image.fromarray(np.concatenate([rgb, alpha], axis=2), "RGBA")

    tile_mask = Image.new("L", (N, N), 0)
    md = ImageDraw.Draw(tile_mask)
    md.rounded_rectangle(box(26, 26, 998, 998), radius=p(224), fill=255)

    tile = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    tile.paste(background, (0, 0), tile_mask)

    # Тонкая светлая внутренняя рамка.
    border = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    bd = ImageDraw.Draw(border)
    bd.rounded_rectangle(box(38, 38, 986, 986), radius=p(212),
                         outline=(255, 255, 255, 34), width=p(5))
    tile.alpha_composite(border)
    return tile


def draw_restore_ring(tile: Image.Image) -> None:
    """Золотая круговая стрелка восстановления вокруг базы."""
    cx = cy = 512
    radius = 386
    thickness = 58
    start_angle, end_angle = 55.0, 310.0
    gold = (255, 185, 45, 255)

    layer = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.arc(box(cx - radius, cy - radius, cx + radius, cy + radius),
          start=start_angle, end=end_angle, fill=gold, width=p(thickness))

    # Наконечник стрелки на конце дуги (по часовой стрелке, около 310°).
    theta = math.radians(end_angle)
    px = cx + radius * math.cos(theta)
    py = cy + radius * math.sin(theta)
    # касательная по часовой стрелке (в экранных координатах)
    tx, ty = -math.sin(theta), math.cos(theta)
    # наружная нормаль
    nx, ny = math.cos(theta), math.sin(theta)
    half = 78
    tip = (px + tx * 98, py + ty * 98)
    base_x, base_y = px - tx * 18, py - ty * 18
    left = (base_x + nx * half, base_y + ny * half)
    right = (base_x - nx * half, base_y - ny * half)
    d.polygon([(p(tip[0]), p(tip[1])), (p(left[0]), p(left[1])), (p(right[0]), p(right[1]))],
              fill=gold)
    tile.alpha_composite(layer)


def draw_database(tile: Image.Image) -> None:
    """Светлая цилиндрическая база данных."""
    cx = 512
    rx = 226
    ry = 86
    top_cy = 352
    bottom_cy = 646
    left, right = cx - rx, cx + rx
    top_y0, top_y1 = top_cy - ry, top_cy + ry
    bottom_y1 = bottom_cy + ry

    mask = Image.new("L", (N, N), 0)
    md = ImageDraw.Draw(mask)
    md.rectangle(box(left, top_cy, right, bottom_cy), fill=255)
    md.ellipse(box(left, top_y0, right, top_y1), fill=255)
    md.ellipse(box(left, bottom_cy - ry, right, bottom_y1), fill=255)

    body_gradient = vertical_gradient((231, 243, 255), (157, 199, 244), p(top_cy), p(bottom_y1))
    tile.paste(body_gradient, (0, 0), mask)

    # Верхняя крышка цилиндра — самая светлая.
    top_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(top_mask).ellipse(box(left, top_y0, right, top_y1), fill=255)
    top_gradient = vertical_gradient((255, 255, 255), (219, 237, 255), p(top_y0), p(top_y1))
    tile.paste(top_gradient, (0, 0), top_mask)

    # Две дуги-разделителя дают три «диска» базы.
    lines = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    ld = ImageDraw.Draw(lines)
    line_color = (20, 58, 103, 255)
    for center_y in (466, 558):
        ld.arc(box(left, center_y - ry, right, center_y + ry),
               start=0, end=180, fill=line_color, width=p(21))
    # Обрезаем дуги по контуру цилиндра.
    lines.putalpha(ImageChops.multiply(lines.getchannel("A"), mask))
    tile.alpha_composite(lines)

    # Мягкий блик на верхней крышке.
    glint = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(glint).ellipse(box(cx - 148, top_y0 + 33, cx - 36, top_y0 + 59),
                                  fill=(255, 255, 255, 175))
    glint.putalpha(ImageChops.multiply(glint.getchannel("A"), top_mask))
    tile.alpha_composite(glint)


def draw_badge(tile: Image.Image) -> None:
    """Золотой жетон «1С» в правом нижнем углу."""
    cx, cy, radius = 762, 780, 127
    badge_mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(badge_mask).ellipse(box(cx - radius, cy - radius, cx + radius, cy + radius), fill=255)

    gradient = vertical_gradient((255, 220, 111), (245, 163, 25), p(cy - radius), p(cy + radius))
    tile.paste(gradient, (0, 0), badge_mask)

    # Тёмно-синий ободок отделяет жетон от стрелки и цилиндра.
    ring = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(ring).ellipse(box(cx - radius, cy - radius, cx + radius, cy + radius),
                                 outline=(23, 54, 94, 255), width=p(16))
    tile.alpha_composite(ring)

    # Надпись «1С» (кириллическая С), по центру жетона.
    font_path = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", "seguibl.ttf")
    if not os.path.exists(font_path):
        font_path = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", "segoeuib.ttf")
    font = ImageFont.truetype(font_path, p(156))
    text = "1С"

    text_layer = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    td = ImageDraw.Draw(text_layer)
    bounds = td.textbbox((0, 0), text, font=font)
    tw, th = bounds[2] - bounds[0], bounds[3] - bounds[1]
    tx = p(cx) - tw / 2 - bounds[0]
    ty = p(cy) - th / 2 - bounds[1]
    td.text((tx, ty), text, font=font, fill=(22, 51, 88, 255))
    tile.alpha_composite(text_layer)


def make_preview(master: Image.Image) -> None:
    """Лист предпросмотра: большой размер на светлом/тёмном фоне и сетка малых размеров."""
    sheet_w, sheet_h = 1200, 720
    sheet = Image.new("RGBA", (sheet_w, sheet_h), (241, 245, 251, 255))
    d = ImageDraw.Draw(sheet)

    # Панели для большого показа
    dark_x, light_x = 28, 612
    for x, fill in ((dark_x, (20, 43, 76, 255)), (light_x, (255, 255, 255, 255))):
        d.rounded_rectangle((x, 28, x + 560, 430), radius=24, fill=fill)

    big = master.resize((360, 360), Image.Resampling.LANCZOS)
    sheet.alpha_composite(big, (dark_x + 100, 49))
    sheet.alpha_composite(big, (light_x + 100, 49))

    # Малые размеры на светлом фоне
    label_font = ImageFont.truetype(os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", "segoeui.ttf"), 20)
    d.text((30, 458), "Размеры:", fill=(60, 78, 100, 255), font=label_font)
    x = 30
    for size in (16, 20, 24, 32, 40, 48, 64, 128):
        small = master.resize((size, size), Image.Resampling.LANCZOS)
        y = 510 + (128 - size) // 2
        sheet.alpha_composite(small, (x, y))
        x += max(size, 26) + 22
    sheet.save(PREVIEW_PATH)


def main() -> None:
    os.makedirs(os.path.dirname(ICO_PATH), exist_ok=True)
    os.makedirs(os.path.dirname(MASTER_PATH), exist_ok=True)

    tile = draw_tile()
    draw_restore_ring(tile)
    draw_database(tile)
    draw_badge(tile)

    master = tile.resize((SIZE, SIZE), Image.Resampling.LANCZOS)
    master.save(MASTER_PATH)
    master.resize((256, 256), Image.Resampling.LANCZOS).save(ICON_256_PATH)
    make_preview(master)

    # ICO: несколько размеров, включая 256×256 (PNG-фрейм внутри ICO).
    sizes = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)]
    icon_base = master.resize((256, 256), Image.Resampling.LANCZOS)
    icon_base.save(ICO_PATH, format="ICO", sizes=sizes)
    print(f"ICO: {ICO_PATH} ({os.path.getsize(ICO_PATH)} bytes)")
    print(f"Master: {MASTER_PATH}")
    print(f"256: {ICON_256_PATH}")
    print(f"Preview: {PREVIEW_PATH}")


if __name__ == "__main__":
    main()
