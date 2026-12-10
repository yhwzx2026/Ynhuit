# 本地假服务器：把 docs/api-samples 当作后端，用于联调 Http 实现。
# 用法：python3 fakesrv.py <samples_dir> [port]   图片放在 <samples_dir>/img/
# JSON 字段一律 snake_case（与 Go 服务端一致）：响应按 snake_case 输出；请求体里出现 camelCase 字段直接 400，
# 这样 api-actions 回归能抓到客户端命名策略回退。
import http.server, json, os, re, sys, threading, traceback, urllib.parse
_LOCK = threading.RLock()   # 处理器串行执行：内存状态（SAVED / HIDDEN / MEDIA …）不会在迭代时被另一线程改动
_RFC = re.compile(r'\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ')
def _rfc3339(v):
    """任意 ISO 8601 时间串（带偏移 / 小数）→ 服务端形状 RFC3339 UTC 秒级 "2026-11-04T15:00:00Z"；认不出的原样返回。"""
    import datetime as _dt
    m = re.fullmatch(r'(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(\.\d+)?(Z|[+-]\d\d:\d\d)?', v)
    if not m: return v
    t = _dt.datetime.fromisoformat(m.group(1) + (m.group(3) or 'Z').replace('Z', '+00:00'))
    return t.astimezone(_dt.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
def _times(o):
    """响应里所有 *_at 字段统一成 RFC3339 UTC（样例和动态对象都过一遍）。"""
    if isinstance(o, list):
        for v in o: _times(v)
    elif isinstance(o, dict):
        for k, v in o.items():
            if k.endswith('_at') and isinstance(v, str) and not _RFC.fullmatch(v): o[k] = _rfc3339(v)
            else: _times(v)
    return o
_CAMEL = re.compile(r'[a-z0-9][A-Z]')
def _camel_keys(o, path=''):
    """请求体里所有 camelCase 键（递归）。"""
    out = []
    if isinstance(o, dict):
        for k, v in o.items():
            if _CAMEL.search(k): out.append(path + k)
            out += _camel_keys(v, path + k + '.')
    elif isinstance(o, list):
        for v in o: out += _camel_keys(v, path)
    return out
BOT = {"dxbots_ic": "db_k7d2qx4mvz6p3hna", "username": "aoc_helper", "display_name": "AoC helper", "bio": "", "hrosto": 0,
       "status": "active", "limits": {"requests_per_minute": 60, "max_inflight": 2}, "created_at": "2026-10-26T00:00:00Z"}
# 与 bot 私聊（me/bot-chats，后端待实现）：内存里的一段对话；POST 后 bot 立即回一句（客户端轮询能取到）
import itertools, datetime
_SEQ = itertools.count(1)
def _now(): return datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
MSGS = [{"id": "bm_srv0", "dxbots_ic": BOT["dxbots_ic"], "from_me": False, "text": "hi, I'm a bot", "created_at": "2026-10-26T00:00:00Z"}]
def _conv():
    return {"dxbots_ic": BOT["dxbots_ic"], "username": BOT["username"], "display_name": BOT["display_name"], "avatar_url": None,
            "custom_title": None, "mood": None, "last_message": MSGS[-1], "unread_count": 1}
# bot「行为与权限」（GET / PATCH me/bots/{ic}/settings，后端在做）
SETTINGS = {"scope": "anywhere", "home_community_id": None, "home_community_name": None, "chat_policy": "owner_only",
            "invite_policy": "owner_only", "listed": True, "allow_mentions": True, "dm_rate_per_hour": 60,
            "quiet_hours": {"enabled": False, "start": "23:00", "end": "07:00", "tz": "Asia/Shanghai"}}
_ENUMS = {"scope": ("anywhere", "home_only"), "chat_policy": ("owner_only", "members", "everyone"),
          "invite_policy": ("owner_only", "mods_with_approval", "anyone_mod")}
def _patch_settings(b):
    for k, allowed in _ENUMS.items():
        if k in b and b[k] not in allowed: return "invalid " + k
    if "dm_rate_per_hour" in b and not (isinstance(b["dm_rate_per_hour"], int) and 1 <= b["dm_rate_per_hour"] <= 600):
        return "dm_rate_per_hour must be 1..600"
    q = b.get("quiet_hours")
    if q is not None and not all(re.fullmatch(r'([01]\d|2[0-3]):[0-5]\d', q.get(x) or '') for x in ('start', 'end')):
        return "quiet_hours start/end must be HH:MM"
    merged = dict(SETTINGS, **{k: v for k, v in b.items() if v is not None})
    if merged["scope"] == "home_only" and not merged.get("home_community_id"): return "home_community_id required for home_only"
    if "home_community_id" in b: merged["home_community_name"] = b["home_community_id"]
    SETTINGS.update(merged)
    return None
# 公开 bot 主页（GET bots/{ic}）和 Bots 目录（GET bots，只含 listed 的 bot）
PUB = {"dxbots_ic": "db_c1v9gd3k2pz8rmwt", "username": "civ_guide", "display_name": "文明向导", "bio": "public bot", "avatar_url": None,
       "banner_url": None, "signature": None, "custom_title": "向导", "mood": None, "hrosto": 1024, "owner_name": "Coderroring",
       "is_mine": False, "chat_policy": "everyone", "can_chat": True, "created_at": "2026-10-26T00:00:00Z"}
def _public(ic):
    if ic == BOT["dxbots_ic"]:
        return dict(PUB, dxbots_ic=ic, username=BOT["username"], display_name=BOT["display_name"], owner_name="Relevant-Sweet999",
                    is_mine=True, chat_policy=SETTINGS["chat_policy"], can_chat=True)
    return PUB
# 响应信封（与 Go 服务端 httpx / apperr 一致）：成功 {"data": …}，列表 {"data": [...], "next_cursor": "…"|null}；
# 错误 {"error": {"code", "message", "details"}}。样例文件和各分支仍写裸数据 / {"message"}，统一在 send() 里包。
_ERR_CODES = {400: "invalid_argument", 401: "unauthenticated", 403: "forbidden", 404: "not_found", 409: "conflict"}
def _path(self):
    p = urllib.parse.unquote(urllib.parse.urlparse(self.path).path).strip('/')
    return p[3:] if p.startswith('v1/') else p
def _envelope(code, body):
    o = json.loads(body)
    if code >= 400:
        msg = o.get("message", "") if isinstance(o, dict) else str(o)
        return json.dumps({"error": {"code": _ERR_CODES.get(code, "internal"), "message": msg, "details": {}}}, ensure_ascii=False).encode()
    _times(_reflect(o))
    if isinstance(o, dict) and isinstance(o.get("items"), list):   # 分页
        env = {"data": o["items"]}
        if o.get("next_cursor"): env["next_cursor"] = o["next_cursor"]   # 服务端最后一页省略 next_cursor
        return json.dumps(env, ensure_ascii=False).encode()
    return json.dumps({"data": o}, ensure_ascii=False).encode()
# 与 duxiva-server 对齐的写接口：服务端 DecodeJSON 开了 DisallowUnknownFields，这里同样拒绝多余字段（400 unknown field）。
_FIELDS = [
    (r'(posts|comments)/[^/]+/vote', {'dir'}),
    # 与 post.createRequest 一致：没有 crosspost_parent_id（转帖）字段，带上会 400；也没有个人主页社区（u_/m/）
    (r'communities/[^/]+/posts', {'kind', 'title', 'body', 'url', 'nsfw', 'spoiler', 'client_id', 'media_ids'}),
    (r'posts/[^/]+/comments', {'parent_id', 'body', 'client_id'}),
    (r'(posts|comments)/[^/]+/report', {'reason', 'rule_id', 'note'}),
    (r'communities/[^/]+/bell', {'level'}),
    (r'communities', {'name', 'title', 'description', 'visibility', 'nsfw'}),
    (r'media', {'content_type', 'size'}),
    (r'me', {'display_name', 'bio', 'avatar_url'}),
    (r'notifications/read-all', {'up_to'}),
    (r'communities/[^/]+/rules', {'rules'}),
    (r'(posts|comments)/[^/]+/mod', {'action', 'reason', 'notify_author'}),
    (r'communities/[^/]+/bans/[^/]+', {'duration_days', 'reason', 'mod_note'}),
    (r'posts/[^/]+', {'body', 'nsfw', 'spoiler'}),
    (r'comments/[^/]+', {'body'}),
    (r'auth/register', {'username', 'email', 'password'}),
    (r'auth/login', {'login', 'password'}),
    (r'auth/refresh', {'refresh_token'}),
]
def _unknown(p, b):
    for rx, ok in _FIELDS:
        if re.fullmatch(rx, p): return sorted(set(b) - ok) if isinstance(b, dict) else []
    return []
# 客户端改路径前的旧接口：服务端没有，这里显式 404，防止回退
_OLD = [r'things/[^/]+/(vote|report|report-reasons)', r'communities/[^/]+/(subscription|notifications|about)',
        r'communities/name-available', r'posts', r'me/profile']
def _old(p): return any(re.fullmatch(rx, p) for rx in _OLD)
MEDIA = {}   # id -> {"size", "content_type", "uploaded"}
RULES = [{"id": "0190f2a4-0000-7000-8000-0000000000r1", "position": 1, "title": "Be nice", "description": "No insults", "applies_to": "both"}]
def _member(u, role): return {"user_id": "0190f2a4-0000-7000-8000-0000000000m1", "username": u, "avatar_url": "", "role": role, "joined_at": "2026-10-01T00:00:00Z"}
ROOT = sys.argv[1]; PORT = int(sys.argv[2]) if len(sys.argv) > 2 else 8765
LOG = os.path.join(ROOT, 'requests.log')
# 读模型样例由 gen_server_fixtures.py 按 Go DTO 生成；动态返回的对象（发帖 / 评论 / 建社区 / 会话 / 改资料）以样例为模板，字段集合一致。
def _fixture(rel, default=None):
    f = os.path.join(ROOT, rel)
    return json.load(open(f, encoding='utf-8')) if os.path.exists(f) else default
def _first(rel):
    o = _fixture(rel, {}); items = o.get("items") if isinstance(o, dict) else None
    return dict(items[0]) if items else {}
POST_T = _first('feed/home.json')
COMMENT_T = _first('posts/t3_pcbuild_alienware/comments.json')
COMMUNITY_T = _fixture('communities/vibecoding.json', {})
SESSION_T = _fixture('auth/session.json', {})
ME_SRV = dict(_fixture('me.json', {}))
TOKENS = {"access": "srv-token", "refresh": "srv-refresh", "n": 0}
def _session():
    TOKENS["n"] += 1
    TOKENS["access"], TOKENS["refresh"] = "srv-token-%d" % TOKENS["n"], "srv-refresh-%d" % TOKENS["n"]
    return dict(SESSION_T, user=ME_SRV, access_token=TOKENS["access"], refresh_token=TOKENS["refresh"])
_SORTS = ('best', 'top', 'new')
# 用户主页 / 收藏（internal/user、comment.listUser、post.listUser、internal/saved）：从样例建索引
def _load_all(pattern):
    import glob
    return [json.load(open(f, encoding='utf-8')) for f in sorted(glob.glob(os.path.join(ROOT, pattern)))]
POSTS, COMMENTS = {}, {}
for _o in _load_all('feed/home.json') + _load_all('communities/*/posts.json'):
    for _x in _o.get('items', []): POSTS.setdefault(_x['id'], _x)
for _x in _load_all('posts/*.json'): POSTS[_x['id']] = _x
for _o in _load_all('posts/*/comments*.json') + _load_all('comments/*/replies*.json'):
    for _x in _o.get('items', []): COMMENTS[_x['id']] = _x
SAVED = {}   # (type, id) -> saved_at；初始值取样例里 saved=true 的
for _k, _d in (('post', POSTS), ('comment', COMMENTS)):
    for _x in _d.values():
        if _x.get('saved'): SAVED[(_k, _x['id'])] = _x.get('created_at') or _now()
HIDDEN = {}   # post_id -> hidden_at（PUT / DELETE posts/{id}/hide，GET me/hidden；internal/saved）
for _x in POSTS.values():
    if _x.get('hidden'): HIDDEN[_x['id']] = _x.get('created_at') or _now()
# 作者编辑 / 删除（PATCH / DELETE posts|comments/{id}，post.Handler.update/delete、comment.Handler.update/delete）：
# 改动记在 OVERRIDES（id -> 字段），所有响应里的同 id DTO 都按它改写（_reflect）；删除的帖子不再出现在列表里（_visible）。
OVERRIDES, DELETED, DYN = {}, set(), set()   # DYN：本次运行里新建的帖子 / 评论（GET posts|comments/{id} 直接返回内存对象）
_IDS = itertools.count(1)
_LISTING = re.compile(r'feed/home|feed/popular|communities/[^/]+/posts')   # 这些列表去掉调用者隐藏的帖子（post.withoutHidden）
_WINDOWS = ('hour', 'day', 'week', 'month', 'year', 'all')
def _list_sort_err(qs):
    """列表排序校验（post.parseList）：sort = hot（默认）/ new / top；t 只随 top，取 hour/day/week/month/year/all。"""
    sort, t = qs.get('sort', ['hot'])[0] or 'hot', qs.get('t', [''])[0]
    if sort not in ('hot', 'new', 'top'): return "sort must be hot, new or top"
    if sort != 'top' and t: return "t is only valid with sort=top"
    if t and t not in _WINDOWS: return "t must be hour, day, week, month, year or all"
    return None
def _visible(raw, sort='hot'):
    o = json.loads(raw)
    if isinstance(o, dict) and isinstance(o.get('items'), list):
        o['items'] = [x for x in o['items'] if x.get('id') not in HIDDEN and x.get('id') not in DELETED]
        # new = 发帖时间倒序；top = 分数倒序（假数据不按时间窗口过滤）；hot 保持夹具顺序
        if sort == 'new': o['items'].sort(key=lambda x: x.get('created_at') or '', reverse=True)
        elif sort == 'top': o['items'].sort(key=lambda x: -x.get('score', 0))
    return json.dumps(o, ensure_ascii=False).encode()
SAVED_PAGE = 5   # GET /me/saved 每页条数，cursor = v<偏移>
def _with_title(c):
    p = POSTS.get(c.get('post_id')); return dict(c, post_title=p['title'] if p else '')
def _reflect(o):
    """响应里的 post / comment DTO 按内存收藏集合改写 saved。"""
    if isinstance(o, list):
        for v in o: _reflect(v)
    elif isinstance(o, dict):
        if 'permalink' in o and o.get('id') in OVERRIDES: o.update(OVERRIDES[o['id']])
        if 'saved' in o and 'id' in o and ('permalink' in o):
            o['saved'] = (('comment' if 'post_id' in o and 'depth' in o else 'post'), o['id']) in SAVED
            if 'hidden' in o and 'post_id' not in o: o['hidden'] = o['id'] in HIDDEN
        for v in o.values(): _reflect(v)
    return o
def _nf(what): return json.dumps({"message": what + " not found"}).encode()
# 收件箱（notify 模块，与 internal/notify/model.go DTO 一致）：10 条，前 4 条未读；每页 7 条，cursor "n7"
def _nid(i): return "0190f2a4-0000-7000-8000-0000000001%02d" % i
def _ago(minutes): return (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(minutes=minutes)).strftime('%Y-%m-%dT%H:%M:%SZ')
def _notif(i, kind, read, minutes, actor, community, post, comment=None, message=""):
    d = {"id": _nid(i), "kind": kind, "read": read, "created_at": _ago(minutes), "actor": {"username": actor} if actor else None,
         "community": {"name": community} if community else None, "post": {"id": post[0], "title": post[1]} if post else None,
         "comment": {"id": comment[0], "snippet": comment[1]} if comment else None}
    if message: d["message"] = message
    return d
_PC = ("t3_pcbuild_alienware", "Alienware PC: Be Honest, was this a Good Deal?")
_VB = ("t3_vibecoding_blackhole", "pizza black hole")
NOTIFS = [
    _notif(1, "comment_reply", False, 4, "TheMiskeenBoy", "PcBuild", _PC, ("0190f2a4-0000-7000-8000-0000000000c3", "Big reason why I didn't purchase before")),
    _notif(2, "mention", False, 26, "pixel_pizza", "vibecoding", _VB, ("0190f2a4-0000-7000-8000-0000000000c4", "@Relevant-Sweet999 look at this")),
    _notif(3, "post_reply", False, 95, "NordicRoads", "TravelPhotos", ("t3_travel_iceland", "Iceland"), ("0190f2a4-0000-7000-8000-0000000000c5", "Great shots")),
    _notif(4, "community_popular", False, 300, None, "AgeOfCivilization", ("t3_aoc_daily_tips", "Daily tips")),
    _notif(5, "comment_reply", True, 1200, "ThermalPasteChef", "PcBuild", _PC, ("0190f2a4-0000-7000-8000-0000000000c6", "With those parts")),
    _notif(6, "mod_removal", True, 1800, None, "AgeOfCivilization", ("t3_aoc_challenge", "Challenge?"), None, "Rule 2: title must describe the question"),
    _notif(7, "community_post", True, 3000, "aoc_helper", "AgeOfCivilization", ("t3_aoc_daily_tips", "Daily tips")),
    _notif(8, "mention", True, 5760, "PolishWinged", "AgeOfCivilization", ("t3_aoc_commonwealth", "Commonwealth"), ("0190f2a4-0000-7000-8000-0000000000c7", "thanks @Relevant-Sweet999")),
    _notif(9, "post_reply", True, 11520, None, "vibecoding", _VB, ("0190f2a4-0000-7000-8000-0000000000c8", "")),
    _notif(10, "community_popular", True, 18720, None, "vibecoding", _VB),
]
_NPAGE = 7
# 通知偏好（notify.Setting）：默认全开；PUT 部分更新，未知键 / 空对象 400（服务端 UpdateSettings 一致）。
NSET_KEYS = ['post_reply', 'comment_reply', 'mention', 'community', 'push']
NSET = {k: True for k in NSET_KEYS}
# 版主后台（moderation 模块第 11 步，internal/moderation/handler.go + model.go DTO）：按社区懒加载的内存状态。
# 当前账户是所有社区的版主；名字以 nomod 开头的社区回 403 not_moderator。队列 / 封禁 / 日志每页 2 条（cursor "m<偏移>"），方便测游标。
MOD_PAGE = 2
MOD = {}   # community(lower) -> {"rules", "queue", "bans", "log"}
_MOD_ACTIONS = {'remove', 'approve', 'lock', 'unlock', 'sticky', 'unsticky', 'mark_nsfw', 'unmark_nsfw', 'mark_spoiler', 'unmark_spoiler', 'dismiss_reports'}
_LOGGED = _MOD_ACTIONS | {'ban', 'unban', 'edit_rules', 'filter', 'report', 'reply', 'edit_automod'}
def _mid(prefix, n): return "0190f2a4-0000-7000-8000-%s%011d" % (prefix, n)
def _preview(kind, i):
    """moderation.PreviewDTO：版主视角，被移除的也显示原文。"""
    c = COMMENTS.get(i) if kind == 'comment' else None
    pst = POSTS.get(c.get('post_id') if c else i)
    if pst is None: return None
    pst = dict(pst, **OVERRIDES.get(pst['id'], {})); src = dict(c, **OVERRIDES.get(i, {})) if c else pst
    d = {"post_id": pst['id'], "community": pst.get('community', ''), "title": pst.get('title', ''), "body": (src.get('body') or '')[:500],
         "author": src.get('author'), "author_is_bot": bool(src.get('author_is_bot')), "deleted": bool(src.get('deleted')),
         "removed": bool(src.get('removed')), "score": src.get('score', 0),
         "permalink": "/v/%s/comments/%s" % (pst.get('community', ''), pst['id']) + ("/_/" + i if c else ""), "created_at": src.get('created_at')}
    if c: d["comment_id"] = i
    else:
        if pst.get('url'): d["url"] = pst['url']
        for f in ('locked', 'stickied', 'nsfw', 'spoiler'):
            if pst.get(f): d[f] = True
    if src.get('removal'): d["removal"] = src['removal']
    return d
def _mod_state(name):
    k = name.lower()
    if k in MOD: return MOD[k]
    posts = [x for x in POSTS.values() if x.get('community', '').lower() == k]
    cmts = [x for x in COMMENTS.values() if x.get('community', '').lower() == k and not x.get('deleted')]
    def q(kind, i, reasons, notes, minutes, status='open', resolution=None):
        return {"target_type": kind, "target_id": i, "report_count": sum(r["count"] for r in reasons),
                "site_report_count": sum(r["count"] for r in reasons if r["reason"] not in ('community_rule', 'automod')),
                "reasons": reasons, "notes": notes, "status": status, "resolution": resolution,
                "resolved_by": ME_SRV.get('username') if resolution else None, "resolved_at": _ago(minutes - 30) if resolution else None,
                "first_reported_at": _ago(minutes + 60), "last_reported_at": _ago(minutes)}
    queue = []
    if posts: queue.append(q('post', posts[0]['id'], [{"reason": "community_rule", "rule": "标题需说明具体问题", "count": 2}, {"reason": "spam", "count": 1}],
                             ["标题看不出要问什么", "同样的内容昨天也发过"], 40))
    if cmts: queue.append(q('comment', cmts[0]['id'], [{"reason": "harassment", "count": 2}], ["阴阳怪气，针对楼主"], 12))
    if len(cmts) > 1: queue.append(q('comment', cmts[-1]['id'], [{"reason": "automod", "rule": "外部链接", "count": 1}], [], 3))
    if len(posts) > 1: queue.append(q('post', posts[1]['id'], [{"reason": "misinformation", "count": 1}], [], 1800, 'resolved', 'dismiss_reports'))
    queue.sort(key=lambda x: x["last_reported_at"], reverse=True)
    rules = [{"id": _mid('r', 100 + n), "position": n, "title": t, "description": d, "applies_to": a} for n, (t, d, a) in enumerate([
        ("友善交流", "禁止人身攻击、骚扰和歧视性言论，对事不对人。", "both"),
        ("标题需说明具体问题", "求助帖请在标题里写清楚问题，不要只写「求助」「急」。", "post"),
        ("禁止广告和引流", "未经版主同意不得发布推广链接、二维码或私信引流。", "both")], 1)]
    me = ME_SRV.get('username')
    bans = [{"username": "spam_king_88", "reason": "多次发布广告链接", "mod_note": "第三次了，直接永久", "expires_at": None, "banned_by": me, "created_at": _ago(60 * 24 * 6)},
            {"username": "AngryGamer42", "reason": "人身攻击其他用户（规则 1）", "mod_note": "先封七天观察", "expires_at": _ago(-60 * 24 * 5), "banned_by": me, "created_at": _ago(60 * 24 * 2)}]
    log = [{"id": _mid('l', 1), "action": "ban", "actor": me, "by_admin": False, "by_automod": False, "target_type": "user", "target_id": None,
            "target_user": "AngryGamer42", "details": {"duration_days": 7, "reason": "人身攻击其他用户（规则 1）"}, "created_at": _ago(60 * 24 * 2)},
           {"id": _mid('l', 2), "action": "edit_rules", "actor": me, "by_admin": False, "by_automod": False, "target_type": "rules", "target_id": None,
            "target_user": None, "details": {"count": 3}, "created_at": _ago(60 * 24 * 10)}]
    if len(cmts) > 1:
        log.insert(0, {"id": _mid('l', 3), "action": "filter", "actor": "AutoModerator", "by_admin": False, "by_automod": True, "target_type": "comment",
                       "target_id": cmts[-1]['id'], "target_user": cmts[-1].get('author'), "details": {"rule_id": "am1", "rule_name": "外部链接"}, "created_at": _ago(3)})
    MOD[k] = {"rules": rules, "queue": queue, "bans": bans, "log": log}
    return MOD[k]
_MSEQ = itertools.count(10)
_MOD_OWNER = ME_SRV.get('username')   # 启动时的账户（GET me 读 me.json，注册改名后仍是它）：所有社区的 owner，不能被封
def _mod_log(st, action, ttype, tid=None, tuser=None, details=None):
    st["log"].insert(0, {"id": _mid('l', next(_MSEQ)), "action": action, "actor": ME_SRV.get('username'), "by_admin": False, "by_automod": False,
                         "target_type": ttype, "target_id": tid, "target_user": tuser, "details": details or {}, "created_at": _now()})
def _mod_page(items, qs):
    cur = qs.get('cursor', [''])[0]; start = int(cur[1:]) if cur.startswith('m') and cur[1:].isdigit() else 0
    out = {"items": items[start:start + MOD_PAGE]}
    if start + MOD_PAGE < len(items): out["next_cursor"] = "m%d" % (start + MOD_PAGE)
    return out
def _mod_user(u):
    """封禁对象：帖子 / 评论作者、已有封禁、当前账户；都不是 → None（404 user not found）。"""
    names = {x.get('author') for x in list(POSTS.values()) + list(COMMENTS.values())} | {b["username"] for st in MOD.values() for b in st["bans"]} | {ME_SRV.get('username'), _MOD_OWNER}
    return next((n for n in names if n and n.lower() == u.lower()), None)
SEARCH_PAGE = 3   # GET /search 每页条数（服务端默认 20；这里取小值方便测游标）
class H(http.server.BaseHTTPRequestHandler):
    # HTTP/1.1 keep-alive：每个响应带准确的 Content-Length（204 / 304 无体无长度）；请求体无论哪个分支都读完
    # （之前很多分支不读体：HTTP/1.0 关连接时未读数据触发 RST，或残留字节污染下一个请求）；处理器异常回 500
    # 而不是半截断开 —— 这些就是 api-actions 偶发 "response ended prematurely" 的来源。
    protocol_version = 'HTTP/1.1'
    def send(self, code, body, ct='application/json'):
        if ct == 'application/json' and body: body = _envelope(code, body)
        self._sent = True
        self.send_response(code)
        if code in (204, 304) or code < 200:
            self.end_headers(); return
        self.send_header('Content-Type', ct)
        self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
    def _run(self, fn):
        self._sent, self._consumed = False, False
        with _LOCK:
            try:
                fn()
            except Exception:
                traceback.print_exc()
                if not self._sent:
                    try: self.send(500, json.dumps({"message": "fakesrv internal error"}).encode())
                    except Exception: pass
                self.close_connection = True
            finally:
                if not self._consumed:
                    try: self.body()
                    except Exception: self.close_connection = True
    def do_GET(self): self._run(self._get)
    def do_PUT(self): self._run(self._put)
    def do_POST(self): self._run(self._post)
    def do_PATCH(self): self._run(self._patch)
    def do_DELETE(self): self._run(self._delete)
    def _get(self):
        u = urllib.parse.urlparse(self.path); p = urllib.parse.unquote(u.path).strip('/')
        if p.startswith('v1/'): p = p[3:]
        if p.startswith('img/'):
            f = os.path.join(ROOT, p)
            return self.send(200, open(f, 'rb').read(), 'image/jpeg') if os.path.exists(f) else self.send(404, b'')
        if _old(p): return self.send(404, json.dumps({"message": "not found: " + p}).encode())
        m = re.fullmatch(r'(posts|comments)/([^/]+)', p)
        if m and m.group(2) in DYN:   # 本次运行里新建的（含编辑 / 删除后的状态，见 OVERRIDES）
            return self.send(200, json.dumps((POSTS if m.group(1) == 'posts' else COMMENTS)[m.group(2)], ensure_ascii=False).encode())
        qs = urllib.parse.parse_qs(u.query)
        if re.fullmatch(r'posts/[^/]+/comments|comments/[^/]+/replies', p) and qs.get('sort', ['best'])[0] not in _SORTS:
            return self.send(400, json.dumps({"message": "sort must be best, top or new"}).encode())
        lsort = 'hot'
        if _LISTING.fullmatch(p):   # 首页 / 热门 / 社区帖子列表：?sort=hot|new|top&t=
            err = _list_sort_err(qs)
            if err: return self.send(400, json.dumps({"message": err}).encode())
            lsort = qs.get('sort', ['hot'])[0] or 'hot'
        if re.fullmatch(r'users/[^/]+(/posts|/comments)?', p):   # 用户主页 / 帖子 / 评论（新 → 旧）
            name = p.split('/')[1]
            if not os.path.exists(os.path.join(ROOT, 'users', name + '.json')): return self.send(404, _nf("user"))
            if p.endswith('/posts'): items = [x for x in POSTS.values() if x.get('author') == name and x['id'] not in DELETED]   # 已删除的不列出
            elif p.endswith('/comments'): items = [_with_title(x) for x in COMMENTS.values() if x.get('author') == name and x['id'] not in DELETED]
            else: return self.send(200, open(os.path.join(ROOT, 'users', name + '.json'), 'rb').read())
            items.sort(key=lambda x: x.get('created_at') or '', reverse=True)
            return self.send(200, json.dumps({"items": items, "next_cursor": None}, ensure_ascii=False).encode())
        if p == 'me/saved':   # ?type=all|posts|comments &cursor=v<n>；项 {type, saved_at, post|comment}（评论带 post_title）
            typ = qs.get('type', [''])[0] or 'all'
            if typ not in ('all', 'posts', 'comments'): return self.send(400, json.dumps({"message": "type must be all, posts or comments"}).encode())
            items = []
            for (k, i), at in SAVED.items():
                if typ != 'all' and typ != k + 's': continue
                obj = POSTS.get(i) if k == 'post' else (_with_title(COMMENTS[i]) if i in COMMENTS else None)
                if obj: items.append({"type": k, "saved_at": at, k: obj})
            items.sort(key=lambda x: x['saved_at'], reverse=True)
            c = qs.get('cursor', [''])[0]; start = int(c[1:]) if re.fullmatch(r'v\d+', c) else 0
            nxt = "v%d" % (start + SAVED_PAGE) if start + SAVED_PAGE < len(items) else None
            return self.send(200, json.dumps({"items": items[start:start + SAVED_PAGE], "next_cursor": nxt}, ensure_ascii=False).encode())
        if p == 'me/hidden':   # 隐藏的帖子（post.DTO 列表，最近隐藏的在前）；?limit=1..100（默认 20）&cursor=h<偏移>
            lim = qs.get('limit', ['20'])[0]
            if not lim.isdigit() or not 1 <= int(lim) <= 100: return self.send(400, json.dumps({"message": "limit must be 1..100"}).encode())
            c = qs.get('cursor', [''])[0]
            if c and not re.fullmatch(r'h\d+', c): return self.send(400, json.dumps({"message": "invalid cursor"}).encode())
            items = [POSTS[i] for i, _ in sorted(HIDDEN.items(), key=lambda kv: kv[1], reverse=True) if i in POSTS]
            start, n = int(c[1:]) if c else 0, int(lim)
            nxt = "h%d" % (start + n) if start + n < len(items) else None
            return self.send(200, json.dumps({"items": items[start:start + n], "next_cursor": nxt}, ensure_ascii=False).encode())
        if p == 'feed/popular' and not os.path.exists(os.path.join(ROOT, 'feed', 'popular.json')):   # 热门 / 全站：所有帖子按分数
            items = sorted(POSTS.values(), key=lambda x: -x.get('score', 0))
            return self.send(200, _visible(json.dumps({"items": items, "next_cursor": None}, ensure_ascii=False), lsort))
        if 'cursor' in qs:   # 续页：<路径>@<cursor>.json
            f = os.path.join(ROOT, p + '@' + qs['cursor'][0] + '.json')
            if os.path.exists(f): return self.send(200, _visible(open(f, 'rb').read(), lsort) if _LISTING.fullmatch(p) else open(f, 'rb').read())
        f = os.path.join(ROOT, p + '.json')
        if os.path.exists(f): return self.send(200, _visible(open(f, 'rb').read(), lsort) if _LISTING.fullmatch(p) else open(f, 'rb').read())
        if p.startswith('media/') and p.count('/') == 1:
            mid = p[6:]
            return self.send(200, json.dumps({"id": mid, "kind": "image", "status": "ready", "url": "img/upload.jpg"}).encode()) if mid in MEDIA \
                else self.send(404, json.dumps({"message": "media not found"}).encode())
        m = re.fullmatch(r'communities/([^/]+)/(rules|modqueue|bans|modlog)', p)
        if m and (m.group(2) != 'rules' or m.group(1).lower() in MOD): return self.mod_get(m.group(1), m.group(2), qs)
        if re.fullmatch(r'communities/[^/]+/rules', p): return self.send(200, json.dumps(RULES).encode())
        if re.fullmatch(r'communities/[^/]+/members', p):
            role = urllib.parse.parse_qs(u.query).get('role', [''])[0]
            ms = [m for m in (_member("owner1", "owner"), _member("mod1", "moderator")) if not role or m["role"] == role]
            return self.send(200, json.dumps({"items": ms, "next_cursor": None}).encode())
        if p == 'search': return self.search(qs)
        if p == 'search/suggest':
            pc = _fixture('search/popular-communities.json', [])[:1]
            return self.send(200, json.dumps({"queries": [{"query": qs.get('q', [''])[0]}], "communities": pc}, ensure_ascii=False).encode())
        if p.endswith('/comments/search'): return self.send(200, b'[]')
        if p.endswith('/original'): return self.send(200, b'{"title":"Original title","body":"Original body","language":"en"}')
        if re.fullmatch(r'(posts|comments)/[^/]+/report-reasons', p):   # 服务端 ReasonsDTO
            return self.send(200, json.dumps({"site": [{"reason": "spam", "title": "Spam"}],
                                              "rules": [dict(RULES[0], applies_to="both")]}).encode())
        if p.startswith('gifs/search'): return self.send(200, b'[{"id":"g1","url":"https://example.com/g1.gif","preview_url":"img/g1.png"}]')
        if p == 'notifications':   # ?cursor=n7 &unread_only=true
            items = [n for n in NOTIFS if not n["read"]] if qs.get('unread_only', [''])[0] in ('true', '1') else NOTIFS
            c = qs.get('cursor', ['n0'])[0]; start = int(c[1:]) if re.fullmatch(r'n\d+', c) else 0
            nxt = "n%d" % (start + _NPAGE) if start + _NPAGE < len(items) else None
            return self.send(200, json.dumps({"items": items[start:start + _NPAGE], "next_cursor": nxt}, ensure_ascii=False).encode())
        if p == 'me/notification-settings':
            return self.send(200, json.dumps(NSET).encode())
        if p == 'notifications/unread-count':
            n = sum(1 for x in NOTIFS if not x["read"])
            return self.send(200, json.dumps({"count": n, "capped": n >= 1000}).encode())
        if re.fullmatch(r'comments/[^/]+/context', p):   # 祖先链（根 → 父，不含目标）
            cid = p.split('/')[1]
            chain = [dict(COMMENT_T, id="0190f2a4-0000-7000-8000-0000000000a1", parent_id=None, depth=0, body="root"),
                     dict(COMMENT_T, id="0190f2a4-0000-7000-8000-0000000000a2", parent_id="0190f2a4-0000-7000-8000-0000000000a1", depth=1, body="parent")]
            return self.send(200, json.dumps({"items": chain if cid not in [c["id"] for c in chain] else []}, ensure_ascii=False).encode())
        if re.fullmatch(r'comments/[^/]+', p):   # 单条评论
            return self.send(200, json.dumps(dict(COMMENT_T, id=p.split('/')[1], parent_id="0190f2a4-0000-7000-8000-0000000000a2", depth=2, body="target"),
                                             ensure_ascii=False).encode())
        if p == 'me/bots': return self.send(200, json.dumps([BOT]).encode())
        if p == 'me/bot-chats': return self.send(200, json.dumps([_conv()]).encode())
        if p.startswith('me/bot-chats/') and p.endswith('/messages'):   # ?cursor= 返回更早一页（这里为空）
            older = 'cursor' in urllib.parse.parse_qs(u.query)
            return self.send(200, json.dumps({"items": [] if older else MSGS, "next_cursor": None if older else "c1"}).encode())
        if p.startswith('me/bots/') and p.endswith('/settings'): return self.send(200, json.dumps(SETTINGS).encode())
        if p == 'bots': return self.send(200, json.dumps({"items": [PUB], "next_cursor": None}).encode())
        if p.startswith('bots/') and p.count('/') == 1: return self.send(200, json.dumps(_public(p[5:])).encode())
        if p.startswith('me/bots/') and p.endswith('/tokens'):
            return self.send(200, b'[{"id":"tok1","name":"prod","last_used_at":null,"revoked":false,"created_at":"2026-10-26T00:00:00Z"}]')
        if p.startswith('me/bots/'): return self.send(200, json.dumps(BOT).encode())
        if p.startswith('me/custom-feeds'): return self.send(200, b'[{"id":"feed1","name":"Games","community_count":2,"contains":false}]')
        if p.endswith('/user-flair'): return self.send(200, b'{"flairs":[{"id":"f1","text":"Veteran"}],"current_id":null,"show_flair":true}')
        if p.endswith('/achievements'): return self.send(200, b'[{"title":"\xe6\x8e\xa2\xe7\xb4\xa2","unlocked":0,"total":1,"items":[]}]')
        if p.endswith('/stats'): return self.send(200, b'{"posts":0,"comments":0}')
        if p.endswith('/awards'):
            return self.send(200, json.dumps({"balance": 0, "awards": [{"id": "a1", "name": "free", "icon": "img/award.png", "cost": 0}]}).encode())
        if p.endswith('/share-link'): return self.send(200, json.dumps({"url": "https://example.com/s/" + p.split('/')[1]}).encode())
        self.send(404, json.dumps({"message": "not found: " + p}).encode())
    def _not_mod(self, name):
        if name.lower().startswith('nomod'):
            self.send(403, json.dumps({"message": "only moderators of v/%s can do this" % name}).encode()); return True
        return False
    def mod_get(self, name, what, qs):
        """GET communities/{name}/rules|modqueue|bans|modlog（规则任何人可看，其余只给版主）。"""
        if what != 'rules' and self._not_mod(name): return
        st = _mod_state(name)
        if what == 'rules': return self.send(200, json.dumps(st["rules"], ensure_ascii=False).encode())
        if what == 'modqueue':
            status = qs.get('status', ['open'])[0] or 'open'; kind = qs.get('kind', [''])[0]
            if status not in ('open', 'resolved'): return self.send(400, json.dumps({"message": "status must be open or resolved"}).encode())
            if kind not in ('', 'post', 'comment'): return self.send(400, json.dumps({"message": "kind must be post or comment"}).encode())
            items = [dict(x, target=_preview(x["target_type"], x["target_id"])) for x in st["queue"] if x["status"] == status and (not kind or x["target_type"] == kind)]
            if status == 'resolved': items.sort(key=lambda x: x["resolved_at"] or '', reverse=True)
            return self.send(200, json.dumps(_mod_page(items, qs), ensure_ascii=False).encode())
        if what == 'bans': return self.send(200, json.dumps(_mod_page(st["bans"], qs), ensure_ascii=False).encode())
        action = qs.get('action', [''])[0]
        if action and action not in _LOGGED: return self.send(400, json.dumps({"message": "unknown action"}).encode())
        return self.send(200, json.dumps(_mod_page([x for x in st["log"] if not action or x["action"] == action], qs), ensure_ascii=False).encode())
    def mod_rules(self, name, b):
        """PUT communities/{name}/rules {"rules":[{id?,title,description,applies_to}]}：整组替换（≤15），返回保存后的规则。"""
        if self._not_mod(name): return
        st = _mod_state(name); rules = b.get('rules')
        if not isinstance(rules, list): return self.send(400, json.dumps({"message": "rules is required"}).encode())
        if len(rules) > 15: return self.send(400, json.dumps({"message": "a community can have at most 15 rules"}).encode())
        known = {r["id"] for r in st["rules"]}; out, titles = [], set()
        for n, r in enumerate(rules, 1):
            extra = sorted(set(r) - {'id', 'title', 'description', 'applies_to'}) if isinstance(r, dict) else ['?']
            if extra: return self.send(400, json.dumps({"message": "unknown field: " + ", ".join(extra)}).encode())
            rid = r.get('id') or ''; title = (r.get('title') or '').strip()
            if rid and rid not in known: return self.send(400, json.dumps({"message": "rules[%d].id must be an existing rule of this community (or empty for a new rule)" % (n - 1)}).encode())
            if not 1 <= len(title) <= 100 or '\n' in title: return self.send(400, json.dumps({"message": "rules[%d].title must be 1-100 characters on one line" % (n - 1)}).encode())
            if title in titles: return self.send(400, json.dumps({"message": "rule titles must be unique"}).encode())
            if r.get('applies_to') not in ('post', 'comment', 'both'): return self.send(400, json.dumps({"message": "rules[%d].applies_to must be post, comment or both" % (n - 1)}).encode())
            titles.add(title)
            out.append({"id": rid or _mid('r', next(_MSEQ)), "position": n, "title": title, "description": (r.get('description') or '').strip(), "applies_to": r['applies_to']})
        st["rules"] = out; _mod_log(st, 'edit_rules', 'rules', details={"count": len(out)})
        return self.send(200, json.dumps(out, ensure_ascii=False).encode())
    def mod_action(self, k, i, b):
        """POST posts|comments/{id}/mod {action, reason, notify_author} → 操作后的 post.DTO / comment.DTO；评论只支持 remove / approve / dismiss_reports。"""
        obj = (POSTS if k == 'post' else COMMENTS).get(i)
        if obj is None or i in DELETED: return self.send(404, _nf(k))
        name = obj.get('community', '')
        if self._not_mod(name): return
        act = b.get('action'); reason = (b.get('reason') or '').strip()
        if act not in (_MOD_ACTIONS if k == 'post' else {'remove', 'approve', 'dismiss_reports'}): return self.send(400, json.dumps({"message": "unsupported action"}).encode())
        if len(reason) > 300: return self.send(400, json.dumps({"message": "reason must be at most 300 characters"}).encode())
        ov = OVERRIDES.setdefault(i, {})
        if act == 'remove': ov.update(removed=True, removal={"reason": reason, "removed_at": _now(), "by_admin": False})
        elif act == 'approve': ov.update(removed=False, removal=None)
        elif act != 'dismiss_reports':
            f, on = {'lock': ('locked', True), 'unlock': ('locked', False), 'sticky': ('stickied', True), 'unsticky': ('stickied', False),
                     'mark_nsfw': ('nsfw', True), 'unmark_nsfw': ('nsfw', False), 'mark_spoiler': ('spoiler', True), 'unmark_spoiler': ('spoiler', False)}[act]
            ov[f] = on
        st = _mod_state(name)
        if act in ('remove', 'approve', 'dismiss_reports'):
            for x in st["queue"]:
                if x["target_id"] == i and x["status"] == 'open':
                    x.update(status='resolved', resolution=act, resolved_by=ME_SRV.get('username'), resolved_at=_now())
        _mod_log(st, act, k, i, obj.get('author'), {"reason": reason} if reason else {})
        return self.send(200, json.dumps(dict(obj, **ov), ensure_ascii=False).encode())
    def mod_ban(self, name, user, b):
        """PUT communities/{name}/bans/{username} {duration_days (null = 永久, 1..365), reason ≤300, mod_note ≤500} → BanDTO。"""
        if self._not_mod(name): return
        d = b.get('duration_days')
        if d is not None and (not isinstance(d, int) or isinstance(d, bool) or not 1 <= d <= 365):
            return self.send(400, json.dumps({"message": "duration_days must be 1-365, or null for a permanent ban"}).encode())
        reason, note = (b.get('reason') or '').strip(), (b.get('mod_note') or '').strip()
        if len(reason) > 300 or len(note) > 500: return self.send(400, json.dumps({"message": "reason ≤300 / mod_note ≤500 characters"}).encode())
        u = _mod_user(user)
        if u is None: return self.send(404, json.dumps({"message": "user not found"}).encode())
        if u in (ME_SRV.get('username'), _MOD_OWNER): return self.send(403, json.dumps({"message": "owners and moderators cannot be banned; remove the moderator first"}).encode())
        st = _mod_state(name)
        st["bans"] = [x for x in st["bans"] if x["username"] != u]
        ban = {"username": u, "reason": reason, "mod_note": note, "expires_at": _ago(-60 * 24 * d) if d else None, "banned_by": ME_SRV.get('username'), "created_at": _now()}
        st["bans"].insert(0, ban)
        _mod_log(st, 'ban', 'user', tuser=u, details=dict({"duration_days": d}, **({"reason": reason} if reason else {})))
        return self.send(200, json.dumps(ban, ensure_ascii=False).encode())
    def mod_unban(self, name, user):
        """DELETE communities/{name}/bans/{username}：204；没被封也 204（幂等）；用户不存在 404。"""
        self.body()
        if self._not_mod(name): return
        u = _mod_user(user)
        if u is None: return self.send(404, json.dumps({"message": "user not found"}).encode())
        st = _mod_state(name); before = len(st["bans"])
        st["bans"] = [x for x in st["bans"] if x["username"] != u]
        if len(st["bans"]) < before: _mod_log(st, 'unban', 'user', tuser=u)
        return self.send(204, b'')
    def search(self, qs):
        """GET /v1/search（internal/search/handler.go）：校验与服务端一致；q 按空白切词任一命中；每页 SEARCH_PAGE 条，cursor = s<偏移>。"""
        g = lambda k: qs.get(k, [''])[0]
        q, typ, sort, tm, cm, cur = g('q').strip(), g('type') or 'posts', g('sort') or 'relevance', g('time'), g('community'), g('cursor')
        bad = lambda m: self.send(400, json.dumps({"message": m}).encode())
        if not 1 <= len(q) <= 100: return bad("q must be 1..100 characters")
        if sort not in ('relevance', 'new', 'top'): return bad("sort must be relevance, new or top")
        if tm not in ('', 'all', 'hour', 'day', 'week', 'month', 'year'): return bad("time must be hour, day, week, month, year or all")
        if typ not in ('posts', 'comments', 'communities', 'users'): return bad("type must be posts, comments, communities or users")
        if typ in ('communities', 'users'):
            if sort != 'relevance': return bad("communities and users can only be sorted by relevance")
            if tm: return bad("time is only valid for posts and comments")
            if cm: return bad("community is only valid for posts and comments")
        if cm and not os.path.exists(os.path.join(ROOT, 'communities', cm + '.json')): return self.send(404, json.dumps({"message": "community not found"}).encode())
        words = [w.lower() for w in q.split()]
        def score(*fields): return sum(1 for w in words if any(w in (f or '').lower() for f in fields))
        posts = _fixture('feed/home.json', {}).get('items', [])
        if typ == 'posts':
            hits = [(x, score(x.get('title'), x.get('body'), x.get('community')), x.get('score', 0)) for x in posts if not cm or x.get('community') == cm]
        elif typ == 'comments':
            titles = {x['id']: x['title'] for x in posts}; hits = []
            for x in posts:
                if cm and x.get('community') != cm: continue
                for c in _fixture('posts/%s/comments.json' % x['id'], {}).get('items', []):
                    if c.get('distinguished') == 'automod': continue
                    hits.append((dict(c, post_title=titles[x['id']]), score(c.get('body')), c.get('score', 0)))
        elif typ == 'communities':
            d = os.path.join(ROOT, 'communities')
            hits = [(c, score(c.get('name'), c.get('title'), c.get('description')), c.get('member_count', 0))
                    for c in (json.load(open(os.path.join(d, f), encoding='utf-8')) for f in sorted(os.listdir(d)) if f.endswith('.json'))]
        else:
            d = os.path.join(ROOT, 'users')
            hits = [(u, score(u.get('username'), u.get('display_name')), u.get('hrosto', 0))
                    for u in (json.load(open(os.path.join(d, f), encoding='utf-8')) for f in sorted(os.listdir(d)) if f.endswith('.json'))]
        hits = [h for h in hits if h[1] > 0]
        if sort == 'top': hits.sort(key=lambda h: -h[2])
        elif sort == 'relevance': hits.sort(key=lambda h: -h[1])
        start = int(cur[1:]) if re.fullmatch(r's\d+', cur or '') else 0
        nxt = "s%d" % (start + SEARCH_PAGE) if start + SEARCH_PAGE < len(hits) else None
        return self.send(200, json.dumps({"items": [h[0] for h in hits[start:start + SEARCH_PAGE]], "next_cursor": nxt}, ensure_ascii=False).encode())
    def body(self):
        # HttpClient 的 JsonContent 默认分块传输（无 Content-Length）；每个请求只读一次
        if getattr(self, '_consumed', False): return b''
        self._consumed = True
        if self.headers.get('Transfer-Encoding', '').lower() == 'chunked':
            out = b''
            while True:
                n = int(self.rfile.readline().strip() or b'0', 16)
                if n == 0: self.rfile.readline(); return out
                out += self.rfile.read(n); self.rfile.readline()
        return self.rfile.read(int(self.headers.get('Content-Length', 0)))
    def jbody(self):
        """读 JSON 请求体；有 camelCase 字段时回 400 并返回 None。"""
        raw = self.body()
        if 'json' not in (self.headers.get('Content-Type') or 'json'): return {}
        try: b = json.loads(raw or b'{}')
        except ValueError:
            self.send(400, json.dumps({"message": "invalid JSON body"}).encode()); return None
        bad = _camel_keys(b)
        if bad:
            self.send(400, json.dumps({"message": "camelCase field(s), expected snake_case: " + ", ".join(bad)}).encode())
            return None
        unk = _unknown(_path(self), b)
        if unk:
            self.send(400, json.dumps({"message": "unknown field: " + ", ".join(unk)}).encode())
            return None
        return b
    def _put(self):
        rp = _path(self)
        if rp.startswith('upload/'):   # 预签名上传（POST /media 返回的地址）：校验长度和 Content-Type
            mid = rp[7:]; data = self.body(); m = MEDIA.get(mid)
            if m is None: return self.send(404, b'', 'text/plain')
            if len(data) != m["size"] or self.headers.get('Content-Type') != m["content_type"] or self.headers.get('Authorization'):
                return self.send(403, b'signature mismatch', 'text/plain')
            m["uploaded"] = True
            return self.send(200, b'', 'text/plain')
        if _old(rp): self.body(); return self.send(404, json.dumps({"message": "not found: " + rp}).encode())
        if self.save(rp, True): return
        b = self.jbody(); p = urllib.parse.urlparse(self.path).path
        if b is None: return
        if rp == 'me/notification-settings':
            bad = [k for k in b if k not in NSET_KEYS]
            if bad: return self.send(400, json.dumps({"message": "unknown notification setting", "details": {"field": bad[0]}}).encode())
            if not b: return self.send(400, json.dumps({"message": "at least one setting is required"}).encode())
            if any(not isinstance(v, bool) for v in b.values()): return self.send(400, json.dumps({"message": "invalid JSON body"}).encode())
            NSET.update(b)
            return self.send(200, json.dumps(NSET).encode())
        m = re.fullmatch(r'communities/([^/]+)/rules', rp)
        if m: return self.mod_rules(m.group(1), b)
        m = re.fullmatch(r'communities/([^/]+)/bans/([^/]+)', rp)
        if m: return self.mod_ban(m.group(1), m.group(2), b)
        if re.fullmatch(r'communities/[^/]+/bell', rp):
            if b.get('level') not in ('all', 'popular', 'off'): return self.send(400, json.dumps({"message": "invalid level"}).encode())
            return self.send(200, json.dumps({"level": b['level']}).encode())
        if '/me/bots/' in p and p.endswith('/status'):
            return self.send(200, json.dumps(dict(BOT, status=b.get('status', 'active'))).encode())
        self.send(204, b'')
    def _patch(self):
        b = self.jbody(); p = urllib.parse.urlparse(self.path).path
        if b is None: return
        m = re.fullmatch(r'(posts|comments)/([^/]+)', _path(self))
        if m: return self.edit(m.group(1)[:-1], m.group(2), b)
        if _path(self) == 'me':   # 改资料：返回服务端 MeDTO
            ME_SRV.update({k: v for k, v in b.items() if v is not None})
            return self.send(200, json.dumps(ME_SRV).encode())
        if p.endswith('/settings'):   # bot 行为与权限
            err = _patch_settings(b)
            return self.send(400, json.dumps({"message": err}).encode()) if err else self.send(200, json.dumps(SETTINGS).encode())
        if p.endswith('/profile'):   # bot 主页外观（后端待实现）
            out = dict(BOT, **{k: v for k, v in b.items() if v is not None and k not in ('mood', 'clear_mood')})
            out['mood'] = None if b.get('clear_mood') else b.get('mood')
            return self.send(200, json.dumps(out).encode())
        self.send(200, json.dumps(dict(BOT, **{k: v for k, v in b.items() if v is not None})).encode())
    def _own(self, k, i):
        """作者检查（post.service.own / comment.service.Update）：不存在 404，不是作者 403；返回对象或 None（已回错误）。"""
        obj = (POSTS if k == 'post' else COMMENTS).get(i)
        if obj is None: self.send(404, _nf(k)); return None
        if obj.get('author') != ME_SRV.get('username'):
            self.send(403, json.dumps({"message": "only the author can change this " + k}).encode()); return None
        return obj
    def edit(self, k, i, b):
        """PATCH /posts/{id} {body?, nsfw?, spoiler?}（链接帖不能带 body；都没给时原样返回）/ PATCH /comments/{id} {body}（必填 1..10000）。"""
        if i in DELETED: return self.send(404, _nf(k))
        obj = self._own(k, i)
        if obj is None: return
        ov = {}
        if k == 'post':
            if b.get('body') is not None:
                if obj.get('kind') == 'link': return self.send(400, json.dumps({"message": "link posts have no body"}).encode())
                if not isinstance(b['body'], str) or len(b['body'].strip()) > 40000:
                    return self.send(400, json.dumps({"message": "body must be valid text of at most 40000 characters"}).encode())
                ov['body'] = b['body'].strip()
            for f in ('nsfw', 'spoiler'):
                if b.get(f) is not None: ov[f] = bool(b[f])
            if not ov: return self.send(200, json.dumps(dict(obj, viewer_is_author=True), ensure_ascii=False).encode())
        else:
            body = b.get('body')
            if body is None: return self.send(400, json.dumps({"message": "body is required"}).encode())
            if not isinstance(body, str) or not 1 <= len(body.strip()) <= 10000:
                return self.send(400, json.dumps({"message": "body must be 1-10000 characters of valid text"}).encode())
            ov['body'] = body.strip()
        if 'body' in ov: ov['edited_at'] = _now()
        OVERRIDES.setdefault(i, {}).update(ov)
        self.send(200, json.dumps(dict(obj, **OVERRIDES[i], viewer_is_author=True), ensure_ascii=False).encode())
    def remove(self, k, i):
        """DELETE /posts|comments/{id}：只有作者能删（403），幂等 204。之后帖子标题「[已删除]」并从列表消失；评论正文「[已删除]」留在树里。"""
        self.body()
        if self._own(k, i) is None: return
        if i not in DELETED:
            DELETED.add(i)
            if k == 'post':
                OVERRIDES.setdefault(i, {}).update(deleted=True, title="[已删除]", body="", url="", domain="", author=None, author_id=None,
                                                   author_is_bot=False, media=[], viewer_is_author=False)
            else:
                OVERRIDES.setdefault(i, {}).update(deleted=True, body="[已删除]", author=None, author_id=None, author_is_bot=False, viewer_is_author=False)
        self.send(204, b'')
    def save(self, rp, on):
        """PUT / DELETE posts|comments/{id}/save（saved.Handler.act）：无请求体，幂等，204；目标不存在 404。"""
        h = re.fullmatch(r'posts/([^/]+)/hide', rp)
        if h:   # PUT / DELETE posts/{id}/hide（saved.Handler.act）：无请求体，幂等，204；隐藏时帖子不存在 404，取消隐藏不检查
            self.body(); i = h.group(1)
            if on and i not in POSTS: self.send(404, _nf('post')); return True
            if on: HIDDEN.setdefault(i, _now())
            else: HIDDEN.pop(i, None)
            self.send(204, b''); return True
        m = re.fullmatch(r'(posts|comments)/([^/]+)/save', rp)
        if not m: return False
        self.body(); k, i = m.group(1)[:-1], m.group(2)
        if i not in (POSTS if k == 'post' else COMMENTS): self.send(404, _nf(k)); return True
        if on: SAVED.setdefault((k, i), _now())
        else: SAVED.pop((k, i), None)
        self.send(204, b''); return True
    def _delete(self):
        if self.save(_path(self), False): return
        mb = re.fullmatch(r'communities/([^/]+)/bans/([^/]+)', _path(self))
        if mb: return self.mod_unban(mb.group(1), mb.group(2))
        m = re.fullmatch(r'(posts|comments)/([^/]+)', _path(self))
        if m: return self.remove(m.group(1)[:-1], m.group(2))
        self.send(204, b'')
    def log_message(self, fmt, *a):
        # auth 接口额外记下状态码（"-> 204"），api-actions 用来确认 logout 带对了 Bearer
        code = (' -> %s' % a[1]) if '/auth/' in self.path and len(a) > 1 else ''
        with open(LOG, 'a') as f:
            f.write(self.command + ' ' + self.path + (' [auth]' if self.headers.get('Authorization') else '') + code + '\n')
    def _post(self):
        p = urllib.parse.urlparse(self.path).path; rp = _path(self)
        if _old(rp): self.body(); return self.send(404, json.dumps({"message": "not found: " + rp}).encode())
        if re.fullmatch(r'media/[^/]+/complete', rp):   # 确认上传
            self.body(); mid = rp.split('/')[1]; m = MEDIA.get(mid)
            if m is None: return self.send(404, json.dumps({"message": "media not found"}).encode())
            if not m["uploaded"]: return self.send(409, json.dumps({"message": "object not uploaded"}).encode())
            return self.send(200, json.dumps({"id": mid, "kind": "image", "status": "ready", "url": "img/upload.jpg"}).encode())
        if re.fullmatch(r'communities/[^/]+/join', rp):   # 加入社区：返回社区
            self.body(); f = os.path.join(ROOT, rp[:-5] + '.json')
            return self.send(200, open(f, 'rb').read() if os.path.exists(f) else json.dumps({"name": rp.split('/')[1]}).encode())
        if re.fullmatch(r'notifications/[^/]+/read', rp):   # 单条已读（无请求体，幂等，204）
            self.body(); nid = rp.split('/')[1]; n = next((x for x in NOTIFS if x["id"] == nid), None)
            if n is None: return self.send(404, json.dumps({"message": "notification not found"}).encode())
            n["read"] = True
            return self.send(204, b'')
        b = self.jbody()
        if b is None: return
        if rp == 'media':   # 申请上传：返回预签名 PUT 地址
            if not (isinstance(b.get('size'), int) and b['size'] > 0) or not b.get('content_type'):
                return self.send(400, json.dumps({"message": "content_type and size required"}).encode())
            mid = "0190f2a4-0000-7000-8000-00000000m%03d" % next(_SEQ)
            MEDIA[mid] = {"size": b['size'], "content_type": b['content_type'], "uploaded": False}
            return self.send(201, json.dumps({"media": {"id": mid, "kind": "image", "status": "pending"},
                                              "upload": {"method": "PUT", "url": "http://127.0.0.1:%d/upload/%s" % (PORT, mid),
                                                         "headers": {"Content-Type": b['content_type']}, "expires_at": "2026-12-31T00:00:00Z"}}).encode())
        if rp == 'notifications/read-all':   # {"up_to"?}：只标 up_to 及更早的（列表新 → 旧）
            ids = [x["id"] for x in NOTIFS]; up = b.get('up_to')
            if up and up not in ids: return self.send(400, json.dumps({"message": "up_to must be a notification id"}).encode())
            marked = 0
            for x in NOTIFS[ids.index(up) if up else 0:]:
                if not x["read"]: x["read"] = True; marked += 1
            return self.send(200, json.dumps({"marked": marked}).encode())
        mm = re.fullmatch(r'(posts|comments)/([^/]+)/mod', rp)
        if mm: return self.mod_action(mm.group(1)[:-1], mm.group(2), b)
        if re.fullmatch(r'(posts|comments)/[^/]+/vote', rp):
            if b.get('dir') not in (-1, 0, 1): return self.send(400, json.dumps({"message": "dir is required"}).encode())
            return self.send(200, json.dumps({"dir": b['dir'], "score": 1 + b['dir']}).encode())
        if re.fullmatch(r'(posts|comments)/[^/]+/report', rp):
            if not b.get('reason'): return self.send(400, json.dumps({"message": "reason is required"}).encode())
            if b['reason'] == 'community_rule' and not b.get('rule_id'): return self.send(400, json.dumps({"message": "rule_id is required"}).encode())
            return self.send(201, json.dumps({"target_type": rp.split('/')[0][:-1], "target_id": rp.split('/')[1], "reason": b['reason'],
                                              "rule_id": b.get('rule_id'), "created_at": _now()}).encode())
        if p.rstrip('/').endswith('me/bots'):   # 注册 bot
            return self.send(201, json.dumps(dict(BOT, username=b.get('username', ''), display_name=b.get('display_name'))).encode())
        if '/me/bot-chats/' in p and p.endswith('/messages'):   # 给 bot 发私聊；bot 立即回一句
            ic = p.split('/')[-2]
            mine = {"id": "bm_srv%d" % next(_SEQ), "dxbots_ic": ic, "from_me": True, "text": b.get('text', ''), "created_at": _now()}
            MSGS.append(mine)
            MSGS.append({"id": "bm_srv%d" % next(_SEQ), "dxbots_ic": ic, "from_me": False, "text": "echo: " + b.get('text', ''), "created_at": _now()})
            return self.send(201, json.dumps(mine).encode())
        if '/me/bots/' in p and p.endswith('/tokens'):   # 签发 token（明文只返回这一次）
            return self.send(201, json.dumps({"id": "tok2", "name": b.get('name') or '', "token": "dx_bt_fake",
                                              "dxbots_ic": BOT['dxbots_ic'], "created_at": "2026-10-26T00:00:00Z"}).encode())
        if p.rstrip('/').endswith('me/custom-feeds'):   # 新建定制信息流
            return self.send(201, b'{"id":"feed_new","name":"New feed","community_count":1,"contains":true}')
        if '/me/profile/' in p or p.rstrip('/').endswith('me/social-links'):  # 更换头像 / 横幅 / 社交链接
            return self.send(200, open(os.path.join(ROOT, 'me.json'), 'rb').read())
        if re.fullmatch(r'communities/[^/]+/posts', rp):    # 发帖：返回服务端 Post DTO（community / vote）
            if b.get('kind') not in ('text', 'link', 'image', 'video'): return self.send(400, json.dumps({"message": "invalid kind"}).encode())
            c = rp.split('/')[1]
            media = [{"id": i, "kind": "image", "status": "ready", "content_type": "image/jpeg", "url": "img/upload.jpg", "created_at": _now()}
                     for i in b.get("media_ids") or []]
            pid = "t3_srv%d" % next(_IDS)
            post = dict(POST_T, id=pid, community=c, author=ME_SRV.get("username"), author_id=ME_SRV.get("id"),
                        author_is_bot=False, kind=b['kind'], title=b.get("title", ""), body=b.get("body") or "",
                        url=b.get("url") or "", score=1, upvote_ratio=1.0, vote=1, saved=False, comment_count=0,
                        media=media, permalink="/v/%s/comments/%s" % (c, pid), created_at=_now(), edited_at=None, deleted=False,
                        viewer_is_author=True)
            POSTS[pid] = post; DYN.add(pid)
            return self.send(201, json.dumps(post, ensure_ascii=False).encode())
        if rp == 'communities':   # 建社区：CommunityDTO（创建者是 owner）
            return self.send(201, json.dumps(dict(COMMUNITY_T, id="c_new", name=b.get("name", ""), title=b.get("title", ""),
                                                  description=b.get("description", ""), visibility=b.get("visibility", "public"),
                                                  nsfw=bool(b.get("nsfw")), icon_url="", banner_url="", member_count=1,
                                                  created_at=_now(), viewer_role="owner"), ensure_ascii=False).encode())
        if rp.startswith('auth/'):   # 与 auth.Handler 一致：register / login / refresh 返回 SessionDTO，logout 要 Bearer
            if rp == 'auth/register':
                if not all(b.get(k) for k in ('username', 'email', 'password')): return self.send(400, json.dumps({"message": "username, email and password required"}).encode())
                ME_SRV.update(username=b['username'], email=b['email'])
                return self.send(201, json.dumps(_session(), ensure_ascii=False).encode())
            if rp == 'auth/login':
                if b.get('password') != 'correct-horse': return self.send(401, json.dumps({"message": "invalid credentials"}).encode())
                return self.send(200, json.dumps(_session(), ensure_ascii=False).encode())
            if rp == 'auth/refresh':
                if b.get('refresh_token') != TOKENS["refresh"]: return self.send(401, json.dumps({"message": "invalid refresh token"}).encode())
                return self.send(200, json.dumps(_session(), ensure_ascii=False).encode())
            if rp in ('auth/logout', 'auth/logout-all'):
                if self.headers.get('Authorization') != 'Bearer ' + TOKENS["access"]: return self.send(401, json.dumps({"message": "authentication required"}).encode())
                return self.send(204, b'')
            return self.send(404, json.dumps({"message": "not found: " + rp}).encode())   # google / phone / email 服务端没有
        if re.fullmatch(r'posts/[^/]+/comments', rp):   # 发评论：comment.DTO
            pid = rp.split('/')[1]; parent = b.get("parent_id") or None; cid = "t1_srv%d" % next(_IDS)
            cm = dict(COMMENT_T, id=cid, post_id=pid, parent_id=parent, author=ME_SRV.get("username"),
                      author_id=ME_SRV.get("id"), author_is_bot=False, body=b.get("body", ""), score=1, vote=1,
                      saved=False, reply_count=0, depth=0 if parent is None else 1, edited_at=None, deleted=False,
                      permalink="/v/x/comments/%s/_/%s" % (pid, cid), created_at=_now(), viewer_is_author=True)
            COMMENTS[cid] = cm; DYN.add(cid)
            return self.send(201, json.dumps(cm, ensure_ascii=False).encode())
        self.send(200, b'{}')
class _Srv(http.server.ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True
_Srv(('127.0.0.1', PORT), H).serve_forever()
