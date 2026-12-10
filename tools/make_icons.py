"""
Duxiva 图标生成器。

图标 = 背景层 + 主体层（与 Android 自适应图标的两层一一对应）：
  Duxiva/Assets/Brand/icon_background.png   1024x1024 梦幻渐变背景（本脚本可重新生成）
  Duxiva/Assets/Brand/icon_foreground.png   1024x1024 透明 PNG，主体放在中间 ~61%（66/108）安全区内

换图标主体：把新的 icon_foreground.png 覆盖进去，然后
    python3 tools/make_icons.py            # 只重新合成，不动背景
    python3 tools/make_icons.py --bg       # 连背景一起重新生成
    python3 tools/make_icons.py --placeholder  # 重新画默认主体（气泡 + 镂空 D）
    python3 tools/make_icons.py --welcome      # 重新生成开始页背景占位 Assets/Images/welcome_bg.jpg

输出：
  Android  Duxiva.Android/Resources/mipmap-*/ic_launcher*.png + mipmap-anydpi-v26/*.xml
  共享     Duxiva/Assets/Brand/logo.png（应用内品牌头像，圆形）、Duxiva/Assets/Icon.png、
  桌面     Duxiva/Assets/Brand/app.ico
"""
import math, os, random, sys
from PIL import Image, ImageDraw, ImageFilter, ImageChops

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
BRAND = os.path.join(ROOT, 'Duxiva', 'Assets', 'Brand')
RES = os.path.join(ROOT, 'Duxiva.Android', 'Resources')
S = 1024

# 深蓝紫 → 彩虹 → 深荧光绿
STOPS = [
    (0.00, (24, 14, 72)),     # 深靛蓝
    (0.22, (70, 30, 150)),    # 蓝紫
    (0.40, (150, 48, 190)),   # 品紫
    (0.55, (48, 96, 220)),    # 宝蓝
    (0.70, (20, 170, 200)),   # 青
    (0.86, (22, 190, 110)),   # 绿
    (1.00, (14, 150, 76)),    # 深荧光绿
]


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def ramp(t):
    for (t0, c0), (t1, c1) in zip(STOPS, STOPS[1:]):
        if t <= t1:
            return lerp(c0, c1, (t - t0) / (t1 - t0))
    return STOPS[-1][1]


def make_background():
    # 对角渐变（左上 → 右下），轻微弧形让过渡更柔
    small = 256
    g = Image.new('RGB', (small, small))
    px = g.load()
    for y in range(small):
        for x in range(small):
            u, v = x / small, y / small
            t = (u * 0.55 + v * 0.45) + 0.08 * math.sin((u - v) * math.pi)
            px[x, y] = ramp(min(max(t, 0), 1))
    g = g.resize((S, S), Image.BICUBIC)

    # 梦幻光晕：几团大的柔光
    glow = Image.new('RGB', (S, S), (0, 0, 0))
    d = ImageDraw.Draw(glow)
    for cx, cy, r, col in [(260, 250, 330, (120, 70, 255)), (700, 380, 260, (255, 90, 220)),
                           (420, 760, 300, (40, 200, 255)), (820, 840, 280, (60, 255, 150))]:
        d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=col)
    glow = glow.filter(ImageFilter.GaussianBlur(170))
    g = ImageChops.screen(g, Image.blend(Image.new('RGB', (S, S)), glow, 0.42))

    # 星点
    rnd = random.Random(7)
    stars = Image.new('L', (S, S), 0)
    sd = ImageDraw.Draw(stars)
    for _ in range(70):
        x, y, r = rnd.randrange(S), rnd.randrange(S), rnd.choice([1, 1, 2, 2, 3])
        sd.ellipse((x - r, y - r, x + r, y + r), fill=rnd.randrange(90, 200))
    stars = stars.filter(ImageFilter.GaussianBlur(0.8))
    g = Image.composite(Image.new('RGB', (S, S), (255, 255, 255)), g, stars)
    g.save(os.path.join(BRAND, 'icon_background.png'))
    return g


# 图标主体：斜切角的倾斜对话气泡 + 镂空 D（按用户给的参考图布局，去掉外圈黑边）。
# 坐标取自参考图（1024x1056），下面换算到 1024 画布并缩进安全区。
BUBBLE = [(272, 222), (800, 222), (848, 298), (745, 768), (590, 768), (568, 873), (510, 876),
          (452, 768), (218, 768), (175, 690)]
# 镂空 D：和原来的 K 同一套笔画粗细（竖笔 ~115、弧笔 ~105）、同样右倾（每下降 393px 左移 82px）、
# 右侧上下两个斜切角代替圆弧。先在直立坐标里画，再统一错切成斜体。
_SLANT = 82 / 393   # 原 K 左竖笔：(370,285) → (288,678)
_TOP = 285


def _italic(points):
    return [(u - _SLANT * (y - _TOP), y) for u, y in points]


LETTER_D = _italic([(370, 285), (590, 285), (700, 375), (700, 588), (590, 678), (370, 678)])
LETTER_D_COUNTER = _italic([(485, 390), (550, 390), (590, 423), (590, 542), (550, 575), (485, 575)])


def _fit(points, scale=0.74, cx=512, cy=512):
    xs = [p[0] for p in BUBBLE]; ys = [p[1] for p in BUBBLE]
    ox, oy = (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2
    k = 626 * scale / max(max(xs) - min(xs), max(ys) - min(ys))   # 626px = 66dp 安全区
    return [(cx + (x - ox) * k, cy + (y - oy) * k) for x, y in points]


def make_placeholder_foreground():
    """白色气泡里镂空一个 D（透出背景渐变，内腔保留白色），外加一圈柔光。"""
    up = 4  # 超采样抗锯齿
    m = Image.new('L', (S * up, S * up), 0)
    d = ImageDraw.Draw(m)
    d.polygon([(x * up, y * up) for x, y in _fit(BUBBLE)], fill=255)
    d.polygon([(x * up, y * up) for x, y in _fit(LETTER_D)], fill=0)
    d.polygon([(x * up, y * up) for x, y in _fit(LETTER_D_COUNTER)], fill=255)   # D 的内腔保留白色
    m = m.resize((S, S), Image.LANCZOS)
    fg = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    halo = m.filter(ImageFilter.GaussianBlur(26)).point(lambda v: int(v * 0.5))
    fg.paste((255, 255, 255, 255), (0, 0), halo)
    fg = Image.composite(Image.new('RGBA', (S, S), (255, 255, 255, 255)), fg, m)
    # 镂空处去掉柔光，保证 D 透出干净的背景
    hole = Image.new('L', (S * up, S * up), 0)
    hd = ImageDraw.Draw(hole)
    hd.polygon([(x * up, y * up) for x, y in _fit(LETTER_D)], fill=255)
    hd.polygon([(x * up, y * up) for x, y in _fit(LETTER_D_COUNTER)], fill=0)
    hole = hole.resize((S, S), Image.LANCZOS)
    fg.putalpha(ImageChops.subtract(fg.getchannel('A'), hole))
    fg.save(os.path.join(BRAND, 'icon_foreground.png'))
    return fg


def make_welcome_background():
    """开始页全屏背景占位（1080x2340）：同一套梦幻渐变，压暗，留给以后的看板娘插画。"""
    W, H = 1080, 2340
    small = Image.new('RGB', (108, 234))
    px = small.load()
    for y in range(234):
        for x in range(108):
            t = y / 234 * 0.85 + x / 108 * 0.15
            c = ramp(min(max(t, 0), 1))
            k = 0.45 + 0.35 * (y / 234)
            px[x, y] = tuple(int(v * k) for v in c)
    g = small.resize((W, H), Image.BICUBIC)
    glow = Image.new('RGB', (W, H))
    d = ImageDraw.Draw(glow)
    for cx, cy, r, col in [(200, 700, 420, (110, 60, 240)), (900, 1250, 380, (230, 80, 210)),
                           (320, 1750, 460, (30, 180, 240)), (850, 2150, 420, (40, 230, 130))]:
        d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=col)
    glow = glow.filter(ImageFilter.GaussianBlur(220))
    g = ImageChops.screen(g, Image.blend(Image.new('RGB', (W, H)), glow, 0.35))
    rnd = random.Random(11)
    st = Image.new('L', (W, H), 0)
    sd = ImageDraw.Draw(st)
    for _ in range(160):
        x, y, r = rnd.randrange(W), rnd.randrange(H), rnd.choice([1, 2, 2, 3])
        sd.ellipse((x - r, y - r, x + r, y + r), fill=rnd.randrange(80, 210))
    g = Image.composite(Image.new('RGB', (W, H), (255, 255, 255)), g, st.filter(ImageFilter.GaussianBlur(0.8)))
    g.save(os.path.join(ROOT, 'Duxiva', 'Assets', 'Images', 'welcome_bg.jpg'), quality=88)


def mask(size, kind):
    m = Image.new('L', (size * 4, size * 4), 0)
    d = ImageDraw.Draw(m)
    if kind == 'round':
        d.ellipse((0, 0, size * 4 - 1, size * 4 - 1), fill=255)
    else:
        d.rounded_rectangle((0, 0, size * 4 - 1, size * 4 - 1), radius=int(size * 4 * 0.22), fill=255)
    return m.resize((size, size), Image.LANCZOS)


def compose(bg, fg):
    full = bg.convert('RGBA')
    full.alpha_composite(fg)
    return full


def main():
    os.makedirs(BRAND, exist_ok=True)
    bgp, fgp = os.path.join(BRAND, 'icon_background.png'), os.path.join(BRAND, 'icon_foreground.png')
    bg = make_background() if '--bg' in sys.argv or not os.path.exists(bgp) else Image.open(bgp).convert('RGB')
    fg = make_placeholder_foreground() if '--placeholder' in sys.argv or not os.path.exists(fgp) else Image.open(fgp).convert('RGBA')
    if '--welcome' in sys.argv or not os.path.exists(os.path.join(ROOT, 'Duxiva', 'Assets', 'Images', 'welcome_bg.jpg')):
        make_welcome_background()
    full = compose(bg, fg)

    # Android：自适应图标两层（108dp）+ 旧版整图（48dp）
    dens = {'mdpi': 1, 'hdpi': 1.5, 'xhdpi': 2, 'xxhdpi': 3, 'xxxhdpi': 4}
    for name, k in dens.items():
        dd = os.path.join(RES, f'mipmap-{name}')
        os.makedirs(dd, exist_ok=True)
        a = int(108 * k)
        bg.resize((a, a), Image.LANCZOS).save(os.path.join(dd, 'ic_launcher_background.png'))
        fg.resize((a, a), Image.LANCZOS).save(os.path.join(dd, 'ic_launcher_foreground.png'))
        b = int(48 * k)
        # 旧版图标：裁掉自适应图标外圈的 18dp 出血再缩放
        crop = full.crop((int(S * 18 / 108), int(S * 18 / 108), int(S * 90 / 108), int(S * 90 / 108))).resize((b, b), Image.LANCZOS)
        for kind, fn in (('square', 'ic_launcher.png'), ('round', 'ic_launcher_round.png')):
            o = Image.new('RGBA', (b, b), (0, 0, 0, 0))
            o.paste(crop, (0, 0), mask(b, kind))
            o.save(os.path.join(dd, fn))
    any26 = os.path.join(RES, 'mipmap-anydpi-v26')
    os.makedirs(any26, exist_ok=True)
    xml = ('<?xml version="1.0" encoding="utf-8"?>\n'
           '<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">\n'
           '  <background android:drawable="@mipmap/ic_launcher_background" />\n'
           '  <foreground android:drawable="@mipmap/ic_launcher_foreground" />\n'
           '  <monochrome android:drawable="@mipmap/ic_launcher_foreground" />\n'
           '</adaptive-icon>\n')
    for fn in ('ic_launcher.xml', 'ic_launcher_round.xml'):
        open(os.path.join(any26, fn), 'w').write(xml)

    # 应用内 / 桌面
    inner = full.crop((int(S * 18 / 108), int(S * 18 / 108), int(S * 90 / 108), int(S * 90 / 108)))
    logo = Image.new('RGBA', (256, 256), (0, 0, 0, 0))
    logo.paste(inner.resize((256, 256), Image.LANCZOS), (0, 0), mask(256, 'round'))
    logo.save(os.path.join(BRAND, 'logo.png'))
    sq = Image.new('RGBA', (512, 512), (0, 0, 0, 0))
    sq.paste(inner.resize((512, 512), Image.LANCZOS), (0, 0), mask(512, 'square'))
    sq.save(os.path.join(ROOT, 'Duxiva', 'Assets', 'Icon.png'))
    sq.save(os.path.join(BRAND, 'app.ico'), sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    full.save(os.path.join(BRAND, 'icon_full.png'))
    print('icons ok')


if __name__ == '__main__':
    main()
