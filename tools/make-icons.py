from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from PySide6.QtCore import QBuffer, QIODevice, QRectF
from PySide6.QtGui import QImage, QPainter
from PySide6.QtSvg import QSvgRenderer


ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "DeepArc.App"
ASSETS = APP / "Assets"
SIZES = (16, 24, 32, 48, 64, 128, 256)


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
    canvas = Image.new("RGB", (660, 320), "#fff4e6")
    draw = ImageDraw.Draw(canvas)
    font = ImageFont.truetype("segoeui.ttf", 15)
    for source, label, y in zip(artwork, ("DeepArc", "Archive"), (14, 168)):
        draw.rounded_rectangle((15, y, 645, y + 137), radius=16, fill="#fffaf3")
        draw.text((34, y + 61), label, font=font, fill="#704a50")
        for size, x in zip((16, 24, 32, 48, 64, 112), (161, 237, 313, 389, 474, 568)):
            icon = render(source, size)
            canvas.paste(icon, (x - size // 2, y + 63 - size // 2), icon)
            if size != 112:
                draw.text((x, y + 112), f"{size} px", font=font, fill="#704a50", anchor="mt")
    canvas.save(ROOT / "docs" / "icon-preview.png")


if __name__ == "__main__":
    mascot = ASSETS / "mascot.svg"
    archive = ASSETS / "archive.svg"
    render(ASSETS / "developer-mark.svg", 512).save(ASSETS / "developer-mark.png")
    save_icon(mascot, APP / "app.ico")
    save_icon(archive, APP / "archive.ico")
    render(archive, 96).save(ASSETS / "archive.png")
    save_preview((mascot, archive))
