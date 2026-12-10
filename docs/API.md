# 后端接口契约（v1）

界面里所有**内容**（帖子标题/正文、用户名、社区名与简介、评论、头像、横幅、帖子图片、视频帧、广告、热门搜索……）
都来自下面这些接口；界面自身的**固定文案**（「搜索 Ynhuit」「加入对话」等按钮/标题）仍写在 XAML 里。

- 客户端接口：`Services/Data/IDataServices.cs`
- Mock 实现：`Services/Data/Mock/MockServices.cs`（默认）
- Http 实现：`Services/Data/Http/HttpServices.cs`（路径只在这里定义）
- 每个接口的**样例响应**：`docs/api-samples/`——**服务端真实形状**（B1-2 起）：由 Mock 数据转换、字段集合按服务端的 Go DTO 校验生成（`work/snap/gen_server_fixtures.py`）
- 服务端 DTO → 界面模型：`Services/Data/Http/ServerContracts.cs`（响应 / 请求 DTO）+ `ServerMappers.cs`（映射函数）

## 切换到服务器

```csharp
// Android: MainActivity / Desktop: Program.Main，在创建界面之前
AppConfig.Current.UseMock = false;
AppConfig.Current.ApiBaseUrl = "https://api.your-server.com/v1/";
// 登录后提供 Token（可选）：
// new AppServices(DataServices.Create(AppConfig.Current, new MyTokenProvider()))
```

## 通用约定

| 项 | 约定 |
|---|---|
| 格式 | JSON，UTF-8，字段一律 snake_case（请求和响应都是，如 `my_vote`、`next_cursor`） |
| 鉴权 | `Authorization: Bearer <token>`（`IAuthTokenProvider` 提供） |
| 成功信封 | 2xx 响应体 `{"data": …}`；客户端 `ApiClient` 统一拆 `data`（也兼容未包裹的响应）。204 无响应体 |
| 错误 | 非 2xx，响应体 `{"error":{"code":"not_found","message":"给用户看的错误文案","details":{…}}}`；客户端抛 `ApiException`（`StatusCode`、`Code`、`Message`、`Details`），直接提示 `message` |
| 分页 | `{"data":[…],"next_cursor":"…"\|null}`，`next_cursor` 为 null 表示没有更多；下一页带 `?cursor=`。客户端映射为 `PagedResult<T>`（`Items`、`NextCursor`） |
| 时间 | RFC 3339 UTC 字符串，如 `"2026-11-02T08:00:00Z"` |
| 图片字段 | `http(s)://` 完整地址（推荐 CDN）；也兼容 `avares://` 或本地资源文件名（Mock 用） |
| Id | 服务端用裸 UUID；投票 / 举报按类型分 `posts/{id}` 与 `comments/{id}`，客户端按 `t1_` 前缀或「来自评论列表 / 发评论」判定为评论，其余视为帖子（`ApiClient.ThingPath`） |
| 未实现路由 | 标 ⏳ 的接口服务端还没有：客户端保留调用，404/405/501 统一抛 `ApiException("该功能暂未开放")`，界面照常 Toast（`HttpCompat.Pending`） |
| 请求体 | 服务端 `DisallowUnknownFields`：多发一个字段就 400 `unknown field`，所以 Http 层把界面模型转换成 `Http/ServerContracts.cs` 里的服务端 DTO 再发 |
| 投票 | `my_vote`：1 赞 / -1 踩 / 0 无 |

## 接口列表

| 方法 | 路径 | 返回 | 用在 |
|---|---|---|---|
| GET | `feed/home?cursor=` | `PagedResult<Post>` | 首页信息流 |
| GET | `posts/{id}` | `Post` | 帖子详情 |
| GET | `posts/{id}/comments?sort=best\|top\|new` | `Comment[]`（树，`replies` 嵌套） | 帖子 / 视频评论 |
| GET | ⏳ `posts/{id}/ad` | `Ad`，没有广告返回 404 | 视频帖广告卡 |
| POST | `posts/{id}/comments` `{parent_id?, body}` | `Comment` | 发表评论 / 回复 |
| POST | `posts/{id}/vote` · `comments/{id}/vote` `{dir: 1\|0\|-1}` | `{dir, score}` | 帖子、评论赞踩 |
| POST | ⏳ `things/{id}/save` `{value}` | 2xx | 帖子 / 评论菜单「保存」、分享面板「保存」 |
| POST | ⏳ `things/{id}/follow` `{value}` | 2xx | 「关注帖子」「关注评论」 |
| POST | `posts/{id}/report` · `comments/{id}/report` `{reason, rule_id?, note?}` | `Report`（201，重复举报 200） | 「举报」：站规原因 `reason=spam…`；社区规则 `reason=community_rule` + `rule_id` |
| GET | ⏳ `things/{id}/share-link` | `{url}` | 复制链接、分享至各 App；Post 带 `permalink` 时客户端直接用 |
| POST | ⏳ `posts/{id}/hide` | 2xx | 帖子菜单「隐藏」 |
| POST | ⏳ `users/{name}/block` | 2xx | 「屏蔽账户」 |
| PATCH / DELETE | `posts/{id}` `{body?, nsfw?, spoiler?}` · `comments/{id}` `{body}` | `Post` / `Comment`；DELETE 204 | 作者本人的「编辑」「删除」（见「编辑与删除」） |
| POST | `media` `{content_type, size}` → PUT 字节到 `upload.url` → `POST media/{id}/complete` | `{media, upload{method:"PUT", url, headers, expires_at}}`；complete 返回 `Media {id, status, url…}` | 选图片 / 视频后立即上传。PUT 是预签名地址，带上 `upload.headers`、不带 Bearer；complete 后仍 `processing` 时客户端再 `GET media/{id}` 取地址 |
| POST | `communities/{name}/posts` `{kind: text\|link\|image\|video, title, body?, url?, nsfw?, spoiler?, client_id?, media_ids?}` | `Post` | 发帖。服务端暂不支持 poll / AMA / 引用评论 / 转载（这些字段客户端不发送，poll 会被 400） |
| GET | `posts/{id}/comments/search?q=` | `Comment[]`（扁平） | 帖子详情顶栏「搜索评论」 |
| GET | ⏳ `things/{id}/awards` | `AwardCatalog {balance, notice, awards[{id,name,icon,cost}]}` | 「给予奖励」弹窗（帖子菜单、评论奖章按钮） |
| POST | ⏳ `things/{id}/awards` `{award_id, message?}` | 2xx | 赠送奖励 |
| GET | `communities/{name}` + `communities/{name}/rules` + `communities/{name}/members?role=owner` / `?role=moderator` | 客户端拼成 `CommunityAbout`：简介 ← `description`，规则 ← rules `{title, description}`，版主 ← members `username` | 社区「关于」页（规则 / 版主取不到时留空；widgets、installed_apps 服务端暂无） |
| GET / PUT | `communities/{name}/bell` `{level}` | `{level}` | 铃铛弹窗 / 「获取社区提醒」：`all` `popular` `off` |
| PUT | ⏳ `communities/{name}/mute` `{value}` | 2xx | 静音社区 |
| POST | ⏳ `communities/{name}/modmail` `{subject, body}` | 2xx | 「向版主发送消息」 |
| GET | `users/{name}/posts?sort=&t=&filter=&cursor=` | `PagedResult<Post>` | 个人主页帖子 + 「信息流选项」（sort `hot/new/top/controversial`，t `hour/day/week/month/year/all`，filter `all/posts/comments`） |
| GET | ⏳ `users/{name}/stats` | `{posts, comments}` | 「发帖数量」弹窗 |
| GET | ⏳ `users/{name}/achievements` | `AchievementCategory[] {title, unlocked, total, items[{id,name,icon,unlocked,subtitle,progress}]}` | 成就页 |
| GET + PATCH | 头像：`GET media/{id}` 取 `url` → `PATCH me {avatar_url}` | `Me` | 编辑资料：更换头像（先上传） |
| POST | ⏳ `me/profile/banner` `{media_id}` | `Account` | 更换横幅（服务端暂无 banner 字段） |
| GET | `posts/{id}/report-reasons` · `comments/{id}/report-reasons` | `{site[{reason,title}], rules[{id,title,description,applies_to}]}` | 举报弹窗的原因。客户端摊平成 `ReportReason`：站规 `id=reason`，社区规则 `id="rule:{规则id}"` |
| POST | ⏳ `communities/{name}/posts` + `crosspost_parent_id` | `Post`（带 `crosspost_parent {id, community, author, title, thumb, score, comment_count}`） | 转帖（帖子菜单「转载到社区」/ 详情页转帖按钮 → 转帖编辑页：选已加入社区、标题可选、原帖卡片预览）。服务端 `createRequest` 只收 `kind,title,body,url,nsfw,spoiler,client_id,media_ids` 且拒绝未知字段，Post DTO 也没有原帖字段：客户端带 `crosspostOf` 时不发请求，直接提示「该功能暂未开放」；Mock 会生成带嵌入原帖卡片的帖子 |
| POST | ⏳ 发到个人主页（`u_`/`m/` 个人主页社区） | `Post` | 转帖目标「我的个人主页」/ 分享面板「转载到个人资料」。服务端社区表没有个人主页社区类型：该选项灰显并提示「该功能暂未开放」（`CreatePostRequest.toProfile`） |
| GET | ⏳ `things/{id}/original` | `{title, body, language}` | 「显示原内容」（帖子 / 评论翻译前的原文） |
| GET | ⏳ `gifs/search?q=` | `GifDto[] {id, url, previewUrl}` | 评论输入框 GIF 面板（q 为空 = 热门） |
| GET | ⏳ `me/custom-feeds?community=` | `CustomFeed[] {id, name, iconColor, communityCount, contains}` | 社区菜单「添加到定制信息流」 |
| POST | ⏳ `me/custom-feeds` `{name, community?}` | `CustomFeed` | 新建定制信息流 |
| PUT / DELETE | ⏳ `me/custom-feeds/{feedId}/communities/{name}` | 2xx | 加入 / 移出 |
| GET | ⏳ `communities/{name}/user-flair` | `{flairs[{id,text,background,textColor}], currentId, showFlair}` | 社区菜单「编辑标识」 |
| PUT | ⏳ `communities/{name}/user-flair` `{flairId?, showFlair}` | 2xx | 应用标识 |
| POST | ⏳ `me/social-links` `{links[{platform,label,url}]}` | `Account` | 编辑资料「社交媒体链接」（整组替换，最多 5 个） |
| — | ⏳ 投票帖（`kind: "poll"` + `poll`）：服务端暂不支持 | | 投票帖 |

> **B1-1 路径对齐（2026-11-03）**：上表写接口的路径 / 方法 / 请求体已按服务端对齐，`tools/fakesrv.py` 同步（旧路径一律 404，写接口拒绝未知字段）。**读接口的响应形状**（Post 的 `community`/`vote`/`media`、评论树是扁平 `parent_id` 列表、Community 的 `icon_url`/`member_count`、Me 的 `username`）仍与客户端模型不同，只在发帖 / 改资料 / 关于页 / 举报原因做了映射，其余待后续统一适配。

> **B1-2 读模型（2026-11-03）**：读接口已按服务端真实响应解析再映射到界面模型（界面模型 / UI 不变）：
> - **Post**（post.DTO）：`community`→社区名，`author`(null=已删除/注销)→author，`vote`→myVote，`saved`→isSaved，`created_at`→age（「3 小时」客户端格式化），
>   `media[]`：image → image / gallery（≥2 张）/ imageAspect（width/height）；video → videoUrl / videoSeconds / 缩略图；embed → watch_url；链接帖无正文时把 `url` 放进正文。`hidden=true` 的帖子不显示。
> - **评论树**：服务端返回前序展平列表（`parent_id` / `depth`）；客户端请求 `sort=best|top|new&limit=50&depth=10&child_limit=20`，
>   顶层 `next_cursor` 最多续取 4 页，`more_cursor` 走 `GET comments/{id}/replies?cursor=` 最多 12 次，再按 parent_id 拼树（同级顺序沿用服务端排序）。
>   界面的 `qa / controversial / old` 服务端没有 → 按 `best` 请求。`distinguished=automod` → isApp + 默认折叠；`edited_at` → edited；头像色按用户名稳定生成。
> - **Community**（CommunityDTO）：`icon_url`/`banner_url`→icon/banner，`member_count`→statsLine「11.4k 位成员」，`viewer_role` 非空→isSubscribed，owner/moderator→isModerator。
>   关于页 = community + `rules`（RuleDTO，按 position）+ `members?role=owner|moderator`。热门社区 / 联想同样映射。
> - **Account**（MeDTO / PublicDTO）：`username`→name，`avatar_url`、`bio`→about、`hrosto`、`created_at`→accountAge（「2 年」）。`GET users/{username}` → `HttpAccountService.GetUserAsync`（界面暂未调用）。
> - **服务端暂缺、界面会用到的字段**：帖子 `flair`、`crosspost_count`、社区图标 / 颜色（post 里只有社区名）、作者头像、`is_subscribed`、`is_following`、award 数；
>   评论作者头像、award、关注；社区 `topic`、`flairs`、置顶帖 `pinned`、`activity_line`、通知级别 / 静音状态；账户粉丝数、成就数、横幅、社交链接；
>   链接帖的 `url` / `domain`（界面模型没有字段）；帖子列表的 flair 过滤；评论 `qa / controversial / old` 排序。

平台层（Android 实现 `IShareService`）：`SaveMediaAsync`（菜单「下载」→ MediaStore）、`PinShortcutAsync`（社区菜单「添加到主屏幕」→ ShortcutManager）。
| GET | `communities/{name}` | `Community` | 社区主页 |
| GET | `communities/{name}/posts?sort=&t=&flair=&cursor=` | `PagedResult<Post>` | 社区帖子、flair 筛选。sort `hot`（默认）/`new`/`top`，t 只随 top：`hour/day/week/month/year/all`（默认 day，其它排序带 t → 400）；游标绑定 sort。「上升」服务端暂无，客户端提示「该功能暂未开放」；排序按社区记在 settings.json `CommunitySorts` |
| POST / DELETE | `communities/{name}/join`（无请求体） | POST 返回 `Community`，DELETE 204 | 加入 / 退出 |
| PUT | ⏳ `communities/{name}/favorite` `{favorite}` | 2xx | 侧边栏星标 |
| GET | `communities/{name}`（服务端无查重接口） | 404 = 可用，200 = 已占用 | 创建社区命名 |
| POST | `communities` `{name, title, description, visibility: public\|restricted\|private, nsfw}` | `Community` | 创建社区完成（title 暂用 name；话题服务端不收） |
| GET | `me` | `Account` | 当前账户（启动时拉取） |
| GET | ⏳ `me/accounts` | `Account[]` | 账户切换弹窗 |
| PATCH | `me` `{display_name?, bio?, avatar_url?}` | `Me {id, username, display_name, bio, avatar_url, hrosto…}`（客户端映射成 `Account`） | 编辑资料保存（NSFW / 内容可见性服务端暂不收） |
| GET | `me/communities` | `Community[]` | 社区 Tab、侧边栏「你的社区」 |
| GET | `search/trending` | `{query}[]` | 搜索页热门 |
| GET | `search/popular-communities` | `{community, blurb}[]` | 搜索页热门社区 |
| GET | `search/suggest?q=` | `{queries[], communities[]}` | 输入联想 |
| GET | `search?q=&type=&sort=&time=&community=&cursor=` | 按 type：`Post[]` / `Comment[]`（带 `post_id`、`post_title`、`community`）/ `Community[]` / `User[]`（PublicDTO），`next_cursor` 分页 | 搜索结果页（`ISearchService.SearchAsync`，B1-4） |

> **服务端的搜索接口（后端第 12a 步，2026-10-27）**：路径和上面三行、`posts/{id}/comments/search?q=` 一致，形状有这些差别，切到真实后端时 `HttpSearchService` / `J` 需要适配（这一步客户端代码未改）：
> - 后端统一是 snake_case + `{"data": ..., "next_cursor": "..."}` 包装，错误是 `{"error": {"code", "message", "details"}}`。
> - `search/trending` → `data: [{query}]`（和 `TrendingItem` 一致；词是归一化后的小写形式，最多 10 个，可能为空）。
> - `search/popular-communities` → `data: [{community, blurb}]`，`community` 是后端 Community（`name, title, description, icon_url, member_count, nsfw, visibility, …`），没有 `statsLine` / `iconColor` 等展示字段，需要在客户端格式化。
> - `search/suggest?q=` → `data: {queries: [{query}], communities: [{community, blurb}]}`，各最多 5 个（结构同 `SearchSuggestions`）。
> - `posts/{id}/comments/search?q=&sort=relevance|new|top&cursor=` → 扁平 Comment 列表（带 `depth`、`parent_id`、`post_title`），分页用 `next_cursor`，不是 `replies` 嵌套。
> - `GET search?q=&type=posts|comments|communities|users&sort=relevance|new|top&time=hour|day|week|month|year|all&community=&nsfw=&cursor=`：**已接入（B1-4）**。
>   q 为 1..100 字；type 默认 posts、sort 默认 relevance、time 默认 all（客户端不发默认值）。sort / time / community 只对 posts / comments 有效，
>   communities / users 带上会 400，所以客户端在这两类里不发；community 不存在或私有非成员 → 404。服务端没有「评论最多」排序，也没有作者过滤
>   （个人主页放大镜只预填「m/用户名」做普通搜索）。客户端排序胶囊：相关 = relevance、热门 = top、最新 = new；时间：全部 / 今天 day / 本周 week / 本月 month / 今年 year。
>   评论结果点开 → `GET posts/{post_id}` + 详情页定位到该评论（缺失时走 `comments/{id}/context`）。fakesrv 每页 3 条（cursor = `s<偏移>`），Mock 每页 4 条。
> - q 必填，1–100 个字符；限流 60 次/分钟（429 + Retry-After），联想单独计数，客户端输入联想建议做 200–300ms 防抖。

## 我的 Bots（主人代管，IBotService）

主人用自己的登录调用；bot 自己的程序走后端单独的 `/bots/v1` 线路（`Authorization: Bot <token>` + `X-Dxbots-IC`），客户端不直接用。

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `me/bots` | 我名下的 bot → `Bot[]` |
| POST | `me/bots` | `{username, displayName?}` → `Bot`；409 用户名被占用，403 超过上限（默认 5 个） |
| GET | `me/bots/{dxbotsIc}` | → `Bot` |
| PATCH | `me/bots/{dxbotsIc}` | `{displayName?, bio?, avatarUrl?}` → `Bot`（设置 bot 主页） |
| PUT | `me/bots/{dxbotsIc}/status` | `{status: active|suspended}` → `Bot` |
| DELETE | `me/bots/{dxbotsIc}` | 注销（吊销全部 token，内容保留） |
| GET | `me/bots/{dxbotsIc}/tokens` | → `BotToken[]`（不含明文） |
| POST | `me/bots/{dxbotsIc}/tokens` | `{name?}` → `{id, name, token, dxbotsIc, createdAt}`，**token 明文只返回这一次** |
| DELETE | `me/bots/{dxbotsIc}/tokens/{id}` | 吊销，立即生效 |

**Bot**：`dxbotsIc, username, displayName, bio, avatarUrl, hrosto, status, limits{requestsPerMinute, maxInflight}, createdAt`

**BotToken**：`id, name, lastUsedAt, revoked, createdAt`

### Bot 主页外观与设置（**已实现**，后端第 13a 步，2026-11-02；IBotService.UpdateBotProfileAsync）

> 后端 JSON 是 **snake_case**，统一包在 `{"data": ...}` 里；错误是 `{"error": {"code", "message", "details"}}`。客户端切到 `JsonKnownNamingPolicy.SnakeCaseLower` 后字段名按下面的写法。校验失败一律 400 `code=invalid_argument`，`details.reason = "validation_failed"`，`details.field` 是出错字段（如 `banner_url`、`mood.emoji`、`quiet_hours.tz`、`home_community`）。别人的 bot 一律 404。

| 方法 | 路径 | 说明 |
|---|---|---|
| PATCH | `me/bots/{dxbots_ic}/profile` | 外观 → `Bot`（200）。字段不出现 = 不改；字符串传 `""` = 清空；`{}` → 400 nothing to update |
| GET | `me/bots/{dxbots_ic}/settings` | → `BotSettings` |
| PATCH | `me/bots/{dxbots_ic}/settings` | → `BotSettings`（200）。字段不出现 = 不改 |
| GET | `bots/{dxbots_ic}` | 公开主页（任何人），新增 `banner_url, signature, custom_title, mood, chat_policy` |

**PATCH profile 请求**（全部可选）：
```json
{
  "avatar_url": "https://cdn.example.com/media/m/0193….webp",
  "banner_url": "https://cdn.example.com/media/m/0193….webp",
  "signature": "第一行\n第二行",
  "custom_title": "代码助手",
  "mood": { "emoji": "🤖", "text": "在线答疑", "expires_at": "2026-11-02T16:00:00Z" },
  "clear_mood": false
}
```
- `avatar_url` / `banner_url`：必须是本站媒体地址（先 `POST media`，用返回的 url；前缀 = 服务器的 `MEDIA_PUBLIC_BASE_URL`），≤ 2048。头像写回账号（`profile.avatar_url` 同步变化）。
- `signature` ≤ 500 字，可多行（`\r\n` 统一成 `\n`，其他控制字符和首尾空白会被去掉）；`custom_title` ≤ 16 字单行；`mood.text` ≤ 80 字单行。
- `mood.emoji`：单个 Unicode emoji，1–16 字节，不能含 ASCII 字母 / 数字 / 空白（所以键帽 1️⃣、三人以上的 ZWJ 家庭表情会被拒）；可为 `""`（只有文字）。
- `mood.expires_at`：RFC 3339，必须在未来 30 天内；`null` / 不传 = 不自动清除。客户端的「1 小时 / 4 小时 / 今天」在本地换算成绝对时间。
- 清除心情：`"clear_mood": true` 或 `"mood": {"emoji": "", "text": ""}`；`mood` 和 `clear_mood: true` 不能同时出现。

**Bot**（`GET/POST me/bots`、`GET/PATCH me/bots/{ic}`、`PUT …/status`、`PATCH …/profile` 的响应）：
```json
{
  "dxbots_ic": "db_abcdefghijklmnop",
  "username": "helper_bot",
  "display_name": "小助手",
  "bio": "",
  "avatar_url": "https://cdn.example.com/media/m/a.webp",
  "banner_url": "https://cdn.example.com/media/m/b.webp",
  "signature": "第一行\n第二行",
  "custom_title": "代码助手",
  "mood": { "emoji": "🤖", "text": "在线答疑", "expires_at": "2026-11-02T16:00:00Z" },
  "hrosto": 0,
  "status": "active",
  "limits": { "requests_per_minute": 60, "max_inflight": 2 },
  "settings": { "…": "同 BotSettings" },
  "profile": { "id": "…", "username": "helper_bot", "is_bot": true, "dxbots_ic": "db_abcdefghijklmnop", "…": "PublicUser" },
  "created_at": "2026-11-02T08:00:00Z"
}
```
`mood` 没有设置或已过期（`expires_at` ≤ 现在）时是 `null`。

**BotSettings**（GET / PATCH settings 的响应，也在 `Bot.settings` 里）：
```json
{
  "scope": "home_only",
  "home_community": { "id": "0193…", "name": "golang" },
  "chat_policy": "members",
  "invite_policy": "owner_only",
  "listed": true,
  "allow_mentions": true,
  "dm_rate_per_hour": 60,
  "quiet_hours": { "start": "23:00", "end": "07:00", "tz": "Asia/Shanghai" }
}
```
新 bot 的默认值：`scope "anywhere"`、`home_community null`、`chat_policy "owner_only"`、`invite_policy "owner_only"`、`listed true`、`allow_mentions true`、`dm_rate_per_hour 60`、`quiet_hours null`。

**PATCH settings 请求**（全部可选）：
```json
{
  "scope": "home_only",
  "home_community": "golang",
  "chat_policy": "members",
  "invite_policy": "mods_with_approval",
  "listed": false,
  "allow_mentions": false,
  "dm_rate_per_hour": 30,
  "quiet_hours": { "start": "23:00", "end": "07:00", "tz": "Asia/Shanghai" }
}
```
| 字段 | 取值 | 含义 |
|---|---|---|
| `scope` | `anywhere` / `home_only` | home_only：bot 只能在主社区发帖、评论，其他社区 403 `details.reason = "bot_scope_restricted"` |
| `home_community` | 社区名；`""` = 取消 | 社区必须存在且**主人是成员**；`scope = home_only` 或 `chat_policy = members` 时必须有（否则 400 field=home_community） |
| `chat_policy` | `owner_only` / `members` / `everyone` | 谁能和 bot 私聊；members = 主社区成员（私聊模块 13b 使用） |
| `invite_policy` | `owner_only` / `mods_with_approval` / `anyone_mod` | 谁能把 bot 拉进其他社区（目前服务器只存储，没有拉入流程） |
| `listed` | bool | 是否出现在公开 bot 目录 |
| `allow_mentions` | bool | false：@ 这个 bot 不产生通知 |
| `dm_rate_per_hour` | 1–600 | 每人每小时最多给 bot 发几条私聊（13b 使用） |
| `quiet_hours` | `{start, end, tz}` / `null` = 取消 | `HH:MM`（00:00–23:59），end < start 表示跨午夜，不能相等；tz 是 IANA 时区（如 `Asia/Shanghai`） |

**公开主页** `GET bots/{dxbots_ic}`（PublicUser + 外观 + 私聊策略；其他设置不公开）：
```json
{
  "id": "0193…", "username": "helper_bot", "display_name": "小助手", "bio": "", "avatar_url": "…",
  "post_hrosto": 0, "comment_hrosto": 0, "hrosto": 0, "is_bot": true, "dxbots_ic": "db_abcdefghijklmnop",
  "created_at": "2026-11-02T08:00:00Z",
  "banner_url": "…", "signature": "第一行\n第二行", "custom_title": "代码助手",
  "mood": null,
  "chat_policy": "owner_only"
}
```
客户端用 `chat_policy` 决定是否显示「私聊」按钮（`owner_only` 只对主人显示，`members` 对主社区成员显示，`everyone` 对登录用户显示）。

### 与机器人私聊（**已实现，后端第 13b 步**，IBotChatService）

用户 ↔ bot 的一对一私聊。路径里的 `{ic}` = `dxbots_ic`。后端字段是 snake_case，响应包在 `{"data": …}` 里，列表另有 `next_cursor`（最后一页省略）。

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `me/bot-chats?cursor=&limit=` | 会话列表 → `BotConversation[]`，按最后一条消息时间倒序；limit 1–100，默认 20 |
| GET | `me/bot-chats/{ic}/messages?cursor=` | 消息 → `BotChatMessage[]`，每页 30 条；首页是最新一页，`next_cursor` 指向**更早**的消息；页内按时间正序。调用即把 `user_unread` 清零；没聊过返回 `[]` |
| POST | `me/bot-chats/{ic}/messages` | `{"text": "…"}`（去首尾空白后 1–2000 字）→ `BotChatMessage`（201） |

谁能发：主人总可以；其他人看 bot 的 `chat_policy`（`owner_only` / `members` = 主社区成员 / `everyone`）。错误：
不允许 403 `details.reason = "chat_not_allowed"`；bot 暂停 409 `bot_suspended`、注销 409 `bot_deleted`；bot 不存在 404；
文本不合法 400 `details.field = "text"`；超过 bot 的 `dm_rate_per_hour`（主人 600/小时）429 `rate_limited` + `Retry-After`。

**BotChatMessage**
```json
{"id":"019a4f…","conversation_id":"019a4f…","dxbots_ic":"db_abcdefghijklmnop","sender":"bot","from_me":false,
 "text":"收到！","created_at":"2026-11-03T10:00:05Z"}
```
`sender` 是 `user` / `bot`；`from_me` = `sender == "user"`。

**BotConversation**
```json
{"id":"019a4f…","dxbots_ic":"db_abcdefghijklmnop","username":"helper_bot","display_name":"小助手","avatar_url":"",
 "custom_title":"代码助手","mood":{"emoji":"🤖","text":"在线答疑","expires_at":null},
 "bot_status":"active","read_only":false,"is_owner":true,"quiet":false,
 "last_message":{…BotChatMessage…},"user_unread":1,"last_message_at":"2026-11-03T10:00:05Z","created_at":"2026-11-03T09:59:00Z"}
```
- `bot_status`：`active` / `suspended` / `deleted`；`read_only` 为 true（bot 暂停 / 注销，或你不是主人且策略是 `owner_only`）时隐藏输入框。`members` 策略下是否能发以发送结果为准。
- `quiet`：bot 当前在免打扰时段，可显示「对方可能稍后回复」，消息照常发送。
- `mood` 为 null 表示没有或已过期；`last_message` 可能为 null。

bot 回复怎么到客户端：WebSocket（`GET /v1/push/ws`）事件
```json
{"type":"bot_chat.message","data":{…BotChatMessage…}}
```
收到后追加到对应会话（按 `conversation_id` / `dxbots_ic`）并刷新会话列表的未读数。没有离线系统推送（APNs/FCM），不在线时下次打开列表看 `user_unread`。没有 ws 时可以保留发送后的定时拉取作为兜底。

bot 程序一侧（`/bots/v1/chats/updates` 长轮询、`/bots/v1/chats/messages` 回复）见后端 docs/README.md「机器人私聊（13b）」。

AI 标志：Post 的 `authorIsBot` / `authorDxbotsIc`、Comment 的 `authorIsBot`、Account 的 `isBot` / `dxbotsIc` 为 true 时，
作者名旁显示蓝色小「AI」（`Controls/AiBadge.cs`）。后端对应 `author_is_bot` / `author_dxbots_ic` / `is_bot`。

## 登录（开始界面）

登录接口不需要 Token；成功后客户端保存会话（`AuthSession`，旧版 camelCase 存档仍兼容），之后所有请求带 `Authorization: Bearer <access_token>`。
AccessToken 过期前 30 秒或任何接口返回 401 时，客户端自动调 `auth/refresh` 并重试一次；刷新返回 400/401/403 则清空会话回到开始界面。

| 方法 | 路径 | 请求体 | 返回 |
|---|---|---|---|
| POST | `auth/register` | `{username, email, password}` | 201 `SessionDTO`（`IAuthService.RegisterAsync`，界面暂未接入） |
| POST | `auth/login` | `{login, password}`（login = 用户名或邮箱） | `SessionDTO`（界面「密码登录」） |
| POST | `auth/refresh` | `{refresh_token}` | `SessionDTO`（refresh token 轮换） |
| POST | `auth/logout` | 无请求体，`Authorization: Bearer <旧 access_token>` | 204（本地先退出，服务端失败忽略） |

**SessionDTO**（外层 `{"data": …}`）：`{user: MeDTO, token_type: "Bearer", access_token, expires_in(秒), access_expires_at, refresh_token, refresh_expires_at}`
→ 映射为 `AuthResponse {AccessToken, RefreshToken, ExpiresIn, Account, IsNewUser(仅 register)}`。

Google（`IGoogleSignInProvider`）、短信验证码、邮件验证码登录服务端**没有**：界面入口保留，客户端不发请求，直接提示「该功能暂未开放」。
`VerificationChallenge`：`{challenge_id, masked_target, code_length, resend_after_seconds}`（留给后端实现时用）。

## 主要字段

**Post**：`id, community, communityIcon, communityColor, author, authorAvatar, age, title, flair, body,
image, imageAspect, score, myVote, commentCount, crosspostCount, crosspostParent?（⏳ 转帖嵌入的原帖摘要，仅 Mock）, isSubscribed, comments[],
videoUrl, videoFrames[], videoSeconds, videoAspect, isSaved, isFollowing, permalink`（`videoUrl` 或 `videoFrames` 非空即视频帖）

**CreatePostRequest**：`community, title, body?, kind (text|link|image|video|poll), url?, mediaIds[]?,
quotedCommentId?（分享为帖子）, crosspostOf?（转载，⏳）, toProfile?（发到个人主页，⏳）, isAma`

**Comment**：`id, author, authorIsBot, avatarUrl, avatarColor, age, body, score, myVote, awards, edited, isApp, collapsed, isSaved, isFollowing, replies[]`

评论排序 `sort` 取值：`best`（最佳）`new`（新）`top`（最受欢迎）`qa`（问答）`controversial`（有争议）`old`（旧）。

**Community**：`id, name, icon, iconColor, banner, description, statsLine, activityLine, topic,
isModerator, isSubscribed, isNew, flairs[], pinned[{title, image, postId}], posts[]`

**Account**：`id, name, displayName, avatar, banner, about, hrosto, accountAge, followers, achievements, isBot, dxbotsIc`

**Ad**：`advertiser, icon, text, image, clickUrl`

以上是**界面模型**字段（Mock 与 ViewModel 用）。服务端返回 `created_at` / `member_count` 等原始值，`age`、`statsLine`、`accountAge`
由 `ServerMappers` 在客户端格式化（「3 小时」「1.2m 位成员」「2 年」）；服务端对应关系见上方「B1-2 读模型」。

## 本地联调

```bash
python3 tools/fakesrv.py docs/api-samples 8765     # 把样例 JSON 当后端，监听 http://127.0.0.1:8765/v1/
```
样例是服务端形状（列表样例 `{"items","next_cursor"}`，fakesrv 输出时包成 `{"data":[…],"next_cursor"}`）；续页文件命名 `<路径>@<cursor>.json`
（如 `posts/t3_vibecoding_blackhole/comments@p2.json`、`comments/t1_mock11/replies@m1.json`）。fakesrv 的 auth：`auth/login` 密码固定 `correct-horse`，
refresh 只认最近一次签发的 refresh token，logout 必须带当前 access token；register 会改内存里的 me，回归测试请每次重启 fakesrv。
重新生成样例：`cd work/snap && dotnet run -- dump-api /tmp/clientdump && python3 gen_server_fixtures.py /tmp/clientdump`（同时写 `work/snap/apisrv` 与 `docs/api-samples`，并按 Go DTO 校验字段）。
然后把 `AppConfig.Current.ApiBaseUrl` 设成 `http://<电脑IP>:8765/v1/`、`UseMock=false` 运行 App。
（Android 访问电脑上的明文 http 需在清单里允许 cleartext，或改用 https。）

## AutoMod（后端第 12b 步，版主用）

- `GET /v1/communities/{name}/automod` → `{data: {version, rules[], new_account_limit, max_rules, updated_by, updated_at}}`，响应头 `ETag: "3"`。
- `PUT /v1/communities/{name}/automod`：请求体 `{version, rules[], new_account_limit}` 整体替换（≤50 条，体积 ≤1 MiB），带 `If-Match: "3"`；版本不一致 409 `conflict`，`details.reason=version_mismatch`、`details.current_version`。
- `POST /v1/communities/{name}/automod/test`：`{kind: post|comment, title?, body?, url?, edit?, author?, rules?}` dry run → `{data: {matched[], decision}}`。
- 规则：`{id, name, enabled, applies_to: post|comment|both, conditions: {title, body, url_domain, author_account_age_days, author_hrosto, author_is_bot, post_type}, actions: [{type, reason?, message?}]}`；动作 `remove / filter / report / lock / mark_nsfw / mark_spoiler / reply`。
- 只给 owner / 版主（否则 403 `not_moderator`）；bots 线路 403 `bot_not_allowed`。
- 发帖可能返回 429 `rate_limited` + `details.reason=community_new_account_limit`（社区新账号限制，带 `Retry-After`），客户端应提示而不是重试。
- 被 filter 的帖子 / 评论对作者显示为待审（`removal.filtered: true`），版主批准后恢复；AutoModerator 的回复带 `distinguished: "automod"`。
- 详细规则字段和限制见后端文档「AutoMod」一节。

## 收藏与隐藏（**已实现**，后端第 14a 步，2026-11-03）

- 写接口都需要 `Authorization: Bearer`，幂等，成功 **204 无响应体**；bots 线路 403 `bot_not_allowed`：
  - `PUT` / `DELETE /v1/posts/{id}/save`、`PUT` / `DELETE /v1/comments/{id}/save`
  - `PUT` / `DELETE /v1/posts/{id}/hide`
  - PUT 时目标不存在、已删除或不可见：404 `{"error":{"code":"not_found","message":"post not found"}}`（评论为 `comment not found`）；DELETE 不检查目标。
- 帖子 DTO 新增 `"saved": bool, "hidden": bool`，评论 DTO 新增 `"saved": bool`（游客恒为 false），收藏按钮直接读它们。
- 隐藏的帖子不再出现在该用户的 `GET /v1/feed/home`、`GET /v1/feed/popular`、`GET /v1/communities/{name}/posts`（某页可能少于 limit，照常用 `next_cursor` 翻页）；详情、用户主页、搜索、置顶仍显示（`hidden: true`）。
- `GET /v1/me/saved?type=all|posts|comments&cursor=&limit=`（默认 all，limit 默认 20 最大 100；type 其他值 400 `invalid_argument`），最近收藏的在前；之后被删除的内容自动跳过：

```json
{
  "data": [
    {
      "type": "post",
      "saved_at": "2026-11-03T08:00:02Z",
      "post": {
        "id": "0190f0f0-0000-7000-8000-000000000002", "community_id": "0190f0f0-0000-7000-8000-0000000000c1",
        "community": "golang", "author_id": "0190f0f0-0000-7000-8000-0000000000a1", "author": "owner",
        "author_is_bot": false, "kind": "text", "title": "p2", "body": "", "url": "", "domain": "",
        "nsfw": false, "spoiler": false, "score": 0, "upvote_ratio": null, "vote": 0,
        "saved": true, "hidden": false, "comment_count": 0, "media": [],
        "permalink": "/v/golang/comments/0190f0f0-0000-7000-8000-000000000002",
        "created_at": "2026-11-03T07:59:00Z", "edited_at": null, "deleted": false, "removed": false,
        "locked": false, "stickied": false
      }
    },
    {
      "type": "comment",
      "saved_at": "2026-11-03T08:00:01Z",
      "comment": {
        "id": "0190f0f0-0000-7000-8000-0000000000e1", "post_id": "0190f0f0-0000-7000-8000-000000000001",
        "parent_id": null, "community": "golang", "author_id": "0190f0f0-0000-7000-8000-0000000000a1",
        "author": "owner", "author_is_bot": false, "body": "nice", "score": 0, "vote": 0, "saved": true,
        "reply_count": 0, "depth": 0,
        "permalink": "/v/golang/comments/0190f0f0-0000-7000-8000-000000000001/_/0190f0f0-0000-7000-8000-0000000000e1",
        "created_at": "2026-11-03T07:59:30Z", "edited_at": null, "deleted": false, "removed": false,
        "post_title": "p1"
      }
    }
  ],
  "next_cursor": "eyJ0Ijoi..."
}
```

- `GET /v1/me/hidden?cursor=&limit=`：`{"data": [<帖子 DTO，hidden: true>, ...], "next_cursor": "..."}`，最近隐藏的在前。

## 收件箱（**已实现**，后端 notify 模块第 10b 步；客户端 B1-3，2026-11-03，INotificationService）

都需要 `Authorization: Bearer`。通知由服务端在评论 / 发帖 / 版主移除时异步生成（同一事件对同一人只有一条）。

| 方法 | 路径 | 返回 | 用在 |
|---|---|---|---|
| GET | `notifications?cursor=&limit=&unread_only=` | `{"data":[Notification…],"next_cursor"}`，新 → 旧 | 收件箱「通知」列表，滚到底加载下一页 |
| GET | `notifications/unread-count` | `{"count": n, "capped": bool}`（`Cache-Control: no-store`，≥1000 时 capped） | 底部「收件箱」角标：启动、切到收件箱 Tab、标为已读后刷新；0 隐藏，>99 或 capped 显示 `99+` |
| POST | `notifications/{id}/read`（无请求体） | 204；不存在 404 | 点一条通知（乐观更新：先变已读、角标减一） |
| POST | `notifications/read-all` `{"up_to"?: 最新一条 id}` | `{"marked": n}`；up_to 不是通知 id 时 400 | 顶栏「全部已读」：客户端传列表第一条（最新）的 id，之后新到的保持未读 |
| GET | `me/notification-settings` | `{"post_reply":true,"comment_reply":true,"mention":true,"community":true,"push":true}`（未设置过的默认 true） | 设置 › 通知：登录且非隐身时打开页面拉取，写入本地开关（`INotificationService.GetSettingsAsync`） |
| PUT | `me/notification-settings` `{"mention": false}`（部分更新，只发要改的键） | 改后的全部五个键；空对象或未知键 400 | 切换开关时乐观更新，失败回滚 + toast。映射：`push` → 推送通知，`post_reply` / `comment_reply` / `mention` → 同名子项，`community` → 「关注社区的新帖」+「社区热门帖子」（一个键管两种）；Bot、版务、声音、振动、免打扰、邮件摘要服务端无对应键，只存本地（行上标「仅保存在本设备」） |
| GET | `comments/{id}/context` + `comments/{id}` | 祖先链（根 → 父，不含目标）+ 目标评论 | 评论类通知跳帖子详情：目标不在已加载的评论树里时，按这条链补进树，再展开、滚动并高亮（`IFeedService.GetCommentThreadAsync`） |

**Notification**（notify.DTO，`actor` / `community` / `post` / `comment` 都可能为 null）
```json
{"id":"0190…","kind":"comment_reply","read":false,"created_at":"2026-11-03T10:00:05Z",
 "actor":{"username":"TheMiskeenBoy"},"community":{"name":"PcBuild"},
 "post":{"id":"0190…","title":"Alienware PC: Be Honest, was this a Good Deal?"},
 "comment":{"id":"0190…","snippet":"Big reason why I didn't purchase before…"},
 "message":"（仅 mod_removal：移除原因，可能省略）"}
```
- `kind`：`post_reply`（评论了你的帖子）/ `comment_reply`（回复了你的评论）/ `mention`（@你 或 m/你）/ `community_post`（铃铛 all：新帖）/
  `community_popular`（铃铛 popular：帖子变热门）/ `mod_removal`（你的帖子 / 评论被移除）。未知类型客户端显示「新通知」。
- `actor` 为 null = 账号已注销（显示「有人…」）；`comment.snippet` 最多 200 字，评论已删除时为空。
- 点按跳转：有 `post` → 帖子详情；评论类（post_reply / comment_reply / mention / mod_removal 评论）带 `comment.id` 高亮该评论；社区类只打开帖子。
- 服务端没有「点赞里程碑」「新关注者」「bot 回复」类通知；bot 私聊在收件箱「消息」分页里（`me/bot-chats`，见上文），未读看会话的 `user_unread`。
- 轮询：服务端建议回到前台 + 每 60 秒拉一次 unread-count；客户端目前在启动 / 切 Tab / 已读后拉取，定时轮询和 WebSocket 推送待接。

## 用户主页与收藏（客户端 B1-5b，2026-11-05）

用户名不存在 → 404 `not_found`。列表新 → 旧，最后一页省略 `next_cursor`。客户端：`HttpAccountService.GetUserAsync / GetUserPostsAsync / GetUserCommentsAsync / GetSavedAsync`，`IInteractionService.SetSavedAsync`。

- `GET /v1/users/{username}`：
```json
{"data":{"id":"58ce77b2-…","username":"TheMiskeenBoy","display_name":"Miskeen","bio":"PC parts hunter","avatar_url":"",
 "post_hrosto":2310,"comment_hrosto":0,"hrosto":2310,"is_bot":false,"created_at":"2023-11-06T00:00:00Z"}}
```
- `GET /v1/users/{username}/posts?sort=&filter=&t=&cursor=`：`{"data":[<帖子 DTO>…],"next_cursor":"…"}`（只含该用户的帖子）。
- `GET /v1/users/{username}/comments?cursor=`：评论 DTO 加 `post_title`（帖子已删除时客户端显示「已删除」）：
```json
{"data":[{"id":"t1_mock4","post_id":"t3_pcbuild_alienware","parent_id":"t1_mock3","community":"PcBuild","author_id":"58ce77b2-…",
  "author":"TheMiskeenBoy","author_is_bot":false,"body":"Big reason why I didn’t purchase before…","score":18,"vote":0,"saved":false,
  "reply_count":0,"depth":2,"permalink":"/v/PcBuild/comments/t3_pcbuild_alienware/_/t1_mock4","created_at":"2026-11-02T00:00:00Z",
  "edited_at":null,"deleted":false,"removed":false,"post_title":"Alienware PC: Be Honest, was this a Good Deal?"}]}
```
- `PUT|DELETE /v1/posts/{id}/save`、`PUT|DELETE /v1/comments/{id}/save`：无请求体，幂等，`204`；目标不存在 404。之后 `GET /v1/me/saved` 立即包含 / 不再包含它：
```json
{"data":[{"type":"post","saved_at":"2026-11-05T00:01:00Z","post":{<帖子 DTO，"saved":true>}},
         {"type":"comment","saved_at":"2026-11-05T00:00:00Z","comment":{<评论 DTO，"saved":true>,"post_title":"…"}}],
 "next_cursor":"…"}
```
- 广告卡片菜单「保存」只在本地提示「已保存」，**不**调用 `posts/{adId}/save`（广告不是帖子，服务端会 404）。

## 编辑与删除（客户端 B1-6b，2026-11-05）

只有作者能改 / 删（否则 403 `forbidden`），不存在或已删除时改 → 404。客户端：`IInteractionService.UpdatePostAsync / DeletePostAsync / UpdateCommentAsync / DeleteCommentAsync`；菜单项只对作者显示（`viewer_is_author`，Mock 按用户名比对），作者菜单里不再有「屏蔽账户」「举报」「隐藏」。

- `PATCH /v1/posts/{id}` `{"body"?, "nsfw"?, "spoiler"?}`（`post.updateRequest`，未知字段 400）：**标题不能改**；链接帖带 `body` → 400 `link posts have no body`（客户端不给链接帖显示「编辑」）；字段都没给时原样返回。返回帖子 DTO，`edited_at` 非空 → 客户端 `IsEdited`，详情正文下方「✎ 已编辑」、卡片时间后「• 已编辑」。
  - 发帖页编辑模式：预填标题（只读，提示「发布后标题无法修改，只能编辑正文」）和正文，社区不能换，工具栏只剩文字格式，按钮「保存」；改过正文才可保存，关闭时确认「放弃修改？」。保存后广播 `PostEditedMessage`，信息流卡片和详情原位更新。
- `DELETE /v1/posts/{id}`：无请求体，幂等 `204`。之后信息流 / 社区 / 用户帖子列表不再出现；`GET /v1/posts/{id}` 仍返回，但：
```json
{"data":{"id":"…","kind":"text","title":"[已删除]","body":"","url":"","domain":"","author_id":null,"author":null,"media":[],
 "deleted":true,"edited_at":"…","comment_count":3,…}}
```
  客户端：确认弹窗「删除帖子？」→ DELETE → 广播 `PostDeletedMessage`：列表移除卡片（搜索结果等没有移除回调的列表显示「[已删除]」），详情页标题「[已删除]」、作者「[已删除]」、隐藏正文和图片，评论保留；提示「帖子已删除」。
- `PATCH /v1/comments/{id}` `{"body"}`：必填，去空白后 1–10000 字，否则 400。返回评论 DTO（`edited_at` 非空 → 「• 已编辑」）。客户端在底部评论编辑器（「正在编辑」）里预填原文，保存后原位更新，提示「评论已更新」。
- `DELETE /v1/comments/{id}`：幂等 `204`。评论**留在树里**，回复保留：
```json
{"id":"…","body":"[已删除]","author_id":null,"author":null,"deleted":true,"reply_count":1,…}
```
  客户端：确认「删除评论？」→ DELETE → 该行正文「[已删除]」（次要文字色）、作者「[已删除]」、头像「?」，隐藏操作栏（仍可折叠）；菜单只剩保存 / 关注 / 折叠等。
- 本地联调：`tools/fakesrv.py` 同样实现（作者 = `me.json` 的 username，其余 403；改动记在内存，所有响应里同 id 的 DTO 按它改写）；`snap api-actions` 的 edit 组：发帖 → 编辑 → 读回 → 删除（幂等、删后 404 / 不在用户帖子里）→ 发评论 → 编辑（空正文 400）→ 删除，外加 4 个非作者 403。

## 版主后台（后端 moderation 模块第 11 步；客户端数据层 2026-11-06，IModerationService）

只给社区 owner / 版主（规则 GET 除外，任何人可看），否则 403 `forbidden`（`details.reason = not_moderator`）。列表都是 `{"data":[…],"next_cursor"}`，新 → 旧，最后一页省略 `next_cursor`。时间 RFC3339 UTC。客户端：`AppServices.Data.Moderation`（`HttpModerationService` / `MockModerationService`），界面模型在 `Models/ModerationModels.cs`。**暂无界面**。

| 方法 | 路径 | 请求体 | 返回 | 客户端方法 |
|---|---|---|---|---|
| GET | `communities/{name}/rules` | — | `[RuleDTO]`（按 position） | `GetRulesAsync` |
| PUT | `communities/{name}/rules` | `{"rules":[{"id"?,"title","description","applies_to"}]}` 整组替换，≤15 条 | 保存后的 `[RuleDTO]` | `SetRulesAsync` |
| GET | `communities/{name}/modqueue?status=open\|resolved&kind=post\|comment&cursor=` | — | `[QueueItemDTO]` | `GetModQueueAsync` |
| POST | `posts/{id}/mod`、`comments/{id}/mod` | `{"action","reason","notify_author"}` | 操作后的帖子 / 评论 DTO | `ModeratePostAsync` / `ModerateCommentAsync` → `ModActionResult` |
| GET | `communities/{name}/bans?cursor=` | — | `[BanDTO]` | `GetBansAsync` |
| PUT | `communities/{name}/bans/{username}` | `{"duration_days": 1..365 \| null(永久), "reason" ≤300, "mod_note" ≤500}` | `BanDTO` | `BanUserAsync` |
| DELETE | `communities/{name}/bans/{username}` | — | 204（没被封也 204） | `UnbanUserAsync` |
| GET | `communities/{name}/modlog?action=&cursor=` | — | `[LogDTO]` | `GetModLogAsync` |

- **RuleDTO** `{"id","position","title","description","applies_to":"post|comment|both"}`。PUT：`id` 省略 = 新规则；列表里没有的旧规则被删除；按列表顺序重排；标题 1–100 字单行且不能重复；`id` 不是本社区规则 → 400。
- **QueueItemDTO**
```json
{"target_type":"post","target_id":"0190…","report_count":3,"site_report_count":1,
 "reasons":[{"reason":"community_rule","rule":"标题需说明具体问题","count":2},{"reason":"spam","count":1}],
 "notes":["标题看不出要问什么"],"status":"open","resolution":null,"resolved_by":null,"resolved_at":null,
 "first_reported_at":"2026-11-05T14:00:00Z","last_reported_at":"2026-11-05T15:20:00Z",
 "target":{"post_id":"0190…","comment_id":"（评论时）","community":"AgeOfCivilization","title":"帖子标题","body":"前 500 字…","url":"",
           "author":"TheMiskeenBoy","author_is_bot":false,"deleted":false,"removed":false,
           "removal":{"reason":"…","removed_at":"…","by_admin":false,"filtered":true},"locked":false,"stickied":false,"nsfw":false,"spoiler":false,
           "score":12,"permalink":"/v/AgeOfCivilization/comments/0190…","created_at":"…"}}
```
  `reasons` 次数多的在前；`reason = automod` 时 `rule` 是 AutoMod 规则名；`target` 内容已不存在时为 null；`resolved_by` 管理员处理时为 null。`status` / `kind` 不合法 400。
- **action**：帖子 `remove / approve / dismiss_reports / lock / unlock / sticky / unsticky / mark_nsfw / unmark_nsfw / mark_spoiler / unmark_spoiler`；评论只有 `remove / approve / dismiss_reports`，其他 400。`reason` ≤300，remove 时显示给作者，`notify_author` 给作者发 `mod_removal` 通知。remove / approve / dismiss_reports 会把该目标的队列项标为 resolved。管理员移除的不能 approve（403 `admin_removed`），已删除的帖子 409。客户端 `ModActionResult` 拍平 `removed / removal.reason / filtered / locked / stickied / nsfw / spoiler`，并带映射后的 `PostDto` / `CommentDto`。
- **BanDTO** `{"username","reason","mod_note","expires_at": null=永久,"banned_by","created_at"}`。对同一人再 PUT = 修改期限 / 原因。用户不存在 404；封 owner / 版主 403（`target_is_moderator`）；`duration_days` 超范围 400。
- **LogDTO** `{"id","action","actor","by_admin","by_automod","target_type":"post|comment|user|rules|automod","target_id","target_user","details":{…},"created_at"}`。管理员操作 `actor = null`；AutoMod 操作 `actor = "AutoModerator"`、`details` 带 `rule_id / rule_name`。客户端把 `details` 顶层字段转成字符串字典。`action` 过滤值不在日志动作里（含 `ban / unban / edit_rules / filter / report / reply / edit_automod`）→ 400。
- 本地联调：`tools/fakesrv.py`（= `snap/fakesrv.py`）实现以上全部路由，内存状态按社区懒加载（队列取该社区真实帖子 / 评论；队列 / 封禁 / 日志每页 2 条，cursor `m<偏移>`）；当前账户是所有社区的 owner，名字以 `nomod` 开头的社区回 403。未被管理过的社区 GET rules 仍返回原来的单条样例规则（「关于」页回归依赖它）。`snap api-actions` 的 moderation 组覆盖每个方法 + 400/403/404 + 游标，并对 Mock 实现跑同一套调用。
