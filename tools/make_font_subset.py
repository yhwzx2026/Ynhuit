#!/usr/bin/env python3
"""把 Noto Sans SC（OFL）子集化为 Duxiva/Assets/Fonts/NotoSansSC-Duxiva.otf。
字符集：GB2312 全部 + ASCII/Latin-1/Latin Extended-A + 通用标点、箭头、带圈数字、CJK 标点、全角形式
+ 仓库源码/假数据里出现的所有字符（防止漏字）。
用法：python3 tools/make_font_subset.py <完整 NotoSansSC-Regular.otf>
"""
import os, sys, glob, subprocess
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
src = sys.argv[1]
out = os.path.join(root, "Duxiva", "Assets", "Fonts", "NotoSansSC-Duxiva.otf")
chars = set()
for hi in range(0xA1, 0xF8):
    for lo in range(0xA1, 0xFF):
        try: chars.add(bytes([hi, lo]).decode("gb2312"))
        except UnicodeDecodeError: pass
ranges = [(0x20, 0x7E), (0xA0, 0x17F), (0x2000, 0x206F), (0x20A0, 0x20BF), (0x2100, 0x215F),
          (0x2190, 0x21FF), (0x2460, 0x24FF), (0x2500, 0x257F), (0x25A0, 0x25FF), (0x2600, 0x26FF),
          (0x3000, 0x303F), (0x3200, 0x32FF), (0xFE30, 0xFE4F), (0xFF00, 0xFFEF)]
for a, b in ranges:
    chars.update(chr(c) for c in range(a, b + 1))
for pat in ("**/*.axaml", "**/*.cs", "**/*.json"):
    for f in glob.glob(os.path.join(root, "Duxiva", pat), recursive=True):
        if "/obj/" in f or "/bin/" in f: continue
        chars.update(open(f, encoding="utf-8", errors="ignore").read())
chars = {c for c in chars if ord(c) >= 0x20}
txt = os.path.join("/tmp", "dx_subset_chars.txt")
open(txt, "w", encoding="utf-8").write("".join(sorted(chars)))
os.makedirs(os.path.dirname(out), exist_ok=True)
subprocess.check_call([sys.executable, "-m", "fontTools.subset", src, f"--text-file={txt}",
    f"--output-file={out}", "--layout-features=*", "--no-hinting",
    "--name-IDs=*", "--name-languages=*", "--notdef-outline"])
print(out, os.path.getsize(out), "bytes,", len(chars), "chars")
