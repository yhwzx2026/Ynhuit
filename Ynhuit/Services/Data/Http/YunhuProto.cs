// 云湖 /v1/user/* 接口用的 protobuf（Wire 格式）最小解码器。
// 证据：Murexide 的 AuthRepository.getUserInfo 用 info.ADAPTER.decode(response.body.bytes())，
// 字段号见 Murexide 仓库 app/src/main/proto/user.proto；
// /v1/user/info 与 /v1/user/get-user 的成功响应都是 protobuf 二进制，不是 JSON。
// 之前按 JSON 解析必然失败（GetUserInfoAsync 返回 null → 会话账户名回落到邮箱/手机号，
// 这就是用户昵称只显示邮箱/手机号、头像只显示默认占位图的根因）。
// 解码后拼成 JsonObject（同时带 avatar 与 avatar_url 两个键），让现有 YunhuMappers 直接复用。
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;

namespace Ynhuit.Services.Data.Http;

public static class YunhuProto
{
    /// <summary>解码 GET /v1/user/info 的响应体，返回 data 对象（id/name/avatar/avatar_url/phone/email/coin/is_vip/invitation_code）；解析失败或 status.code != 1 返回 null。</summary>
    public static JsonObject? DecodeUserInfo(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return null;
        if (!StatusOk(root)) return null;
        var data = root.GetMessage(2);
        if (data is null) return null;
        var obj = new JsonObject
        {
            ["id"] = data.GetString(1) ?? "",
            ["name"] = data.GetString(2) ?? "",
        };
        var avatar = data.GetString(4) ?? "";
        obj["avatar"] = avatar;
        obj["avatar_url"] = avatar;
        obj["avatar_id"] = (long)(data.GetVarint(5) ?? 0);
        obj["phone"] = data.GetString(6) ?? "";
        obj["email"] = data.GetString(7) ?? "";
        obj["coin"] = data.GetDouble(8) ?? 0;
        obj["is_vip"] = (int)(data.GetVarint(9) ?? 0);
        obj["vip_expired_time"] = (long)(data.GetVarint(10) ?? 0);
        obj["invitation_code"] = data.GetString(12) ?? "";
        return obj;
    }

    /// <summary>
    /// 解码 POST /v1/user/get-user 的响应体，返回 {status:{code,msg}, data:{...}} 形信封，
    /// 让 GetUserByIdAsync 现有的信封判断逻辑直接复用；解析失败返回 null。
    /// data 字段号见 user.proto 的 get_user：id=1, name=2, name_id=3, avatar_url=4, avatar_id=5,
    /// medal=6, register_time=7, do_not_disturb=8, ban_time=10, online_day=11, continuous_online_day=12,
    /// is_vip=13, vip_expired_time=14, remark_info=18, profile_info=19, ipGeo=20。
    /// </summary>
    public static JsonObject? DecodeGetUser(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return null;
        var status = root.GetMessage(1);
        var data = root.GetMessage(2);
        if (data is null) return null;
        var code = status?.GetVarint(2) ?? 0;
        var msg = status?.GetString(3) ?? "";
        var d = new JsonObject
        {
            ["id"] = data.GetString(1) ?? "",
            ["name"] = data.GetString(2) ?? "",
            ["name_id"] = (long)(data.GetVarint(3) ?? 0),
        };
        var avatar = data.GetString(4) ?? "";
        d["avatar_url"] = avatar;
        d["avatar"] = avatar;
        d["avatar_id"] = (long)(data.GetVarint(5) ?? 0);
        var medals = new JsonArray();
        foreach (var m in data.GetMessages(6))
        {
            var mo = new JsonObject
            {
                ["id"] = (long)(m.GetVarint(1) ?? 0),
                ["name"] = m.GetString(2) ?? "",
                ["sort"] = (long)(m.GetVarint(5) ?? 0),
            };
            medals.Add(mo);
        }
        d["medal"] = medals;
        var register = data.GetString(7) ?? "";
        d["register_time"] = register;
        d["registerTime"] = register;
        d["do_not_disturb"] = (data.GetVarint(8) ?? 0) != 0;
        d["ban_time"] = (long)(data.GetVarint(10) ?? 0);
        d["online_day"] = (int)(data.GetVarint(11) ?? 0);
        d["continuous_online_day"] = (int)(data.GetVarint(12) ?? 0);
        d["is_vip"] = (int)(data.GetVarint(13) ?? 0);
        d["vip_expired_time"] = (long)(data.GetVarint(14) ?? 0);
        d["ipGeo"] = data.GetString(20) ?? "";
        var profile = data.GetMessage(19);
        if (profile is not null)
        {
            var p = new JsonObject
            {
                ["last_active_time"] = profile.GetString(1) ?? "",
                ["introduction"] = profile.GetString(2) ?? "",
                ["gender"] = (int)(profile.GetVarint(3) ?? 0),
                ["birthday"] = (long)(profile.GetVarint(4) ?? 0),
                ["city"] = profile.GetString(5) ?? "",
                ["district"] = profile.GetString(6) ?? "",
                ["address"] = profile.GetString(7) ?? "",
            };
            d["profile_info"] = p;
            d["profileInfo"] = p.DeepClone();
        }
        var remark = data.GetMessage(18);
        if (remark is not null)
        {
            d["remark_info"] = new JsonObject
            {
                ["remark_name"] = remark.GetString(1) ?? "",
                ["phone_number"] = remark.GetString(2) ?? "",
                ["extra_remark"] = remark.GetString(3) ?? "",
            };
        }
        return new JsonObject
        {
            ["status"] = new JsonObject { ["code"] = (int)code, ["msg"] = msg },
            ["data"] = d,
        };
    }

    /// <summary>
    /// 解码 POST /v1/conversation/list 的响应体，返回 {status:{code,msg}, data:[...]} 形信封
    /// （与 DecodeGetUser 同款结构，调用方按同样方式验 code）。解析失败返回 null。
    /// 字段号见 Murexide conversation.proto：ConversationList{status=1, data=2, total=3, md5=4}；
    /// ConversationData{chat_id=1, chat_type=2, remark=3, chat_content=4, timestamp_ms=5,
    /// unread_message=6, at=7, avatar_id=8, avatar_url=9, do_not_disturb=11, send_timestamp=12,
    /// name=15, certification_level=16}；ConversationStatus{number=1, code=2, msg=3}。
    /// </summary>
    public static JsonObject? DecodeConversationList(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return null;
        var status = root.GetMessage(1);
        var code = status?.GetVarint(2) ?? 0;
        var msg = status?.GetString(3) ?? "";
        // total（字段 3）以前直接丢掉——服务端截断列表时调用方完全看不见，这是旧会话
        // “无声消失”的盲区：total 比 data 多就是服务端没给全，调用方要记日志并靠本地缓存补。
        var total = (long)(root.GetVarint(3) ?? 0);
        var md5 = root.GetString(4) ?? "";
        var data = new JsonArray();
        foreach (var d in root.GetMessages(2))
        {
            data.Add(new JsonObject
            {
                ["chat_id"] = d.GetString(1) ?? "",
                ["chat_type"] = (long)(d.GetVarint(2) ?? 0),
                ["remark"] = d.GetString(3) ?? "",
                ["chat_content"] = d.GetString(4) ?? "",
                ["timestamp_ms"] = (long)(d.GetVarint(5) ?? 0),
                ["unread_message"] = (long)(d.GetVarint(6) ?? 0),
                ["at"] = (long)(d.GetVarint(7) ?? 0),
                ["avatar_id"] = (long)(d.GetVarint(8) ?? 0),
                ["avatar_url"] = d.GetString(9) ?? "",
                ["do_not_disturb"] = (long)(d.GetVarint(11) ?? 0),
                ["send_timestamp"] = (long)(d.GetVarint(12) ?? 0),
                ["name"] = d.GetString(15) ?? "",
                ["certification_level"] = (long)(d.GetVarint(16) ?? 0),
            });
        }
        return new JsonObject
        {
            ["status"] = new JsonObject { ["code"] = (int)code, ["msg"] = msg },
            ["data"] = data,
            ["total"] = total,
            ["md5"] = md5,
        };
    }

    /// <summary>
    /// 解码 POST /v1/group/info 响应（group.proto info{status=1, data=2}；
    /// Group_data{group_id=1,name=2,avatar_url=3,introduction=5,member=6,direct_join=8,
    /// permisson_level=9,category_name=11}；YunHuGram YhGroupService.getGroupInfo +
    /// YhProtoIO.parseGroupInfo 同款，请求 info_send{group_id=2}）。
    /// 返回 {status:{code,msg}, data:{...}} 信封；解析失败返回 null。成员数不映射（分享页不显）。
    /// </summary>
    public static JsonObject? DecodeGroupInfo(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return null;
        var status = root.GetMessage(1);
        var code = status?.GetVarint(2) ?? 0;
        var msg = status?.GetString(3) ?? "";
        var data = root.GetMessage(2);
        var d = new JsonObject();
        if (data is not null)
        {
            d["group_id"] = data.GetString(1) ?? "";
            d["name"] = data.GetString(2) ?? "";
            d["avatar_url"] = data.GetString(3) ?? "";
            d["introduction"] = data.GetString(5) ?? "";
            d["direct_join"] = (long)(data.GetVarint(8) ?? 0);
            d["permisson_level"] = (long)(data.GetVarint(9) ?? 0);
            d["category_name"] = data.GetString(11) ?? "";
        }
        return new JsonObject
        {
            ["status"] = new JsonObject { ["code"] = (int)code, ["msg"] = msg },
            ["data"] = d,
        };
    }

    /// <summary>最小 protobuf Wire 编码：一个 string 字段（tag + 长度 + UTF-8），给 ConversationListSend{md5} 这类单字段请求用。</summary>
    public static byte[] EncodeStringField(int field, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var out_ = new List<byte>();
        WriteVarint(out_, ((ulong)field << 3) | 2);
        WriteVarint(out_, (ulong)bytes.Length);
        out_.AddRange(bytes);
        return out_.ToArray();
    }

    // ================= 私聊消息（msg.proto / chat_ws_go.proto）================
    // 字段号全部照 Murexide 仓库 app/src/main/proto/msg.proto 与 chat_ws_go.proto；

    /// <summary>发消息的参数（send_message_send；content.image 传七牛 key 不是 URL，media 照 Murexide toMessageMedia() 填）。</summary>
    public sealed record YunhuSendMessageParams(
        string MsgId, string ChatId, int ChatType, int ContentType, string Text,
        string? ImageKey = null, string? QuoteMsgId = null, string? QuoteMsgText = null,
        string? QuoteImageUrl = null, string? QuoteImageName = null,
        YunhuSendMediaParams? Media = null);

    /// <summary>send_message_send.Media（图片/音频/视频随消息带的元数据；file_key2 与 file_key 相同，Murexide 注“据说不写会报错”）。</summary>
    public sealed record YunhuSendMediaParams(
        string FileKey, string FileHash, string FileType,
        long ImageHeight, long ImageWidth, long FileSize, string FileSuffix);

    /// <summary>list_message / list_message_by_seq 的响应：status（字段 1）+ msg（字段 2）。解析失败返回 null。</summary>
    public sealed record MsgListResult(int Code, string Msg, List<JsonObject> Messages);

    public static MsgListResult? DecodeMsgList(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return null;
        var status = root.GetMessage(1);
        var code = (int)(status?.GetVarint(2) ?? 0);
        var msg = status?.GetString(3) ?? "";
        var list = new List<JsonObject>();
        foreach (var m in root.GetMessages(2)) list.Add(MsgToJson(m));
        return new MsgListResult(code, msg, list);
    }

    /// <summary>只含 status 的响应（send/recall/edit/delete）：code==1 成功，否则 (code, msg)。</summary>
    public static (int Code, string Msg) DecodeStatus(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return (0, "");
        var status = root.GetMessage(1);
        if (status is null) return (0, "");
        return ((int)(status.GetVarint(2) ?? 0), status.GetString(3) ?? "");
    }

    /// <summary>
    /// WebSocket 二进制帧：根 INFO{seq=1, cmd=2} + data=2；push_message / edit_message 的 data.msg=2 是 WsMsg，
    /// stream_message 的 data.msg=2 是 StreamMsg{msg_id=1, recv_id=2, chat_id=3, content=4}，
    /// heartbeat_ack 只有 INFO。解不出 cmd 返回 ("", null, null)。
    /// </summary>
    public sealed record WsFrameResult(string Cmd, JsonObject? Msg, JsonObject? Stream);

    public static WsFrameResult DecodeWsFrame(byte[] bytes)
    {
        var root = ProtoMessage.Parse(bytes);
        if (root is null) return new WsFrameResult("", null, null);
        var info = root.GetMessage(1);
        var cmd = info?.GetString(2) ?? "";
        if (cmd.Length == 0) return new WsFrameResult("", null, null);
        var data = root.GetMessage(2);
        if (data is null) return new WsFrameResult(cmd, null, null);
        var inner = data.GetMessage(2);
        if (inner is null) return new WsFrameResult(cmd, null, null);
        if (cmd == "stream_message")
        {
            var s = new JsonObject
            {
                ["msgId"] = inner.GetString(1) ?? "",
                ["recvId"] = inner.GetString(2) ?? "",
                ["chatId"] = inner.GetString(3) ?? "",
                ["content"] = inner.GetString(4) ?? "",
            };
            return new WsFrameResult(cmd, null, s);
        }
        return new WsFrameResult(cmd, WsMsgToJson(inner), null);
    }

    /// <summary>Msg → JsonObject（字段名与 YunhuMappers.ChatMessageFrom 用的键一致）。</summary>
    private static JsonObject MsgToJson(ProtoMessage m) => MsgCoreToJson(m,
        contentTypeField: 4, sendTimeField: 6, deleteTimeField: 8, quoteMsgIdField: 9, msgSeqField: 10, editTimeField: 12);

    /// <summary>WsMsg → JsonObject（字段号与 Msg 不同：content_type=7, timestamp=8, delete_time=10, quote_msg_id=11, msg_seq=12, edit_time=14，另有 recv_id=3）。</summary>
    private static JsonObject WsMsgToJson(ProtoMessage m)
    {
        var o = MsgCoreToJson(m,
            contentTypeField: 7, sendTimeField: 8, deleteTimeField: 10, quoteMsgIdField: 11, msgSeqField: 12, editTimeField: 14);
        o["recvId"] = m.GetString(3) ?? "";
        o["chatId"] = m.GetString(4) ?? "";
        o["chatType"] = (long)(m.GetVarint(5) ?? 0);
        return o;
    }

    private static JsonObject MsgCoreToJson(ProtoMessage m,
        int contentTypeField, int sendTimeField, int deleteTimeField, int quoteMsgIdField, int msgSeqField, int editTimeField)
    {
        var o = new JsonObject
        {
            ["msgId"] = m.GetString(1) ?? "",
            ["direction"] = m.GetString(3) ?? "",
            ["contentType"] = (long)(m.GetVarint(contentTypeField) ?? 0),
            ["sendTime"] = (long)(m.GetVarint(sendTimeField) ?? 0),
            ["msgDeleteTime"] = (long)(m.GetVarint(deleteTimeField) ?? 0),
            ["quoteMsgId"] = m.GetString(quoteMsgIdField) ?? "",
            ["msgSeq"] = (long)(m.GetVarint(msgSeqField) ?? 0),
            ["editTime"] = (long)(m.GetVarint(editTimeField) ?? 0),
        };
        var sender = m.GetMessage(2);
        if (sender is not null)
        {
            o["sender"] = new JsonObject
            {
                ["chatId"] = sender.GetString(1) ?? "",
                ["chatType"] = (long)(sender.GetVarint(2) ?? 0),
                ["name"] = sender.GetString(3) ?? "",
                ["avatarUrl"] = sender.GetString(4) ?? "",
            };
        }
        var c = m.GetMessage(5) ?? m.GetMessage(6);
        if (c is not null)
        {
            o["content"] = new JsonObject
            {
                ["text"] = c.GetString(1) ?? "",
                ["buttons"] = c.GetString(2) ?? "",
                ["imageUrl"] = c.GetString(3) ?? "",
                ["fileName"] = c.GetString(4) ?? "",
                ["fileUrl"] = c.GetString(5) ?? "",
                ["form"] = c.GetString(7) ?? "",
                ["quoteMsgText"] = c.GetString(8) ?? "",
                ["stickerUrl"] = c.GetString(9) ?? "",
                ["postId"] = c.GetString(10) ?? "",
                ["postTitle"] = c.GetString(11) ?? "",
                ["postContent"] = c.GetString(12) ?? "",
                ["postContentType"] = c.GetString(13) ?? "",
                ["expressionId"] = c.GetString(15) ?? "",
                ["quoteImageUrl"] = c.GetString(16) ?? "",
                ["quoteImageName"] = c.GetString(17) ?? "",
                ["fileSize"] = (long)(c.GetVarint(18) ?? 0),
                ["videoUrl"] = c.GetString(19) ?? "",
                ["videoTime"] = (long)(c.GetVarint(20) ?? 0),
                ["audioUrl"] = c.GetString(21) ?? "",
                ["audioTime"] = (long)(c.GetVarint(22) ?? 0),
                ["quoteVideoUrl"] = c.GetString(23) ?? "",
                ["quoteVideoTime"] = (long)(c.GetVarint(24) ?? 0),
                ["stickerItemId"] = (long)(c.GetVarint(25) ?? 0),
                ["stickerPackId"] = (long)(c.GetVarint(26) ?? 0),
                ["callText"] = c.GetString(29) ?? "",
                ["callStatusText"] = c.GetString(32) ?? "",
                ["width"] = (long)(c.GetVarint(33) ?? 0),
                ["height"] = (long)(c.GetVarint(34) ?? 0),
                ["tip"] = c.GetString(37) ?? "",
            };
        }
        var cmd = m.GetMessage(7) ?? m.GetMessage(9);
        if (cmd is not null)
        {
            o["cmd"] = new JsonObject
            {
                ["name"] = cmd.GetString(2) ?? "",
                ["type"] = (long)(cmd.GetVarint(4) ?? 0),
            };
        }
        return o;
    }

    /// <summary>list_message_send{msg_count=2, msg_id=3, chat_type=4, chat_id=5}；msg_id 为空取最新一页。</summary>
    public static byte[] EncodeListMessage(string? msgId, int chatType, string chatId, int count = 20)
    {
        var w = new ProtoWriter();
        w.Varint(2, (ulong)count);
        w.String(3, msgId ?? "");
        w.Varint(4, (ulong)chatType);
        w.String(5, chatId);
        return w.ToArray();
    }


    /// <summary>list_message_by_seq_send{msg_seq=3, chat_type=4, chat_id=5}。</summary>
    public static byte[] EncodeListMessageBySeq(long msgSeq, int chatType, string chatId)
    {
        var w = new ProtoWriter();
        w.Varint(3, (ulong)msgSeq);
        w.Varint(4, (ulong)chatType);
        w.String(5, chatId);
        return w.ToArray();
    }

    /// <summary>send_message_send{msg_id=2, chat_id=3, chat_type=4, content=5, content_type=6, command_id=7, quote_msg_id=8, media=9}。</summary>
    /// <summary>发消息的客户端 msg_id：32 位小写十六进制、无横线（Guid "N" 格式）。
    /// 三家对照：Murexide MessageRepository.kt:319 与 YunHuGram YhSendHelper.java:101 都是 UUID.randomUUID().toString().replace("-", "")；
    /// Yhchat_MD3 主路径 MessageRepository.sendMessageWithId 用 ULID（也是无横线）。
    /// 之前用 Guid.NewGuid().ToString()（带横线，36 字符），服务端报“请求参数错误，msgId字段值非法 (yunhu_1100)”。</summary>
    public static string NewMsgId() => Guid.NewGuid().ToString("N");

    public static byte[] EncodeSendMessage(YunhuSendMessageParams p)
    {
        var content = new ProtoWriter();
        content.StringIf(1, p.Text);
        content.StringIf(9, p.ImageKey);
        content.StringIf(8, p.QuoteMsgText);
        content.StringIf(16, p.QuoteImageUrl);
        content.StringIf(17, p.QuoteImageName);
        var w = new ProtoWriter();
        w.String(2, p.MsgId);
        w.String(3, p.ChatId);
        w.Varint(4, (ulong)p.ChatType);
        w.Message(5, content.ToArray());
        w.Varint(6, (ulong)p.ContentType);
        // command_id（字段 7）：我们不传命令时为 0，Wire 会省略；之前显式写 Varint(7, 0)，与三家客户端不一致。
        w.StringIf(8, p.QuoteMsgId);
        if (p.Media is { } m)
        {
            var media = new ProtoWriter();
            media.String(1, m.FileKey);
            media.StringIf(2, m.FileHash);
            media.String(3, m.FileType);
            media.VarintIf(5, (ulong)m.ImageHeight);
            media.VarintIf(6, (ulong)m.ImageWidth);
            media.VarintIf(7, (ulong)m.FileSize);
            media.String(8, m.FileKey);
            media.StringIf(9, m.FileSuffix);
            w.Message(9, media.ToArray());
        }
        return w.ToArray();
    }

    /// <summary>recall_msg_send{msg_id=2（repeated）, chat_id=3, chat_type=4}；批量走 recall-msg-batch，形状相同。</summary>
    public static byte[] EncodeRecallMessage(IReadOnlyList<string> msgIds, string chatId, int chatType)
    {
        var w = new ProtoWriter();
        foreach (var id in msgIds) w.String(2, id);
        w.String(3, chatId);
        w.Varint(4, (ulong)chatType);
        return w.ToArray();
    }

    /// <summary>edit_message_send{msg_id=2, chat_id=3, chat_type=4, content=5{text=1, quote_msg_text=8}, content_type=6, quote_msg_id=8}。</summary>
    public static byte[] EncodeEditMessage(string msgId, string chatId, int chatType, int contentType, string text, string? quoteMsgId)
    {
        var content = new ProtoWriter();
        content.String(1, text);
        var w = new ProtoWriter();
        w.String(2, msgId);
        w.String(3, chatId);
        w.Varint(4, (ulong)chatType);
        w.Message(5, content.ToArray());
        w.Varint(6, (ulong)contentType);
        w.StringIf(8, quoteMsgId);
        return w.ToArray();
    }

    /// <summary>最小 protobuf Wire 编码器（与上面 ProtoMessage 的读取器配对）。</summary>
    internal sealed class ProtoWriter
    {
        private readonly List<byte> _buf = new();

        public void Varint(int field, ulong value)
        {
            WriteTag(field, 0);
            WriteVarint(value);
        }

        public void String(int field, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteTag(field, 2);
            WriteVarint((ulong)bytes.Length);
            _buf.AddRange(bytes);
        }

        /// <summary>proto3 默认值省略：空字符串 / 0 不编码（与 Wire / protobuf-net 行为一致；之前显式写出默认值，服务端会收到 Wire 本不会发的字段）。</summary>
        public void StringIf(int field, string? value)
        {
            if (!string.IsNullOrEmpty(value)) String(field, value);
        }

        public void VarintIf(int field, ulong value)
        {
            if (value != 0) Varint(field, value);
        }

        public void Message(int field, byte[] payload)
        {
            WriteTag(field, 2);
            WriteVarint((ulong)payload.Length);
            _buf.AddRange(payload);
        }

        public byte[] ToArray() => _buf.ToArray();

        private void WriteTag(int field, int wire) => WriteVarint((ulong)((field << 3) | wire));

        private void WriteVarint(ulong v)
        {
            while (v >= 0x80) { _buf.Add((byte)(v | 0x80)); v >>= 7; }
            _buf.Add((byte)v);
        }
    }


    private static void WriteVarint(List<byte> out_, ulong v)
    {
        while (v >= 0x80) { out_.Add((byte)(v | 0x80)); v >>= 7; }
        out_.Add((byte)v);
    }

    /// <summary>Status 消息（字段 1）：code==1 才算成功；没有 status 或 code 不是 1 都按失败处理。</summary>
    private static bool StatusOk(ProtoMessage root)
    {
        var status = root.GetMessage(1);
        if (status is null) return false;
        return status.GetVarint(2) == 1;
    }

    /// <summary>最小 protobuf Wire 格式读取器：varint / 64 位 / 长度分隔 / 32 位；未知字段跳过；格式不对返回 null。</summary>
    private sealed class ProtoMessage
    {
        private readonly Dictionary<int, List<object>> _fields = new();

        public static ProtoMessage? Parse(byte[] bytes) => Parse(new ReadOnlySpan<byte>(bytes));

        public static ProtoMessage? Parse(ReadOnlySpan<byte> bytes)
        {
            var msg = new ProtoMessage();
            var span = bytes;
            while (!span.IsEmpty)
            {
                if (!TryReadVarint(span, out var tag, out var used)) return null;
                span = span[used..];
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (field <= 0) return null;
                switch (wire)
                {
                    case 0:
                        if (!TryReadVarint(span, out var v, out used)) return null;
                        span = span[used..];
                        msg.Add(field, v);
                        break;
                    case 1:
                        if (span.Length < 8) return null;
                        msg.Add(field, BitConverter.ToDouble(span[..8]));
                        span = span[8..];
                        break;
                    case 2:
                        if (!TryReadVarint(span, out var len, out used)) return null;
                        span = span[used..];
                        if (len > int.MaxValue || len > (ulong)span.Length) return null;
                        var buf = span[..(int)len].ToArray();
                        span = span[(int)len..];
                        msg.Add(field, buf);
                        break;
                    case 5:
                        if (span.Length < 4) return null;
                        msg.Add(field, BitConverter.ToUInt32(span[..4]));
                        span = span[4..];
                        break;
                    default:
                        return null;
                }
            }
            return msg;
        }

        private void Add(int field, object value)
        {
            if (!_fields.TryGetValue(field, out var list)) _fields[field] = list = new List<object>();
            list.Add(value);
        }

        private object? First(int field) => _fields.TryGetValue(field, out var list) && list.Count > 0 ? list[0] : null;

        public ulong? GetVarint(int field) => First(field) is ulong v ? v : null;

        public string? GetString(int field)
        {
            if (First(field) is not byte[] b) return null;
            try { return Encoding.UTF8.GetString(b); } catch { return null; }
        }

        public double? GetDouble(int field) => First(field) is double d ? d : null;

        public ProtoMessage? GetMessage(int field) =>
            First(field) is byte[] b ? Parse(new ReadOnlySpan<byte>(b)) : null;

        public List<ProtoMessage> GetMessages(int field)
        {
            var list = new List<ProtoMessage>();
            if (!_fields.TryGetValue(field, out var values)) return list;
            foreach (var v in values)
                if (v is byte[] b && Parse(new ReadOnlySpan<byte>(b)) is { } m) list.Add(m);
            return list;
        }

        private static bool TryReadVarint(ReadOnlySpan<byte> span, out ulong value, out int used)
        {
            value = 0;
            used = 0;
            var shift = 0;
            while (used < span.Length && used < 10)
            {
                var b = span[used];
                used++;
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
                shift += 7;
            }
            return false;
        }
    }
}
