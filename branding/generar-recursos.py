"""
Genera los recursos graficos de la identidad GCA a partir del PNG oficial.

Entrada: branding/fuentes/gca-logo-completo-6359x2027.png (descargado de gca.pe)
Salidas:
  branding/salida/gca-isotipo-256.png          - isotipo recortado (piezas de rompecabezas)
  branding/salida/gca-isotipo-16.png .. 256.png - tamanos individuales
  branding/salida/gca-icono.ico                - ICO multirresolucion (16,24,32,48,64,128,256)
  branding/salida/gca-logo-color.png           - logo completo normalizado (ancho 1024)
  branding/salida/gca-logo-blanco.png          - logo blanco (ya existente, se re-exporta normalizado)
  branding/salida/gca-favicon-32.png           - favicon 32x32
  branding/salida/gca-favicon-180.png          - apple-touch-icon
  branding/salida/gca-favicon-192.png          - manifiesto web
"""
from pathlib import Path
from PIL import Image

raiz = Path(__file__).resolve().parent
fuentes = raiz / "fuentes"
salida = raiz / "salida"
salida.mkdir(parents=True, exist_ok=True)

logo_color = Image.open(fuentes / "gca-logo-completo-6359x2027.png").convert("RGBA")
w, h = logo_color.size
print(f"Logo completo: {w}x{h} RGBA")

# El isotipo (las piezas de rompecabezas) esta en el extremo derecho del logo.
# Analisis visual: el bloque "GCA" ocupa aproximadamente las primeras tres cuartas
# partes del ancho. El isotipo arranca cerca de x=4800 (de 6359) y llega al borde derecho.
# El isotipo mide aproximadamente el 25% del ancho y la altura total.

# Recorte conservador basado en la inspeccion visual (coords sobre 6359x2027):
# - Las piezas arrancan en x ~= 4750 y llegan a x ~= 6359
# - Ocupan verticalmente casi toda la altura
# Area util del isotipo (bounding box de las piezas): se detecta automaticamente
# recortando el canal alpha para evitar margenes vacios.

margen_x = int(w * 0.76)  # desde donde empezamos a buscar las piezas (sobra margen)
subimg = logo_color.crop((margen_x, 0, w, h))

# Encontramos el bounding box real de las piezas por canal alpha
bbox = subimg.getbbox()
if bbox is None:
    raise SystemExit("No se encontro contenido en el isotipo")
isotipo = subimg.crop(bbox)
print(f"Isotipo recortado: {isotipo.size}")

# Centramos el isotipo en un canvas cuadrado transparente con pequeno margen
lado = max(isotipo.size)
margen = int(lado * 0.08)
lienzo = lado + margen * 2
cuadrado = Image.new("RGBA", (lienzo, lienzo), (0, 0, 0, 0))
off_x = (lienzo - isotipo.size[0]) // 2
off_y = (lienzo - isotipo.size[1]) // 2
cuadrado.paste(isotipo, (off_x, off_y), isotipo)

# Export base del isotipo a 1024x1024 y 256x256
cuadrado.resize((1024, 1024), Image.LANCZOS).save(salida / "gca-isotipo-1024.png", "PNG")
cuadrado.resize((256, 256), Image.LANCZOS).save(salida / "gca-isotipo-256.png", "PNG")

# Tamanos solicitados para el ICO
tamanos_ico = [16, 24, 32, 48, 64, 128, 256]
imagenes_ico = []
for s in tamanos_ico:
    im = cuadrado.resize((s, s), Image.LANCZOS)
    im.save(salida / f"gca-isotipo-{s}.png", "PNG")
    imagenes_ico.append(im)

# ICO multirresolucion: PIL soporta sizes= en save
imagenes_ico[-1].save(
    salida / "gca-icono.ico",
    format="ICO",
    sizes=[(s, s) for s in tamanos_ico],
)
print(f"ICO escrito: {salida / 'gca-icono.ico'}")

# Logo color normalizado a 1024 de ancho (preserva proporciones)
nueva_altura = int(h * (1024 / w))
logo_color.resize((1024, nueva_altura), Image.LANCZOS).save(
    salida / "gca-logo-color.png", "PNG"
)
# Tamano apto para pantalla de login (ancho 512)
logo_color.resize((512, int(h * (512 / w))), Image.LANCZOS).save(
    salida / "gca-logo-color-512.png", "PNG"
)

# Logo blanco para footer / tema oscuro: ya lo tenemos
blanco = Image.open(fuentes / "gca-logo-blanco-1024x385.png").convert("RGBA")
blanco.save(salida / "gca-logo-blanco.png", "PNG")

# Favicons web (apple-touch-icon y manifest)
for s, nombre in [(32, "gca-favicon-32.png"), (180, "gca-favicon-180.png"), (192, "gca-favicon-192.png")]:
    cuadrado.resize((s, s), Image.LANCZOS).save(salida / nombre, "PNG")

print("OK. Recursos generados en:", salida)
for p in sorted(salida.iterdir()):
    print(f"  {p.name}: {p.stat().st_size} bytes")
