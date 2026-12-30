"""Genera l'icona dell'app (PNG 256 + ICO multi-size) in iconografia HWWidget.

Uso: python scripts/make_icon.py
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src-tauri" / "icons"
OUT.mkdir(parents=True, exist_ok=True)

SIZE = 1024
img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))

# Guscio: quadrato arrotondato con gradiente grafite e hairline.
shell = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
sd = ImageDraw.Draw(shell)
for y in range(SIZE):
    t = y / SIZE
    r = int(0x1B + (0x0C - 0x1B) * t)
    g = int(0x20 + (0x0E - 0x20) * t)
    b = int(0x27 + (0x12 - 0x27) * t)
    sd.line([(0, y), (SIZE, y)], fill=(r, g, b, 255))
mask = Image.new("L", (SIZE, SIZE), 0)
md = ImageDraw.Draw(mask)
pad = 36
md.rounded_rectangle([pad, pad, SIZE - pad, SIZE - pad], radius=210, fill=255)
img.paste(shell, (0, 0), mask)

d = ImageDraw.Draw(img)
# Bordo hairline interno.
d.rounded_rectangle([pad, pad, SIZE - pad, SIZE - pad], radius=210, outline=(255, 255, 255, 36), width=10)

# Barre metriche in basso (CPU, GPU, RAM, rete).
bars = [
    (220, 690, 118, 90, (167, 139, 250, 235)),
    (382, 610, 118, 170, (255, 184, 77, 235)),
    (544, 650, 118, 130, (79, 209, 197, 235)),
    (706, 575, 118, 205, (76, 194, 255, 235)),
]
for x, y, w, h, color in bars:
    d.rounded_rectangle([x, y, x + w, y + h], radius=26, fill=color)

# Onda di telemetria luminosa.
glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
gd = ImageDraw.Draw(glow)
points = [
    (150, 420), (270, 420), (330, 350), (390, 300), (450, 440),
    (510, 420), (570, 250), (640, 465), (710, 420), (874, 420),
]
gd.line(points, fill=(76, 194, 255, 255), width=46, joint="curve")
glow = glow.filter(ImageFilter.GaussianBlur(26))
img.alpha_composite(glow)

line = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
ld = ImageDraw.Draw(line)
ld.line(points, fill=(235, 249, 255, 255), width=26, joint="curve")
for p in points:
    ld.ellipse([p[0] - 13, p[1] - 13, p[0] + 13, p[1] + 13], fill=(235, 249, 255, 255))
img.alpha_composite(line)

# Output PNG e ICO.
png = img.resize((256, 256), Image.LANCZOS)
png.save(OUT / "icon.png")
sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
png.save(OUT / "icon.ico", format="ICO", sizes=sizes)
print(f"Icona generata in {OUT}")
