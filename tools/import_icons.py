#!/usr/bin/env python3
"""
导入第三方图标 → Avalonia StreamGeometry 资源。

  Phosphor Icons (MIT)  npm @phosphor-icons/core   assets/<weight>/<name>[-<weight>].svg，256x256
  Radix Icons    (MIT)  npm @radix-ui/react-icons  dist/react-icons.cjs.development.js，15x15

用法：
    python3 tools/import_icons.py            # 需要时自动 `npm pack` 到 tools/.icon-cache/
输出：
    Ynhuit/Styles/IconsPhosphor.axaml   键名 Ph.<PascalName>[Bold|Fill]
    Ynhuit/Styles/IconsRadix.axaml      键名 Rx.<PascalName>

加图标：把名字加进下面的 PHOSPHOR / RADIX 列表，重新运行即可。
路径会被重新分词输出（显式空格分隔，兼容 SVG 紧凑写法与弧线标志）。
填充规则：Avalonia 路径语法 F0 = EvenOdd（默认），F1 = NonZero。
  Phosphor 按 SVG 默认 nonzero → 前缀 F1；Radix 声明 fill-rule="evenodd" → 前缀 F0。
"""
import os, re, subprocess, sys, tarfile, glob

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
STYLES = os.path.join(ROOT, 'Ynhuit', 'Styles')
CACHE = os.path.join(HERE, '.icon-cache')

PH_PKG = '@phosphor-icons/core@2.1.1'
RX_PKG = '@radix-ui/react-icons@1.3.2'

# (phosphor 名, 字重)  字重: regular | bold | fill
PHOSPHOR = [(n, 'regular') for n in '''
arrow-fat-up arrow-fat-down arrow-fat-line-up arrows-down-up arrow-left arrow-down arrow-bend-up-left
arrow-square-out arrows-out arrows-in arrows-clockwise
caret-left caret-right caret-up caret-down caret-up-down
chat-circle chat-circle-dots note-pencil share-fat share-network repeat link copy paper-plane-right
medal trophy bookmark-simple eye eye-slash flag dots-three magnifying-glass bell bell-slash bell-ringing
plus x x-circle check checks house tray compass user user-circle users-three robot list
gear-six pencil-simple trash lock key globe translate image article video camera sliders-horizontal
shield shield-check shield-plus shield-star identification-card detective trend-up clock clock-clockwise
star heart rocket-launch rows lightbulb scroll push-pin megaphone speaker-high speaker-slash
play-circle warning seal-warning info tag minus-circle fire prohibit bug envelope-simple question
phone square circle download-simple at text-b text-italic text-strikethrough list-bullets text-aa
sign-out moon plus-circle arrow-bend-up-right table code-block asterisk text-h columns function
'''.split()] + [(n, 'fill') for n in '''
arrow-fat-up arrow-fat-down bookmark-simple house bell robot user-circle play pause play-circle
check-square radio-button image shield chat-circle-dots plus-circle compass tray
'''.split()]

RADIX = '''
arrow-left arrow-down chevron-right gear person avatar bell lock-closed globe eye-open eye-closed
moon sun half-2 mix exit chat-bubble envelope-closed question-mark-circled font-size accessibility
video image external-link circle radiobutton face star file-text magnifying-glass exclamation-triangle
rows code chevron-down arrow-up drag-handle-dots-2 opacity layout info-circled speaker-loud mobile home plus-circled rocket
'''.split()


def pascal(name):
    return ''.join(p[:1].upper() + p[1:] for p in re.split(r'[-_]', name) if p)


# ---------- 获取包 ----------
def ensure_pkg(spec):
    os.makedirs(CACHE, exist_ok=True)
    base = spec.lstrip('@').replace('/', '-').replace('@', '-')
    dest = os.path.join(CACHE, base)
    if os.path.isdir(os.path.join(dest, 'package')):
        return os.path.join(dest, 'package')
    tgz = glob.glob(os.path.join(CACHE, base + '*.tgz'))
    if not tgz:
        subprocess.run(['npm', 'pack', spec, '--silent'], cwd=CACHE, check=True)
        tgz = glob.glob(os.path.join(CACHE, base + '*.tgz'))
    os.makedirs(dest, exist_ok=True)
    with tarfile.open(tgz[0]) as t:
        t.extractall(dest, filter="data") if sys.version_info >= (3, 12) else t.extractall(dest)
    return os.path.join(dest, 'package')


# ---------- SVG 路径分词 → 规范化输出 ----------
NUM = re.compile(r'[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?')
ARGC = dict(M=2, L=2, H=1, V=1, C=6, S=4, Q=4, T=2, A=7, Z=0)


def fmt(v):
    s = ('%.4f' % v).rstrip('0').rstrip('.')
    return '0' if s in ('-0', '') else s


def normalize(d):
    out, i, cmd = [], 0, None
    while i < len(d):
        ch = d[i]
        if ch in ' ,\t\r\n':
            i += 1; continue
        if ch.isalpha():
            cmd = ch; i += 1
            out.append(cmd)
            if cmd in 'Zz':
                cmd = None
            continue
        if cmd is None:
            raise ValueError('number without command at %d in %r' % (i, d[:60]))
        n = ARGC[cmd.upper()]
        args = []
        while len(args) < n:
            while i < len(d) and d[i] in ' ,\t\r\n':
                i += 1
            if cmd.upper() == 'A' and len(args) in (3, 4):   # 弧线标志：单个 0/1
                args.append(float(d[i])); i += 1; continue
            m = NUM.match(d, i)
            if not m:
                raise ValueError('bad number at %d in %r' % (i, d[i:i + 20]))
            args.append(float(m.group())); i = m.end()
        out.append(' '.join(fmt(a) if not (cmd.upper() == 'A' and k in (3, 4)) else str(int(a))
                            for k, a in enumerate(args)))
        if cmd == 'M': cmd = 'L'          # 隐式后续坐标
        elif cmd == 'm': cmd = 'l'
    return ' '.join(out)


def shape_to_path(tag, attrs):
    a = dict(re.findall(r'([\w-]+)="([^"]*)"', attrs))
    if tag == 'path':
        return a['d']
    if tag == 'circle':
        cx, cy, r = float(a['cx']), float(a['cy']), float(a['r'])
        return 'M%s %s A%s %s 0 1 0 %s %s A%s %s 0 1 0 %s %s Z' % (
            cx - r, cy, r, r, cx + r, cy, r, r, cx - r, cy)
    if tag == 'rect':
        x, y, w, h = (float(a.get(k, 0)) for k in ('x', 'y', 'width', 'height'))
        return 'M%s %s H%s V%s H%s Z' % (x, y, x + w, y + h, x)
    raise ValueError('unsupported element <%s>' % tag)


def phosphor(pkg, name, weight):
    fn = name if weight == 'regular' else '%s-%s' % (name, weight)
    svg = open(os.path.join(pkg, 'assets', weight, fn + '.svg')).read()
    if 'stroke-width' in svg:
        raise ValueError('%s: stroke-based svg not supported' % fn)
    parts = [shape_to_path(t, at) for t, at in re.findall(r'<(path|circle|rect)\b([^>]*)/?>', svg)]
    if not parts:
        raise ValueError('%s: no shapes' % fn)
    key = 'Ph.' + pascal(name) + ('' if weight == 'regular' else pascal(weight))
    return key, 'F1 ' + ' '.join(normalize(p) for p in parts)


def radix_all(pkg):
    js = open(os.path.join(pkg, 'dist', 'react-icons.cjs.development.js')).read()
    icons = {}
    for m in re.finditer(r'var (\w+)Icon = /\*#__PURE__\*/React\.forwardRef\((.*?)\n\}\);', js, re.S):
        icons[m.group(1)] = m.group(2)
    return icons


def radix(icons, name):
    body = icons.get(pascal(name))
    if body is None:
        raise KeyError('radix icon not found: ' + name)
    paths = re.findall(r'React\.createElement\("path", \{(.*?)\}\)', body, re.S)
    if not paths or 'stroke' in body.split('React.createElement("path"')[1]:
        raise ValueError('radix %s: no fill path / stroke-based' % name)
    ds, rules = [], set()
    for p in paths:
        ds.append(re.search(r'd: "([^"]+)"', p).group(1))
        rules.add('evenodd' if 'evenodd' in p else 'nonzero')
    prefix = 'F0 ' if rules == {'evenodd'} else 'F1 '
    return 'Rx.' + pascal(name), prefix + ' '.join(normalize(d) for d in ds)


def write(path, header, items):
    lines = ['<ResourceDictionary xmlns="https://github.com/avaloniaui"',
             '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
             '    <!-- ' + header + ' -->',
             '    <!-- 由 tools/import_icons.py 生成，请勿手改 -->']
    for k, d in sorted(items):
        lines.append('    <StreamGeometry x:Key="%s">%s</StreamGeometry>' % (k, d))
    lines.append('</ResourceDictionary>')
    open(path, 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
    print('wrote %s (%d icons)' % (os.path.relpath(path, ROOT), len(items)))


def main():
    ph = ensure_pkg(PH_PKG)
    rx = ensure_pkg(RX_PKG)
    write(os.path.join(STYLES, 'IconsPhosphor.axaml'),
          'Phosphor Icons %s (MIT, https://phosphoricons.com) 256x256 viewBox' % PH_PKG.split('@')[-1],
          dict(phosphor(ph, n, w) for n, w in PHOSPHOR).items())
    icons = radix_all(rx)
    write(os.path.join(STYLES, 'IconsRadix.axaml'),
          'Radix Icons %s (MIT, https://www.radix-ui.com/icons) 15x15 viewBox' % RX_PKG.split('@')[-1],
          dict(radix(icons, n) for n in RADIX).items())


if __name__ == '__main__':
    main()
