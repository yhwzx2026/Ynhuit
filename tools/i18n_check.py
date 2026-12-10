#!/usr/bin/env python3
"""i18n 进度检查（Duxiva 客户端）。

用法：python3 tools/i18n_check.py [--list] [--area Views/Shell]
  - 统计 .axaml / .cs 里仍未翻译的中文字符串字面量（按文件排序），跳过：
      注释（// /// /* */ <!-- -->）、Mock 数据（Services/Data/Mock、MockDataService、Models/Mock*、Assets/Mock）、
      带 `i18n:keep` 标记的行（规范值 / 品牌等有意保留的中文）、Loc.V("…") 的参数。
  - 对比 Assets/i18n/zh-CN.json 与 en.json 的键：缺失键、值为空、en 里仍含中文（val.简体中文 除外）。
  - 检查代码里 Loc.T("…") / {loc:Tr …} 引用的键是否都在 zh-CN.json 里（动态拼接的键跳过）。
退出码：键不一致或引用了不存在的键时为 1（未翻译字面量只报告不失败，方便分批推进）。
"""
import json, os, re, sys

ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "Duxiva")
I18N = os.path.join(ROOT, "Assets", "i18n")
HAN = re.compile(r"[\u3400-\u9fff\uf900-\ufaff]")
EXCLUDE = ("/bin/", "/obj/", "/Services/Data/Mock/", "/Assets/", "MockDataService.cs", "/Models/Mock")
KEEP_EN = {"val.简体中文"}

args = sys.argv[1:]
show_list = "--list" in args
area = args[args.index("--area") + 1] if "--area" in args else None


def strip_comments_cs(text):
    # 去掉块注释，保留换行以便行号对齐
    text = re.sub(r"/\*.*?\*/", lambda m: "\n" * m.group(0).count("\n"), text, flags=re.S)
    return text


CS_STR = re.compile(r'\$?@?"(?:[^"\\\n]|\\.)*"')


def cs_literals(path):
    text = strip_comments_cs(open(path, encoding="utf-8").read())
    for no, line in enumerate(text.split("\n"), 1):
        if "i18n:keep" in line:
            continue
        code = line
        # 去行尾注释（粗略：// 不在字符串内）
        out, i, in_str = "", 0, False
        while i < len(code):
            ch = code[i]
            if ch == '"' and (i == 0 or code[i - 1] != "\\"):
                in_str = not in_str
            if not in_str and code.startswith("//", i):
                break
            out += ch; i += 1
        code = re.sub(r'Loc\.V\(\s*"[^"]*"\s*\)', "", out)
        for m in CS_STR.finditer(code):
            if HAN.search(m.group(0)):
                yield no, m.group(0)


def axaml_literals(path):
    text = open(path, encoding="utf-8").read()
    text = re.sub(r"<!--.*?-->", lambda m: "\n" * m.group(0).count("\n"), text, flags=re.S)
    for no, line in enumerate(text.split("\n"), 1):
        if "i18n:keep" in line:
            continue
        for m in re.finditer(r'(\w[\w.:]*)="([^"]*)"', line):
            if HAN.search(m.group(2)):
                yield no, f'{m.group(1)}="{m.group(2)}"'
        # 元素内容里的中文（<TextBlock>文字</TextBlock>、<Run>…）
        for m in re.finditer(r">([^<>]*)<", line):
            if HAN.search(m.group(1)):
                yield no, m.group(1).strip()


def load(name):
    return json.load(open(os.path.join(I18N, name), encoding="utf-8"))


zh, en = load("zh-CN.json"), load("en.json")
problems = 0

# ── 未翻译字面量 ──
counts, details = {}, []
for dp, _, fs in os.walk(ROOT):
    for f in fs:
        p = os.path.join(dp, f)
        rel = os.path.relpath(p, ROOT).replace(os.sep, "/")
        if any(x in "/" + rel for x in EXCLUDE):
            continue
        if area and not rel.startswith(area):
            continue
        if f.endswith(".cs"):
            hits = list(cs_literals(p))
        elif f.endswith(".axaml"):
            hits = list(axaml_literals(p))
        else:
            continue
        if hits:
            counts[rel] = len(hits)
            details += [(rel, n, s) for n, s in hits]

print(f"== 未翻译中文字面量：{sum(counts.values())} 处 / {len(counts)} 个文件" + (f"（范围 {area}）" if area else ""))
for rel, n in sorted(counts.items(), key=lambda kv: (-kv[1], kv[0])):
    print(f"  {n:4d}  {rel}")
if show_list:
    for rel, n, s in details:
        print(f"    {rel}:{n}: {s[:100]}")

# ── 键一致性 ──
miss_en = sorted(set(zh) - set(en))
miss_zh = sorted(set(en) - set(zh))
empty = sorted(k for d in (zh, en) for k, v in d.items() if not str(v).strip())
han_en = sorted(k for k, v in en.items() if HAN.search(v) and k not in KEEP_EN)
print(f"== 键：zh-CN {len(zh)} / en {len(en)}；en 缺 {len(miss_en)}，zh 缺 {len(miss_zh)}，空值 {len(empty)}，en 含中文 {len(han_en)}")
for k in miss_en: print("  en 缺：", k)
for k in miss_zh: print("  zh 缺：", k)
for k in empty: print("  空值：", k)
for k in han_en: print("  en 含中文：", k)
problems += len(miss_en) + len(miss_zh) + len(empty)

# ── 代码引用的键 ──
refs = set()
for dp, _, fs in os.walk(ROOT):
    if "/bin" in dp or "/obj" in dp:
        continue
    for f in fs:
        if not f.endswith((".cs", ".axaml")):
            continue
        t = open(os.path.join(dp, f), encoding="utf-8").read()
        t = "\n".join(l for l in t.split("\n") if not l.lstrip().startswith(("//", "<!--")))   # 注释里的示例键不算
        refs |= set(re.findall(r'Loc\.[TP]\(\s*"([\w.\-]+)"', t))
        refs |= set(re.findall(r'\bT\(\s*"([\w.\-]+\.[\w.\-]+)"', t))
        refs |= set(re.findall(r"\{loc:Tr\s+([\w.\-]+)\}", t))
        refs |= set(re.findall(r"ConverterParameter=([\w\-]+\.[\w.\-]+)\}", t))
plural = {k.rsplit(".", 1)[0] for k in zh if k.endswith((".one", ".other"))}
missing_refs = sorted(r for r in refs if r not in zh and r not in plural)
print(f"== 代码引用键 {len(refs)} 个，词典里不存在 {len(missing_refs)} 个")
for r in missing_refs: print("  缺键：", r)
problems += len(missing_refs)
sys.exit(1 if problems else 0)
