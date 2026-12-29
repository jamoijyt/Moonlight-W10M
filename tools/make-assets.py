"""Draws the app's icons, tiles and background images. Needs Pillow. Run from anywhere: python tools/make-assets.py"""
import math, os, random
from PIL import Image, ImageChops, ImageDraw, ImageFilter

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'app', 'Assets')
os.makedirs(OUT, exist_ok=True)

def save(image, name):
    image.save(os.path.join(OUT, name), optimize=True)

def crescent(size, colour=(255, 255, 255)):
    """The app's mark: a crescent moon with two signal arcs leaving it, drawn at 4x and shrunk."""
    s = size * 4
    mask = Image.new('L', (s, s), 0)
    d = ImageDraw.Draw(mask)
    r, cx, cy = s * 0.34, s * 0.44, s * 0.5
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=255)
    ox, oy, r2 = cx + r * 0.52, cy - r * 0.20, r * 0.88
    d.ellipse([ox - r2, oy - r2, ox + r2, oy + r2], fill=0)
    for i, reach in enumerate((0.28, 0.50, 0.72)):
        rr = r * reach + r * 0.06
        px, py = cx + r * 0.20, cy + r * 0.12
        w = max(1, int(r * 0.13))
        d.arc([px - rr, py - rr, px + rr, py + rr], -62, 28, fill=255, width=w)
    image = Image.new('RGBA', (s, s), colour + (0,))
    image.putalpha(mask)
    return image.resize((size, size), Image.LANCZOS)

def plate(w, h, icon, scale=0.62, background=None):
    image = Image.new('RGBA', (w, h), background or (0, 0, 0, 0))
    size = int(min(w, h) * scale)
    mark = crescent(size) if icon else None
    if mark: image.alpha_composite(mark, ((w - size) // 2, (h - size) // 2))
    return image

# Tiles are see-through, so Start shows them in the phone's accent colour like the built-in apps.
for name, w, h, scale in (('Square71', 71, 71, .72), ('Square150', 150, 150, .56), ('Wide310', 310, 150, .60), ('Square310', 310, 310, .50),
                          ('Square44', 44, 44, .86), ('StoreLogo', 50, 50, .84), ('Splash', 620, 300, .62)):
    for percent in (100, 140, 200, 240, 400) if name != 'Splash' else (100, 200):
        p = percent / 100
        save(plate(round(w * p), round(h * p), True, scale), f'{name}.scale-{percent}.png')

def radial(size, falloff):
    image = Image.new('L', (size, size))
    c = (size - 1) / 2
    image.putdata([max(0, min(255, round(255 * falloff(min(1.0, math.hypot(x - c, y - c) / c))))) for y in range(size) for x in range(size)])
    return image

def white(alpha):
    image = Image.new('RGBA', alpha.size, (255, 255, 255, 0))
    image.putalpha(alpha)
    return image

save(white(radial(256, lambda r: (1 - r) ** 2)), 'glow.png')
save(white(radial(512, lambda r: 0.8 * max(0, 1 - abs(r - 0.52) / 0.48) ** 2.2 if r > 0.52 else 0.8 * (r / 0.52) ** 3)), 'halo.png')

random.seed(7)
def octaves(s, steps):
    """Cloudy grey noise: broad shapes plus finer and finer grain."""
    total = Image.new('L', (s, s), 128)
    for cells, weight in steps:
        layer = Image.effect_noise((cells, cells), 70).resize((s, s), Image.BICUBIC)
        total = Image.blend(total, layer, weight)
    return total

def moon(size):
    s = size * 2
    c = s / 2
    base = ImageChops.add(octaves(s, ((7, .5), (18, .30), (60, .18), (200, .14), (s, .10))), Image.new('L', (s, s), 40))
    for _ in range(8):          # the dark seas
        a, dist = random.random() * math.tau, random.random() * c * 0.6
        x, y, r = c + math.cos(a) * dist, c + math.sin(a) * dist, random.uniform(.09, .22) * s
        sea = Image.new('L', (s, s), 0)
        ImageDraw.Draw(sea).ellipse([x - r, y - r * .8, x + r, y + r * .8], fill=95)
        base = Image.composite(Image.new('L', (s, s), 62), base, sea.filter(ImageFilter.GaussianBlur(s * .035)))
    # Craters: a shaded bowl, bright on the side facing the light and dark on the other.
    bright, dark = Image.new('L', (s, s), 0), Image.new('L', (s, s), 0)
    for _ in range(150):
        a, dist = random.random() * math.tau, math.sqrt(random.random()) * c * 0.96
        x, y, r = c + math.cos(a) * dist, c + math.sin(a) * dist, s * .003 + s * .03 * random.random() ** 4
        o = r * .30
        ImageDraw.Draw(bright).ellipse([x - r + o, y - r - o * .4, x + r + o, y + r - o * .4], fill=random.randint(70, 130))
        ImageDraw.Draw(bright).ellipse([x - r, y - r, x + r, y + r], fill=0)
        ImageDraw.Draw(dark).ellipse([x - r, y - r, x + r, y + r], fill=random.randint(50, 100))
        ImageDraw.Draw(dark).ellipse([x - r + o, y - r - o * .4, x + r + o * .6, y + r - o * .4], fill=22)
    soft = ImageFilter.GaussianBlur(s * .0022)
    base = ImageChops.add(ImageChops.subtract(base, dark.filter(soft)), bright.filter(soft))
    light = Image.new('L', (s, s))
    pixels = []
    for y in range(s):
        for x in range(s):
            nx, ny = (x - c) / c, (y - c) / c
            rr = nx * nx + ny * ny
            nz = math.sqrt(max(0, 1 - rr))
            pixels.append(max(0, min(255, int(310 * (-.62 * nx + .30 * ny + .62 * nz)))) if rr < 1 else 0)
    light.putdata(pixels)
    shaded = ImageChops.multiply(base, light)
    disc = Image.new('L', (s, s), 0)
    ImageDraw.Draw(disc).ellipse([3, 3, s - 4, s - 4], fill=255)
    return Image.merge('RGBA', (shaded, shaded, shaded, disc)).resize((size, size), Image.LANCZOS)
save(moon(400), 'moon.png')

def horizon(w, h):
    """Rolling hills with light behind them. Only the shape matters; the app colours it."""
    image = Image.new('L', (w, h), 0)
    px = image.load()
    for x in range(w):
        t = x / w * math.tau
        ridge = h * (.60 + .07 * math.sin(t * 1.3 + .6) + .035 * math.sin(t * 3.1 + 2) + .012 * math.sin(t * 9))
        for y in range(h):
            above = (ridge - y) / h
            px[x, y] = int(200 * math.exp(-above * 9)) if above > 0 else int(46 * math.exp(above * 5))
    return white(image)
save(horizon(720, 300), 'horizon.png')

def scene(name, x, y, size, seed, ridge):
    """A night sky for the Start tiles: moon, green glow, stars and hills. x and y are the moon's centre, 0 to 1."""
    w = h = 620
    rng = random.Random(seed)
    image = Image.new('RGB', (w, h), (0, 5, 2))
    d = ImageDraw.Draw(image)
    for _ in range(130):
        light = rng.randint(70, 230)
        sx, sy, r = rng.random() * w, rng.random() * h * .85, rng.choice((1, 1, 2, 3))
        d.rectangle([sx, sy, sx + r, sy + r], fill=(light, light, light))
    glow = Image.new('L', (w, h), 0)
    ImageDraw.Draw(glow).ellipse([x * w - size * .62, y * h - size * .62, x * w + size * .62, y * h + size * .62], fill=255)
    image = Image.composite(Image.new('RGB', (w, h), (0, 184, 74)), image, glow.filter(ImageFilter.GaussianBlur(size * .16)).point(lambda v: int(v * .62)))
    ball = Image.open(os.path.join(OUT, 'moon.png')).resize((size, size), Image.LANCZOS)
    image.paste(ball, (int(x * w - size / 2), int(y * h - size / 2)), ball)
    hills = horizon(w, 300).getchannel('A').resize((w, 340))
    land = Image.new('L', (w, h), 0)
    edge = land.load()
    for px in range(w):
        t = px / w * math.tau
        top = ridge + 340 * (.60 + .07 * math.sin(t * 1.3 + .6) + .035 * math.sin(t * 3.1 + 2) + .012 * math.sin(t * 9))
        for py in range(max(0, int(top)), h): edge[px, py] = 255
    image = Image.composite(Image.new('RGB', (w, h), (0, 4, 2)), image, land)
    image = Image.composite(Image.new('RGB', (w, h), (0, 150, 62)), image, _place(hills, w, h, ridge))
    image.save(os.path.join(OUT, name), quality=86, optimize=True)

def _place(mask, w, h, top):
    full = Image.new('L', (w, h), 0)
    full.paste(mask, (0, top))
    return full

scene('scene1.jpg', .68, .30, 300, 1, 300)
scene('scene2.jpg', .36, .44, 430, 2, 330)
scene('scene3.jpg', .50, .74, 380, 3, 290)
scene('scene4.jpg', .20, .24, 210, 4, 280)
print('done')
