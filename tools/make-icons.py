from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from PySide6.QtCore import QBuffer, QIODevice, QRectF
from PySide6.QtGui import QImage, QPainter
from PySide6.QtSvg import QSvgRenderer


ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "DeepArc.App"
ASSETS = APP / "Assets"
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def render(source: Path, size: int) -> Image.Image:
    renderer = QSvgRenderer(str(source))
    if not renderer.isValid():
        raise ValueError(f"Invalid SVG: {source}")
    image = QImage(size, size, QImage.Format.Format_ARGB32_Premultiplied)
    image.fill(0)
    painter = QPainter(image)
    painter.setRenderHint(QPainter.RenderHint.Antialiasing)
    renderer.render(painter, QRectF(0, 0, size, size))
    painter.end()
    buffer = QBuffer()
    buffer.open(QIODevice.OpenModeFlag.WriteOnly)
    image.save(buffer, "PNG")
    return Image.open(BytesIO(bytes(buffer.data()))).convert("RGBA")


def save_icon(source: Path, target: Path) -> None:
    largest = render(source, 256)
    largest.save(target, sizes=[(size, size) for size in SIZES],
                 append_images=[render(source, size) for size in SIZES[:-1]])
    with Image.open(target) as icon:
        assert icon.ico.sizes() == {(size, size) for size in SIZES}


def save_preview(artwork: tuple[Path, Path]) -> None:
    canvas = Image.new("RGB", (800, 362), "#f1f5fa")
    draw = ImageDraw.Draw(canvas)
    font = ImageFont.truetype("segoeui.ttf", 15)
    heading = ImageFont.truetype("segoeuib.ttf", 17)
    for dark, y in ((False, 14), (True, 188)):
        surface, ink = ("#172131", "#ebf2fc") if dark else ("#ffffff", "#253850")
        for source, label, x in zip(artwork, ("Lanxia Archive", "Archive file"), (14, 406)):
            draw.rounded_rectangle((x, y, x + 380, y + 160), radius=17, fill=surface)
            draw.text((x + 20, y + 23), label, font=heading, fill=ink)
            for size, center in zip((16, 24, 32, 48, 112), (32, 82, 132, 187, 298)):
                icon = render(source, size)
                canvas.paste(icon, (x + center - size // 2, y + 87 - size // 2), icon)
                if size != 112:
                    draw.text((x + center, y + 129), str(size), font=font, fill=ink, anchor="mt")
    canvas.save(ROOT / "docs" / "icon-preview.png")


if __name__ == "__main__":
    app_icon = ASSETS / "app.svg"
    archive = ASSETS / "archive.svg"
    render(ASSETS / "developer-mark.svg", 512).save(ASSETS / "developer-mark.png")
    save_icon(app_icon, APP / "app.ico")
    render(app_icon, 128).save(ASSETS / "app.png")
    save_icon(archive, APP / "archive.ico")
    render(archive, 96).save(ASSETS / "archive.png")
    save_preview((app_icon, archive))
