"""Pack the individually rendered upstream SVG images into a Windows ICO."""

from pathlib import Path

from PIL import Image

root = Path(__file__).resolve().parent
sizes = [16, 24, 32, 48, 64, 128, 256]
images = [
    Image.open(root / "icon-assets" / f"sundark-{size}.png").convert("RGBA")
    for size in sizes
]
images[-1].save(
    root / "Sundark.ico",
    format="ICO",
    sizes=[(size, size) for size in sizes],
    append_images=images[:-1],
)
with Image.open(root / "Sundark.ico") as icon:
    assert icon.ico.sizes() == {(size, size) for size in sizes}
    for size in sizes:
        assert icon.ico.getimage((size, size)).getpixel((0, 0))[3] == 0
print("Verified seven ICO sizes and transparent rounded corners.")
