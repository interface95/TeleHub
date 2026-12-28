using TeleHub.Core.Models;

namespace TeleHub.Core.Telegram;

public sealed record TelegramServiceMessage(
    int MessageId,
    DateTimeOffset ReceivedAt,
    string Text);

public sealed record TelegramHealthCheckResult(
    bool IsHealthy,
    AccountStatus ResultingStatus,
    int? FloodWaitSeconds,
    string? ErrorCode,
    string? ErrorDetail);

public sealed record TelegramCodePullResult(
    bool Succeeded,
    AccountStatus ResultingStatus,
    int? FloodWaitSeconds,
    string? ErrorCode,
    string? ErrorDetail,
    IReadOnlyList<TelegramServiceMessage> Messages);

public interface ITelegramAccountInspector
{
    Task<TelegramHealthCheckResult> CheckHealthAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        CancellationToken ct);

    Task<TelegramCodePullResult> PullServiceMessagesAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        int? afterMessageId,
        int waitSeconds,
        CancellationToken ct);

    Task<bool> LogOutAsync(
        StoredSessionPayload session,
        ProxyEndpoint proxy,
        CancellationToken ct);
}
