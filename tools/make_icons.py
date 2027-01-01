"""
Ynhuit 图标生成器（耳廓狐 / 酸奶，2026-12-17 定版）。

源图（用户定版，JPEG 1536x1536，狐狸包围盒两版一致）：
  tools/brand-source/fox-light.jpg   白底紫蓝青渐变
  tools/brand-source/fox-dark.jpg    深蓝底同渐变

源图底色近纯色，按与底色的色距提取 alpha（脸部内侧与底色同色 -> 透明，
合成时透出背景层同色，视觉不变），再按目标占比摆到各画布上。

输出：
  Android  Ynhuit.Android/Resources/mipmap-*/ic_launcher{,_light}*.png
           + mipmap-anydpi-v26/ic_launcher{,_light}{,_round}.xml
           （ic_launcher = 深色版默认入口，ic_launcher_light = 浅色版 alias 入口）
  共享     Ynhuit/Assets/Brand/logo{,-light,-dark}.png（应用内圆形，主题切换）
           Ynhuit/Assets/Brand/icon_full{,_light}.png、icon_background/foreground.png（深色层）
           Ynhuit/Assets/Icon.png、Ynhuit/Assets/Brand/app.ico（深色版）

用法：python3 tools/make_icons.py
"""
import os
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
BRAND = os.path.join(ROOT, 'Ynhuit', 'Assets', 'Brand')
RES = os.path.join(ROOT, 'Ynhuit.Android', 'Resources')
SRC = os.path.join(HERE, 'brand-source')
S = 1024
# 狐狸包围盒（1536 源图实测，两版一致）
FOX_BOX = (198, 304, 1338, 1155)


def load_fox(variant):
    """返回 (RGBA 狐狸图（按包围盒裁切）, 底色渐变上下色)。"""
    im = Image.open(os.path.join(SRC, f'fox-{variant}.jpg')).convert('RGB')
    w, h = im.size

    def median_color(box):
        return im.crop(box).resize((1, 1), Image.BOX).getpixel((0, 0))

    bg = median_color((0, 0, 80, 80))
    top = median_color((w // 2 - 40, 0, w // 2 + 40, 60))
    bottom = median_color((w // 2 - 40, h - 60, w // 2 + 40, h))
    rgba = Image.new('RGBA', im.size)
    px, rp = im.load(), rgba.load()
    for y in range(h):
        for x in range(w):
            r, g, b = px[x, y]
            d = max(abs(r - bg[0]), abs(g - bg[1]), abs(b - bg[2]))
            a = 0 if d <= 10 else 255 if d >= 50 else int((d - 10) * 255 / 40)
            rp[x, y] = (r, g, b, a)
    return rgba.crop(FOX_BOX), (top, bottom)


def bg_canvas(top, bottom, size=S):
    g = Image.new('RGB', (1, size))
    for y in range(size):
        t = y / max(size - 1, 1)
        g.putpixel((0, y), tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)))
    return g.resize((size, size)).convert('RGBA')


def place(fox, canvas, fox_width_frac, cy_frac=0.5):
    """把狐狸按画布宽占比缩放，水平居中、垂直中心 cy_frac 处贴到 canvas。"""
    size = canvas.size[0]
    tw = int(size * fox_width_frac)
    th = int(tw * fox.size[1] / fox.size[0])
    scaled = fox.resize((tw, th), Image.LANCZOS)
    canvas.alpha_composite(scaled, ((size - tw) // 2, int(size * cy_frac) - th // 2))
    return canvas


def mask(size, kind):
    m = Image.new('L', (size * 4, size * 4), 0)
    d = ImageDraw.Draw(m)
    if kind == 'round':
        d.ellipse((0, 0, size * 4 - 1, size * 4 - 1), fill=255)
    else:
        d.rounded_rectangle((0, 0, size * 4 - 1, size * 4 - 1), radius=int(size * 4 * 0.22), fill=255)
    return m.resize((size, size), Image.LANCZOS)


def masked(img, kind):
    out = Image.new('RGBA', img.size, (0, 0, 0, 0))
    out.paste(img, (0, 0), mask(img.size[0], kind))
    return out


def main():
    os.makedirs(BRAND, exist_ok=True)
    dens = {'mdpi': 1, 'hdpi': 1.5, 'xhdpi': 2, 'xxhdpi': 3, 'xxxhdpi': 4}
    for variant, suffix in (('dark', ''), ('light', '_light')):
        fox, (top, bottom) = load_fox(variant)
        # 自适应图标两层：背景渐变整幅；前景狐狸宽 60%（66/108 安全区内）
        bg = bg_canvas(top, bottom)
        fg = place(fox, Image.new('RGBA', (S, S), (0, 0, 0, 0)), 0.60)
        # 整图（旧版启动图标 / 应用内方形）：狐狸宽 82%
        full = place(fox, bg_canvas(top, bottom), 0.82, cy_frac=0.50)
        # 应用内圆形：狐狸宽 78%，耳尖不被圆裁（再宽耳尖出圆）
        logo = masked(place(fox, bg_canvas(top, bottom), 0.78), 'round')

        for name, k in dens.items():
            dd = os.path.join(RES, f'mipmap-{name}')
            os.makedirs(dd, exist_ok=True)
            a = int(108 * k)
            bg.resize((a, a), Image.LANCZOS).save(os.path.join(dd, f'ic_launcher{suffix}_background.png'))
            fg.resize((a, a), Image.LANCZOS).save(os.path.join(dd, f'ic_launcher{suffix}_foreground.png'))
            b = int(48 * k)
            masked(full.resize((b, b), Image.LANCZOS), 'square').save(os.path.join(dd, f'ic_launcher{suffix}.png'))
            masked(full.resize((b, b), Image.LANCZOS), 'round').save(os.path.join(dd, f'ic_launcher{suffix}_round.png'))
        any26 = os.path.join(RES, 'mipmap-anydpi-v26')
        os.makedirs(any26, exist_ok=True)
        xml = ('<?xml version="1.0" encoding="utf-8"?>\n'
               '<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">\n'
               f'  <background android:drawable="@mipmap/ic_launcher{suffix}_background" />\n'
               f'  <foreground android:drawable="@mipmap/ic_launcher{suffix}_foreground" />\n'
               f'  <monochrome android:drawable="@mipmap/ic_launcher{suffix}_foreground" />\n'
               '</adaptive-icon>\n')
        for fn in (f'ic_launcher{suffix}.xml', f'ic_launcher{suffix}_round.xml'):
            open(os.path.join(any26, fn), 'w').write(xml)

        logo.resize((512, 512), Image.LANCZOS).save(os.path.join(BRAND, f'logo-{variant}.png'))
        full.save(os.path.join(BRAND, 'icon_full.png' if variant == 'dark' else 'icon_full_light.png'))
        if variant == 'dark':
            logo.resize((512, 512), Image.LANCZOS).save(os.path.join(BRAND, 'logo.png'))
            bg.save(os.path.join(BRAND, 'icon_background.png'))
            fg.save(os.path.join(BRAND, 'icon_foreground.png'))
            sq = masked(full.resize((512, 512), Image.LANCZOS), 'square')
            sq.save(os.path.join(ROOT, 'Ynhuit', 'Assets', 'Icon.png'))
            sq.save(os.path.join(BRAND, 'app.ico'),
                    sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    print('fox icons ok')


if __name__ == '__main__':
    main()
