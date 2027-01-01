# Third-party notices

## Phosphor Icons
- Used in: `Styles/IconsPhosphor.axaml` (path data from `@phosphor-icons/core` 2.1.1, regular / fill weights)
- Source: https://github.com/phosphor-icons/core · https://phosphoricons.com
- License: MIT

MIT License

Copyright (c) 2023 Phosphor Icons

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Radix Icons
- Used in: `Styles/IconsRadix.axaml` (path data from `@radix-ui/react-icons` 1.3.2)
- Source: https://github.com/radix-ui/icons · https://www.radix-ui.com/icons
- License: MIT

MIT License

Copyright (c) 2022 WorkOS

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Noto Color Emoji
- Used in: `Assets/Fonts/NotoColorEmoji.ttf` (referenced by `Platform/FontSetup.cs` and `Styles/Tokens.axaml`)
- Source: https://github.com/googlefonts/noto-emoji (`fonts/NotoColorEmoji.ttf`)
- License: SIL Open Font License 1.1 (see `Assets/Fonts/OFL.txt` and the full text below)
- Note: the font binary is NOT shipped in this repository. Download the full upstream font and place it at `Assets/Fonts/NotoColorEmoji.ttf` (see README, "资源获取 · 字体获取"). The previous 1428-codepoint subset was a custom cut and is not provided; use the full upstream font.

## Noto Sans SC
- Used in: the generated subset font in `Assets/Fonts/` (referenced by `Platform/FontSetup.cs`)
- Source: https://github.com/notofonts/noto-cjk (`Sans/SubsetOTF/SC/NotoSansSC-Regular.otf`)
- License: SIL Open Font License 1.1 (see `Assets/Fonts/OFL.txt` and the full text below)
- Note: neither the full font nor the generated subset is shipped in this repository. Download the full upstream font and run `python3 tools/make_font_subset.py <完整 NotoSansSC-Regular.otf>` to generate the GB2312 subset in `Assets/Fonts/` (see README, "资源获取 · 字体获取").

## SIL Open Font License 1.1 (applies to Noto Color Emoji and Noto Sans SC above)
This Font Software is licensed under the SIL Open Font License,
Version 1.1.

This license is copied below, and is also available with a FAQ at:
http://scripts.sil.org/OFL

-----------------------------------------------------------
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
-----------------------------------------------------------

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font
creation efforts of academic and linguistic communities, and to
provide a free and open framework in which fonts may be shared and
improved in partnership with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded,
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply to
any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software
components as distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to,
deleting, or substituting -- in part or in whole -- any of the
components of the Original Version, by changing formats or by porting
the Font Software to a new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION & CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining
a copy of the Font Software, to use, study, copy, merge, embed,
modify, redistribute, and sell modified and unmodified copies of the
Font Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components, in
Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the
corresponding Copyright Holder. This restriction only applies to the
primary font name as presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to promote, endorse or advertise any
Modified Version, except to acknowledge the contribution(s) of the
Copyright Holder(s) and the Author(s) or with their explicit written
permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created using
the Font Software.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE
COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM
OTHER DEALINGS IN THE FONT SOFTWARE.

## province-city-china
- Used in: `Assets/china_regions.json` (derived administrative division data for the profile location picker)
- License: MIT

## Avalonia.Controls.ColorPicker
- Used in: flair colour picker (12.2.1)
- License: MIT

## ML Kit Translate (.NET binding)
- Used in: optional on-device translation engine (Xamarin.Google.MLKit.Translate 117.0.3.9)
- License: Microsoft binding MIT; the Java library com.google.mlkit:translate is under the ML Kit Terms of Service

## CSharpMath.Avalonia
- Used in: LaTeX formula rendering (1.0.0-pre.2)
- License: MIT

## Ynhuit.ListKit 机制来源

以下为机制/算法借鉴、代码自写，未复制第三方源码：

- AndroidX RecyclerView（Apache-2.0）：GapWorker deadline 预取、锚点+fill 窗口、回收分池思想。
- AOSP VelocityTracker（Apache-2.0）：LSQ2 二次最小二乘测速算法思想，C# 自写（文件头已标注）。
- Airbnb Epoxy（Apache-2.0）：不可变快照、generation 丢弃过期、payload 局部重绑纪律。
- Maui.VirtualListView / Redth（MIT）：MeasureInvalidated 合并、Key+Revision diff、Key 锚点、池策略思想；恢复失败改静默放弃。
- OverScroller/Choreographer（AOSP，Apache-2.0）：未启用。

## Telegram for Android（机制参考）

- Used in: 滚动与媒体管线机制参考（布局预计算、解码队列与取消、动画闸门），独立实现，未使用其代码
- Source: https://github.com/TelegramMessenger/Telegram-Android
- License: GNU GPL v2 or later (mechanism reference only; no code copied)
