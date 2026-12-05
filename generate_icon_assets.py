"""Экспорт логотипа в штатные размеры Android (без сборки APK).

Пример: python3 generate_icon_assets.py --source /path/to/brand.png
Рисунок сохраняется без перерисовки; добавляются только поля под маски Android.
"""
import argparse
from pathlib import Path
import xml.etree.ElementTree as ET

from PIL import Image, ImageChops, ImageDraw

ROOT = Path(__file__).resolve().parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--source", type=Path, default=ROOT / "docs/icon-sources/wdtt_plus_icon.png")
parser.add_argument("--monochrome-source", type=Path, default=ROOT / "docs/icon-sources/wdtt_plus_monochrome.svg")
parser.add_argument("--tv-banner-source", type=Path, default=ROOT / "docs/icon-sources/wdtt_tv_banner.png")
args = parser.parse_args()
with Image.open(args.source) as image:
    source = image.convert("RGBA")
bounds = source.getchannel("A").getbbox()
if bounds is None:
    raise SystemExit("Исходный логотип полностью прозрачен.")
source = source.crop(bounds)
resources = ROOT / "app/src/main/res"


def fit(size, fraction):
    """Вписать знак без обрезки и искажения пропорций; оставить прозрачные поля."""
    mark = source.copy()
    mark.thumbnail((round(size * fraction), round(size * fraction)), Image.Resampling.LANCZOS)
    canvas = Image.new("RGBA", (size, size))
    canvas.alpha_composite(mark, ((size - mark.width) // 2, (size - mark.height) // 2))
    return canvas


for density, size in {"mdpi": 48, "hdpi": 72, "xhdpi": 96, "xxhdpi": 144, "xxxhdpi": 192}.items():
    directory = resources / f"mipmap-{density}"
    directory.mkdir(parents=True, exist_ok=True)
    icon = fit(size, .90)
    icon.save(directory / "ic_launcher.png")
    mask = Image.new("L", (size, size))
    ImageDraw.Draw(mask).ellipse((0, 0, size - 1, size - 1), fill=255)
    icon.putalpha(ImageChops.multiply(icon.getchannel("A"), mask))
    icon.save(directory / "ic_launcher_round.png")

# Знак целиком внутри безопасного круга 66dp, с запасом на сглаживание.
fit(432, 64 / 108).save(resources / "drawable/ic_launcher_foreground.png")
fit(512, .90).save(ROOT / "app/src/main/ic_launcher-playstore.png")

# Native monochrome paths stay crisp at notification/tile sizes and accept tinting.
monochrome = ET.parse(args.monochrome_source).getroot()
view_box = [float(value) for value in monochrome.attrib.get("viewBox", "0 0 108 108").split()]
if len(view_box) != 4 or view_box[:2] != [0, 0] or view_box[2] <= 0 or view_box[2] != view_box[3]:
    raise SystemExit("Монохромный SVG должен иметь квадратный viewBox с началом 0 0.")
viewport = f"{view_box[2]:g}"
pivot = f"{view_box[2] / 2:g}"
paths = [node.attrib["d"] for node in monochrome.iter("{http://www.w3.org/2000/svg}path")]
if not paths:
    raise SystemExit("В монохромном SVG нет контуров.")
for name, dp, scale in (("ic_notification_icon", 24, .94), ("ic_stat_connected", 24, .94), ("ic_tile_logo", 24, .94), ("ic_launcher_monochrome", 108, .63)):
    vector = ET.Element("vector", {
        "xmlns:android": "http://schemas.android.com/apk/res/android",
        "android:width": f"{dp}dp", "android:height": f"{dp}dp",
        "android:viewportWidth": viewport, "android:viewportHeight": viewport,
    })
    group = ET.SubElement(vector, "group", {
        "android:scaleX": str(scale), "android:scaleY": str(scale),
        "android:pivotX": pivot, "android:pivotY": pivot,
    })
    for path in paths:
        ET.SubElement(group, "path", {"android:fillColor": "#FFFFFFFF", "android:fillType": "evenOdd", "android:pathData": path})
    ET.indent(vector, space="    ")
    ET.ElementTree(vector).write(resources / f"drawable/{name}.xml", encoding="utf-8", xml_declaration=True)

with Image.open(args.tv_banner_source) as banner:
    if banner.width * 9 != banner.height * 16:
        raise SystemExit("Баннер Android TV должен иметь пропорции 16:9.")
    # TV launcher supplies its own mask; the banner itself must be opaque.
    opaque_banner = Image.new("RGB", banner.size, "#071726")
    if banner.mode == "RGBA":
        opaque_banner.paste(banner, mask=banner.getchannel("A"))
    else:
        opaque_banner.paste(banner)
    for density, size in {"mdpi": (160, 90), "hdpi": (240, 135), "xhdpi": (320, 180), "xxhdpi": (480, 270), "xxxhdpi": (640, 360)}.items():
        opaque_banner.resize(size, Image.Resampling.LANCZOS).save(resources / f"drawable-{density}/tv_banner.png")

print("Обновлены launcher, адаптивный и монохромный значки, уведомление, плитка и баннеры Android TV.")
