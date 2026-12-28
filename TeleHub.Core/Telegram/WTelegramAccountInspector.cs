using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Sessions;
using TL;
using WTelegram;

namespace TeleHub.Core.Telegram;

public sealed class WTelegramAccountInspector : ITelegramAccountInspector
{
    private const long TelegramServiceUserId = 777000;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RpcTimeout = TimeSpan.FromSeconds(10);

    static WTelegramAccountInspector()
    {
        WTelegram.Helpers.Log = (level, message) =>
        {
            if (level >= 4)
            {
                Console.Error.WriteLine($"[WTelegram:{level}] {message}");
            }
        };
    }

    public async Task<TelegramHealthCheckResult> CheckHealthAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        CancellationToken ct)
    {
        await using var handle = await ConnectAsync(session, proxy, ct).ConfigureAwait(false);
        try
        {
            var users = await handle.RaceAsync(
                handle.Client.Users_GetUsers([new InputUserSelf()]),
                RpcTimeout,
                ct).ConfigureAwait(false);

            if (users.Length == 0 || users[0] is not User)
            {
                return new TelegramHealthCheckResult(false, AccountStatus.Invalid, null, "SESSION_INVALID", "未返回当前用户信息");
            }

            return new TelegramHealthCheckResult(true, AccountStatus.Ready, null, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var (status, floodWait, code, detail) = ClassifyException(ex);
            return new TelegramHealthCheckResult(false, status, floodWait, code, detail);
        }
    }

    public async Task<TelegramCodePullResult> PullServiceMessagesAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        int? afterMessageId,
        int waitSeconds,
        CancellationToken ct)
    {
        await using var handle = await ConnectAsync(session, proxy, ct).ConfigureAwait(false);
        try
        {
            var messages = await FetchServiceMessagesOnceAsync(handle, ct).ConfigureAwait(false);
            if (!HasFreshMatchingMessage(messages, afterMessageId) && waitSeconds > 0)
            {
                messages = await WaitForFreshServiceMessagesAsync(handle, messages, afterMessageId, waitSeconds, ct).ConfigureAwait(false);
            }

            return new TelegramCodePullResult(true, AccountStatus.Ready, null, null, null, messages);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var (status, floodWait, code, detail) = ClassifyException(ex);
            return new TelegramCodePullResult(false, status, floodWait, code, detail, []);
        }
    }

    private static async Task<List<TelegramServiceMessage>> WaitForFreshServiceMessagesAsync(
        ConnectedClientHandle handle,
        List<TelegramServiceMessage> initial,
        int? afterMessageId,
        int waitSeconds,
        CancellationToken ct)
    {
        var messages = initial;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(waitSeconds, 0, 15));
        while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow < deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var delay = TimeSpan.FromSeconds(3);
            await Task.Delay(remaining < delay ? remaining : delay, ct).ConfigureAwait(false);
            messages = await FetchServiceMessagesOnceAsync(handle, ct).ConfigureAwait(false);
            if (HasFreshMatchingMessage(messages, afterMessageId))
            {
                break;
            }
        }

        return messages;
    }

    public async Task<bool> LogOutAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        CancellationToken ct)
    {
        try
        {
            await using var handle = await ConnectAsync(session, proxy, ct).ConfigureAwait(false);
            await handle.RaceAsync(handle.Client.Auth_LogOut(), RpcTimeout, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasFreshMatchingMessage(IReadOnlyList<TelegramServiceMessage> messages, int? afterMessageId)
    {
        foreach (var msg in messages)
        {
            if (afterMessageId is > 0 && msg.MessageId <= afterMessageId.Value)
            {
                continue;
            }

            if (TelegramCodeParser.TryExtract(msg.Text) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<List<TelegramServiceMessage>> FetchServiceMessagesOnceAsync(
        ConnectedClientHandle handle,
        CancellationToken ct)
    {
        var dialogs = await handle.RaceAsync(
            handle.Client.Messages_GetDialogs(limit: 20),
            RpcTimeout,
            ct).ConfigureAwait(false);

        var users = new Dictionary<long, User>();
        var chats = new Dictionary<long, ChatBase>();
        dialogs.CollectUsersChats(users, chats);

        InputPeer servicePeer = users.TryGetValue(TelegramServiceUserId, out var serviceUser)
            ? serviceUser.ToInputPeer()
            : new InputPeerUser(TelegramServiceUserId, 0);

        var history = await handle.RaceAsync(
            handle.Client.Messages_GetHistory(servicePeer, limit: 15),
            RpcTimeout,
            ct).ConfigureAwait(false);

        var result = new List<TelegramServiceMessage>();
        foreach (var msgBase in history.Messages)
        {
            if (msgBase is not Message msg || msg.flags.HasFlag(Message.Flags.out_) || string.IsNullOrWhiteSpace(msg.message))
            {
                continue;
            }

            var utc = msg.date.Kind == DateTimeKind.Utc
                ? msg.date
                : DateTime.SpecifyKind(msg.date, DateTimeKind.Utc);
            result.Add(new TelegramServiceMessage(msg.id, new DateTimeOffset(utc), msg.message));
        }

        return result;
    }

    private static async Task<ConnectedClientHandle> ConnectAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        CancellationToken ct)
    {
        var sockets = new ConcurrentBag<TcpClient>();
        var disposeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reactorFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var encryptedSession = WTelegramSessionCodec.BuildEncryptedMemorySession(session);

        string? Config(string what)
        {
            var p = session.DeviceProfile;
            return what switch
            {
                "api_id" => session.ApiId.ToString(CultureInfo.InvariantCulture),
                "api_hash" => session.ApiHash,
                "server_address" => $"{session.DcId}>{session.DcIp}:{session.DcPort}",
                "device_model" => p.DeviceModel,
                "system_version" => p.SystemVersion,
                "app_version" => p.AppVersion,
                "lang_pack" => p.LangPack,
                "system_lang_code" => p.SystemLangCode,
                "lang_code" => p.LangCode,
                "init_params" => !string.IsNullOrWhiteSpace(p.InitParamsJson)
                    ? p.InitParamsJson
                    : session.ApiId is 4 or 6
                        ? $$"""{"device_token":"__NO_GOOGLE_PLAY_SERVICES__","data":"49C1522548EBACD46CE322B6FD47F6092BB745D0F88082145CAF35E14DCC38E1","installer":"","package_id":"org.telegram.messenger.web","tz_offset":{{p.TimeZoneOffset}},"perf_cat":{{p.PerfCategory}}}"""
                        : $$"""{"tz_offset":{{p.TimeZoneOffset}},"perf_cat":{{p.PerfCategory}}}""",
                "user_id" => "-1",
                _ => null,
            };
        }

        async Task<TcpClient> ConnectTcpAsync(string host, int port)
        {
            var token = disposeCts.Token;
            token.ThrowIfCancellationRequested();

            // 严禁直连：必须经由已配置的 SOCKS5 或 HTTP CONNECT 代理建立 TCP 连接
            var tcp = proxy.Protocol == ProxyProtocol.Socks5
                ? await Socks5Connector.ConnectAsync(proxy, host, port, ConnectTimeout, token).ConfigureAwait(false)
                : await HttpConnectConnector.ConnectAsync(proxy, host, port, ConnectTimeout, token).ConfigureAwait(false);
            sockets.Add(tcp);
            return tcp;
        }

        var client = new Client(Config, encryptedSession, IgnoreSessionSave)
        {
            MaxAutoReconnects = 0,
            FloodRetryThreshold = 2,
            TcpHandler = ConnectTcpAsync,
        };

        Task OnOther(IObject obj)
        {
            if (obj is ReactorError { Exception: { } err })
            {
                reactorFailure.TrySetResult(err);
            }

            return Task.CompletedTask;
        }

        client.OnOther += OnOther;
        var handle = new ConnectedClientHandle(client, sockets, disposeCts, reactorFailure, OnOther);
        await handle.RaceAsync(client.ConnectAsync(), ConnectTimeout, ct).ConfigureAwait(false);
        return handle;
    }

    internal static (AccountStatus Status, int? FloodWaitSeconds, string ErrorCode, string ErrorDetail) ClassifyException(Exception ex)
    {
        if (ex is AggregateException { InnerException: { } inner })
        {
            return ClassifyException(inner);
        }

        if (ex is RpcException rpc)
        {
            var msg = rpc.Message ?? "";
            if (rpc.Code == 404
                || msg.Contains("Auth key not found", StringComparison.OrdinalIgnoreCase)
                || msg is "AUTH_KEY_UNREGISTERED" or "SESSION_REVOKED" or "SESSION_EXPIRED" or "AUTH_KEY_INVALID" or "AUTH_KEY_PERM_EMPTY")
            {
                return (AccountStatus.Invalid, null, msg.Length > 0 ? msg : $"RPC_{rpc.Code}", "会话密钥已失效或被注销");
            }

            if (msg is "USER_DEACTIVATED" or "USER_DEACTIVATED_BAN" or "PHONE_NUMBER_BANNED")
            {
                return (AccountStatus.Invalid, null, msg, $"账号已被封禁或注销（{msg}）");
            }

            if (msg == "FLOOD_WAIT_X")
            {
                var wait = rpc.X > 0 ? rpc.X : 60;
                return (AccountStatus.Cooldown, wait, msg, $"触发 Telegram 限流，需等待 {wait} 秒");
            }

            return (AccountStatus.Ready, null, msg.Length > 0 ? msg : $"RPC_{rpc.Code}", $"Telegram 返回错误 {rpc.Code} {msg}");
        }

        if (ex is SocketException socket)
        {
            return (AccountStatus.Ready, null, socket.SocketErrorCode.ToString(), $"代理或网络连接失败（{socket.SocketErrorCode}）");
        }

        if (ex is TimeoutException)
        {
            return (AccountStatus.Ready, null, "TIMEOUT", "连接或请求超时");
        }

        if (ex is IOException io)
        {
            return (AccountStatus.Ready, null, "PROXY_IO_ERROR", $"代理网络流中断：{io.Message}");
        }

        return (AccountStatus.Ready, null, ex.GetType().Name, ex.Message);
    }

    private static void IgnoreSessionSave(byte[] _)
    {
    }

    private sealed class ConnectedClientHandle(
        Client client,
        ConcurrentBag<TcpClient> sockets,
        CancellationTokenSource disposeCts,
        TaskCompletionSource<Exception> reactorFailure,
        Func<IObject, Task> onOther) : IAsyncDisposable
    {
        public Client Client => client;

        public async Task RaceAsync(Task task, TimeSpan timeout, CancellationToken ct)
        {
            if (reactorFailure.Task.IsCompleted)
            {
                var err = await reactorFailure.Task.ConfigureAwait(false);
                ExceptionDispatchInfo.Capture(err).Throw();
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposeCts.Token);
            var delayTask = Task.Delay(timeout, linked.Token);
            var finished = await Task.WhenAny(task, reactorFailure.Task, delayTask).ConfigureAwait(false);

            if (ReferenceEquals(finished, task))
            {
                await task.ConfigureAwait(false);
                return;
            }

            if (ReferenceEquals(finished, reactorFailure.Task))
            {
                var err = await reactorFailure.Task.ConfigureAwait(false);
                ExceptionDispatchInfo.Capture(err).Throw();
            }

            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"操作在 {timeout.TotalSeconds:0.#} 秒内未完成");
        }

        public async Task<T> RaceAsync<T>(Task<T> task, TimeSpan timeout, CancellationToken ct)
        {
            if (reactorFailure.Task.IsCompleted)
            {
                var err = await reactorFailure.Task.ConfigureAwait(false);
                ExceptionDispatchInfo.Capture(err).Throw();
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposeCts.Token);
            var delayTask = Task.Delay(timeout, linked.Token);
            var finished = await Task.WhenAny(task, reactorFailure.Task, delayTask).ConfigureAwait(false);

            if (ReferenceEquals(finished, task))
            {
                return await task.ConfigureAwait(false);
            }

            if (ReferenceEquals(finished, reactorFailure.Task))
            {
                var err = await reactorFailure.Task.ConfigureAwait(false);
                ExceptionDispatchInfo.Capture(err).Throw();
            }

            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"操作在 {timeout.TotalSeconds:0.#} 秒内未完成");
        }

        public async ValueTask DisposeAsync()
        {
            disposeCts.Cancel();
            foreach (var socket in sockets)
            {
                socket.Dispose();
            }

            client.OnOther -= onOther;
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 忽略断开清理异常
            }

            disposeCts.Dispose();
        }
    }
}
