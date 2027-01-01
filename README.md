# Ynhuit

Ynhuit 是一个基于云湖社区的论坛客户端，使用云湖账号登录，浏览社区、帖子与评论，参与讨论。更自由的空间。

当前版本：1.0.012（Android，arm64）。

## 功能

- 社区：浏览与关注社区（板块），查看帖子列表；创建社区，版主工具（置顶、精华、移动文章、版规与简介）
- 帖子：阅读长文、图片与视频帖，投票、评论、收藏、分享；帖子正文内嵌视频、音乐、文档与仓库卡片
- 评论：多层回复，支持引用回复
- 编辑器：Markdown 兼容模式与普通发帖双模式，标识（flair）、图片对比、公式渲染（LaTeX 与化学式）
- 搜索：按帖子、社区、媒体、评论搜索，支持深度询问
- 消息：私信、群聊、机器人对话，社区通知集中在通知页；聊天内的帖子与社区卡片
- 视频：站内视频卡片播放（Bilibili / YouTube / niconico / AcFun）
- 音乐：正文与信息流里的音乐链接卡片，胶囊播放器（网易云音乐可站内播放）
- 文档嵌入：帖子正文内嵌文档卡片（飞书 / 腾讯文档等），仓库链接卡片（GitHub / Gitee / GitLab）
- 翻译：可选的端侧翻译（ML Kit，手动开启后下载模型）
- 其他：深浅色主题与启动图标跟随、应用内更新检查、开发者选项（设置页连点版本号解锁）

未在公开文档中证实的接口，本公开版已暂缓，未放进来，相关功能在应用内显示为暂未开放。

## 运行

- Android：先安装 android workload，再构建 Android 工程（`Ynhuit.Android`），需连接设备或模拟器；Release 为 arm64 并开启 AOT
- 桌面预览：运行桌面工程（`Ynhuit.Desktop`），默认手机比例窗口，可自由缩放，最小 320×520

## 资源获取（构建前必读）

本仓库不直接存放字体二进制和生成的启动图标，构建前按下面两步准备，否则构建会因缺少图标或字体文件失败。

### 字体

- 中文字体：上游 [notofonts/noto-cjk](https://github.com/notofonts/noto-cjk)，SIL OFL 1.1，完整文件在 `Sans/SubsetOTF/SC/NotoSansSC-Regular.otf`。下载后生成子集（需要 fonttools）：
  `python3 tools/make_font_subset.py <完整字体文件>`
- Emoji 字体：上游 [googlefonts/noto-emoji](https://github.com/googlefonts/noto-emoji)，SIL OFL 1.1，完整文件在 `fonts/NotoColorEmoji.ttf`。下载后直接放到应用工程的 `Ynhuit/Assets/Fonts/` 目录下即可。
- 许可证文本保留在应用工程的 `Ynhuit/Assets/Fonts/OFL.txt`；字体缺失时应用回落到系统字体。

### 图标

- 应用图标：源图在 `tools/brand-source/`（浅色与深色两张），运行下面命令重新生成全部输出（Android 启动图标与应用内品牌图，需要 Pillow）：
  `python3 tools/make_icons.py`
- 界面图标：Phosphor Icons（npm `@phosphor-icons/core@2.1.1`，MIT）与 Radix Icons（npm `@radix-ui/react-icons@1.3.2`，MIT），运行 `python3 tools/import_icons.py` 会自动获取并重新生成两个图标文件（文本格式，已在仓库里）。

### 演示图片已移除

公开版移除了只在演示数据里用到的图片，真实数据来自服务端，不用这些文件。演示模式下相关位置会显示占位。

## 接口来源

云湖社区接口的公开整理见 [yhchatAPI](https://github.com/yh-Tpdev/yhchatAPI)，聊天部分的定义对照 [Murexide](https://github.com/murexide-project)；未在公开文档或上述仓库中证实的接口，本公开版已暂缓，未放进来。

完整致谢见应用内设置 › 帮助 › 关于 › 致谢，以及 `THIRD_PARTY_NOTICES.md`。

## 版权

Copyright © 2026 Tory. All rights reserved.
