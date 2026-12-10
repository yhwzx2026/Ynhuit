using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Http;

/// <summary>
/// 云湖私聊 WebSocket 推送（Murexide WebSocketManager 的 C# 翻版，照它抄的连接/登录/心跳/退避）：
/// wss://chat-ws-go.jwzhd.com/ws；连上先发 JSON 登录帧 {seq, cmd:"login", data:{userId, token, platform:"android", deviceId}}；
/// 心跳 15 秒发 {seq, cmd:"heartbeat", data:{}}，30 秒没收到 heartbeat_ack 就主动断开重连；
/// 断线退避 1 秒起、翻倍、上限 30 秒；推送是二进制 protobuf 帧（INFO{seq, cmd} + data，cmd=push_message/edit_message/stream_message）。
/// 注意：ClientWebSocket 不走 HttpClient 的代理设置；Murexide 用 OkHttp（走系统代理）。
/// </summary>
public sealed class YunhuChatClient : IDisposable
{
    public const string WsUrl = "wss://chat-ws-go.jwzhd.com/ws";

    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _loopCts;
    private Task? _maintainer;
    private string? _userId;
    private string? _token;
    private string? _deviceId;
    private DateTimeOffset _lastHeartbeatAck = DateTimeOffset.MinValue;
    private bool _connected;
    private bool _disposed;

    public bool IsConnected { get { lock (_gate) return _connected; } }

    /// <summary>实时到的消息（push_message 新消息/撤回、edit_message 编辑/撤回；调用方按 ChatId/ChatType 过滤、自己切 UI 线程）。</summary>
    public event EventHandler<ChatMessage>? MessageReceived;

    /// <summary>流式内容片段（stream_message；机器人流式回复用，1v1 人类消息一般没有）。</summary>
    public event EventHandler<(string MsgId, string ChatId, string Content)>? StreamContentReceived;

    public event EventHandler<bool>? ConnectionChanged;

    /// <summary>保证连接：没登录（userId/token 为空）时什么都不做；凭证换了断开旧连接重连。</summary>
    public void EnsureConnected(string? userId, string? token, string? deviceId)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token)) return;
            var changed = _userId != userId || _token != token || _deviceId != deviceId;
            _userId = userId;
            _token = token;
            _deviceId = deviceId;
            if (_maintainer is null)
            {
                _loopCts = new CancellationTokenSource();
                _maintainer = Task.Run(() => MaintainAsync(_loopCts.Token));
            }
            else if (changed)
            {
                DisconnectSocket();
            }
        }
    }

    /// <summary>退出登录时断开（maintainer 随后发现没凭证就停在等待，不再重连）。</summary>
    public void Disconnect()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _userId = null;
            _token = null;
            DisconnectSocket();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _loopCts?.Cancel();
            DisconnectSocket();
        }
        _loopCts?.Dispose();
    }

    private void DisconnectSocket()
    {
        var socket = _socket;
        if (socket is null) return;
        try { socket.Abort(); } catch { }
    }

    private void SetConnected(bool value)
    {
        bool changed;
        lock (_gate)
        {
            changed = _connected != value;
            _connected = value;
        }
        if (changed) ConnectionChanged?.Invoke(this, value);
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            string? userId, token, deviceId;
            lock (_gate)
            {
                userId = _userId;
                token = _token;
                deviceId = _deviceId;
            }
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token))
            {
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }
            try
            {
                await RunSessionAsync(userId, token, deviceId ?? "", ct).ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(1);
            }
            catch (OperationCanceledException) { break; }
            catch { /* 掉线：退避后重连 */ }
            if (ct.IsCancellationRequested) break;
            try { await Task.Delay(backoff, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
        }
    }

    private async Task RunSessionAsync(string userId, string token, string deviceId, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("User-Agent", "Ynhuit/0.1");
        lock (_gate) _socket = socket;
        try
        {
            await socket.ConnectAsync(new Uri(WsUrl), ct).ConfigureAwait(false);
            SetConnected(true);
            _lastHeartbeatAck = DateTimeOffset.UtcNow;
            await SendTextAsync(socket, LoginJson(userId, token, deviceId), ct).ConfigureAwait(false);
            var heartbeat = HeartbeatLoopAsync(socket, ct);
            await ReceiveLoopAsync(socket, ct).ConfigureAwait(false);
            try { await heartbeat.ConfigureAwait(false); } catch { }
        }
        finally
        {
            lock (_gate)
            {
                if (_socket == socket) _socket = null;
            }
            SetConnected(false);
            try { socket.Dispose(); } catch { }
        }
    }

    private async Task HeartbeatLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            try { await Task.Delay(HeartbeatInterval, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            if (socket.State != WebSocketState.Open) break;
            if (DateTimeOffset.UtcNow - _lastHeartbeatAck > HeartbeatTimeout)
            {
                // 超过 30 秒没收到心跳回执：主动断开，走重连
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "heartbeat timeout", CancellationToken.None).ConfigureAwait(false); } catch { }
                break;
            }
            try { await SendTextAsync(socket, HeartbeatJson(), ct).ConfigureAwait(false); } catch { break; }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try { result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch { break; }
            if (result.MessageType == WebSocketMessageType.Close)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).ConfigureAwait(false); } catch { }
                break;
            }
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;
            var bytes = message.ToArray();
            message.SetLength(0);
            try
            {
                if (result.MessageType == WebSocketMessageType.Text) HandleText(Encoding.UTF8.GetString(bytes));
                else if (result.MessageType == WebSocketMessageType.Binary) HandleBinary(bytes);
            }
            catch { /* 一帧解析失败不影响整条连接 */ }
        }
    }

    private void HandleText(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var cmd = doc.RootElement.TryGetProperty("cmd", out var c) ? c.GetString() : null;
            if (cmd == "heartbeat_ack") _lastHeartbeatAck = DateTimeOffset.UtcNow;
            // invite_apply 等其他文本帧：目前不需要，忽略
        }
        catch { }
    }

    private void HandleBinary(byte[] bytes)
    {
        var frame = YunhuProto.DecodeWsFrame(bytes);
        switch (frame.Cmd)
        {
            case "heartbeat_ack":
                _lastHeartbeatAck = DateTimeOffset.UtcNow;
                break;
            case "push_message":
            case "edit_message":
                if (frame.Msg is { } m)
                {
                    string? userId;
                    lock (_gate) userId = _userId;
                    var chat = YunhuMappers.ChatMessageFrom(m,
                        YunhuJson.GetStr(m, "chatId"), (int)YunhuJson.GetLong(m, "chatType"), userId);
                    MessageReceived?.Invoke(this, chat);
                }
                break;
            case "stream_message":
                if (frame.Stream is { } s)
                {
                    StreamContentReceived?.Invoke(this, (
                        YunhuJson.GetStr(s, "msgId"), YunhuJson.GetStr(s, "chatId"), YunhuJson.GetStr(s, "content")));
                }
                break;
            default:
                // file_send_message / bot_board_message / draft_input 等：1v1 私聊不需要，忽略
                break;
        }
    }

    private static Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    private static string LoginJson(string userId, string token, string deviceId) =>
        JsonSerializer.Serialize(new
        {
            seq = Guid.NewGuid().ToString(),
            cmd = "login",
            data = new { userId, token, platform = "android", deviceId },
        });

    private static string HeartbeatJson() =>
        JsonSerializer.Serialize(new
        {
            seq = Guid.NewGuid().ToString(),
            cmd = "heartbeat",
            data = new { },
        });
}
