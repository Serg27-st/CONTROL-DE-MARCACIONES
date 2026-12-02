"""Compone imagenes de verificacion visual que muestran como queda la marca
integrada en la pantalla de login y en la barra superior autenticada."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

raiz = Path(__file__).resolve().parent
marca = raiz / "salida"
dst = raiz / "verificacion"
dst.mkdir(parents=True, exist_ok=True)

# Paleta GCA (del logo oficial)
NAVY = (26, 54, 97)       # #1A3661 (color-primario del CSS)
NAVY_DARK = (14, 36, 68)

# ---------- 1. Pantalla de login (fondo navy + logo blanco + tarjeta) ----------
W, H = 1280, 820
img = Image.new("RGB", (W, H), NAVY)
# Gradiente sutil
for y in range(H):
    t = y / H
    r = int(NAVY_DARK[0] * (1 - t) + NAVY[0] * t)
    g = int(NAVY_DARK[1] * (1 - t) + NAVY[1] * t)
    b = int(NAVY_DARK[2] * (1 - t) + NAVY[2] * t)
    img.paste((r, g, b), (0, y, W, y + 1))

# Logo blanco centrado
logo_blanco = Image.open(marca / "gca-logo-blanco.png").convert("RGBA")
# Reescala a ancho 280 preservando proporciones
nw = 280
nh = int(logo_blanco.size[1] * nw / logo_blanco.size[0])
logo_blanco = logo_blanco.resize((nw, nh), Image.LANCZOS)
cx = (W - nw) // 2
cy = (H - nh) // 2 - 220
img.paste(logo_blanco, (cx, cy), logo_blanco)

# Subtitulo
draw = ImageDraw.Draw(img)
try:
    font_sub = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 18)
    font_h2 = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 22)
    font_label = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 14)
    font_btn = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 15)
except Exception:
    font_sub = font_h2 = font_label = font_btn = ImageFont.load_default()

sub = "Control de Marcación"
bbox = draw.textbbox((0, 0), sub, font=font_sub)
draw.text(((W - bbox[2]) // 2, cy + nh + 12), sub, fill=(203, 213, 225), font=font_sub)

# Tarjeta blanca de login
card_w, card_h = 420, 360
cardx = (W - card_w) // 2
cardy = cy + nh + 60
# Sombra suave
sombra = Image.new("RGBA", (card_w + 40, card_h + 40), (0, 0, 0, 0))
dsom = ImageDraw.Draw(sombra)
dsom.rounded_rectangle((20, 20, card_w + 20, card_h + 20), radius=12, fill=(0, 0, 0, 60))
img.paste(sombra, (cardx - 20, cardy - 20), sombra)

draw.rounded_rectangle((cardx, cardy, cardx + card_w, cardy + card_h), radius=12, fill=(255, 255, 255))

# Titulo de la tarjeta
draw.text((cardx + 24, cardy + 24), "Iniciar sesión", fill=(31, 41, 55), font=font_h2)
# Campos (mock)
y = cardy + 80
for label, placeholder in [("Correo", "correo@gca.pe"), ("Contraseña", "••••••••")]:
    draw.text((cardx + 24, y), label, fill=(55, 65, 81), font=font_label)
    draw.rounded_rectangle((cardx + 24, y + 22, cardx + card_w - 24, y + 62), radius=6, outline=(203, 213, 225), width=1, fill=(249, 250, 251))
    draw.text((cardx + 36, y + 32), placeholder, fill=(156, 163, 175), font=font_label)
    y += 80

# Casilla
draw.rounded_rectangle((cardx + 24, y + 10, cardx + 40, y + 26), radius=3, outline=(156, 163, 175), width=1)
draw.text((cardx + 50, y + 10), "Mantener la sesión iniciada", fill=(75, 85, 99), font=font_label)
y += 40

# Boton
draw.rounded_rectangle((cardx + 24, y, cardx + card_w - 24, y + 42), radius=6, fill=NAVY)
btn_text = "Ingresar"
bbox = draw.textbbox((0, 0), btn_text, font=font_btn)
draw.text((cardx + card_w // 2 - bbox[2] // 2, y + 11), btn_text, fill=(255, 255, 255), font=font_btn)

img.save(dst / "mockup-login.png", "PNG")

# ---------- 2. Barra superior autenticada ----------
BW, BH = 1280, 76
bar = Image.new("RGB", (BW, BH), NAVY_DARK)
# Separador
draw = ImageDraw.Draw(bar)
draw.rectangle((0, BH - 1, BW, BH), fill=(255, 255, 255, 30))
# Boton menu
draw.rounded_rectangle((16, 18, 56, 58), radius=7, outline=(255, 255, 255, 71), width=1)
draw.text((26, 22), "☰", fill=(255, 255, 255), font=font_h2)

# Isotipo
iso = Image.open(marca / "gca-isotipo-64.png").convert("RGBA").resize((38, 38), Image.LANCZOS)
bar_rgba = bar.convert("RGBA")
bar_rgba.paste(iso, (72, 19), iso)
bar = bar_rgba.convert("RGB")
draw = ImageDraw.Draw(bar)
draw.text((122, 16), "Control de Marcación", fill=(255, 255, 255), font=font_h2)
draw.text((122, 44), "Preparación de tareo", fill=(203, 213, 225), font=font_label)

# Sesión a la derecha
draw.text((BW - 320, 16), "Sesión activa", fill=(148, 163, 184), font=font_label)
draw.text((BW - 320, 36), "coordinador@gca.pe", fill=(255, 255, 255), font=font_btn)
draw.rounded_rectangle((BW - 156, 20, BW - 16, 54), radius=6, outline=(255, 255, 255, 89), width=1)
draw.text((BW - 128, 28), "Cerrar sesión", fill=(255, 255, 255), font=font_label)

bar.save(dst / "mockup-barra.png", "PNG")

# ---------- 3. Composicion iconos de los .exe a tamano real ----------
grid = Image.new("RGB", (640, 220), (240, 244, 250))
draw = ImageDraw.Draw(grid)
try:
    font_cap = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 12)
    font_tit = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 14)
except Exception:
    font_cap = font_tit = ImageFont.load_default()

positions = [
    ("ControlMarcacion.Web.exe", 60),
    ("ControlMarcacion.exe", 260),
    ("ControlMarcacion-Setup.exe", 460),
]
# Usamos el isotipo a 48 px (lo que muestra el Explorador a tamaño mediano)
icon_48 = Image.open(marca / "gca-isotipo-48.png").convert("RGBA")
for titulo, x in positions:
    grid.paste(icon_48, (x + 36, 60), icon_48)
    draw.text((x, 120), titulo, fill=(31, 41, 55), font=font_tit)
    draw.text((x, 140), "(icono embebido 16/24/32/48/64/128/256)", fill=(75, 85, 99), font=font_cap)

grid.save(dst / "mockup-iconos-exe.png", "PNG")

print("OK. Mockups en:", dst)
for p in sorted(dst.iterdir()):
    print(f"  {p.name}: {p.stat().st_size} bytes")
