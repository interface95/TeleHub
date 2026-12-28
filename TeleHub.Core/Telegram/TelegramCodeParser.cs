using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;

namespace TeleHub.Core.Telegram;

public sealed record ParsedTelegramCode(
    string Code,
    TelegramCodeType CodeType);

public static partial class TelegramCodeParser
{
    // 明确属于登录提醒/风控通知而非登录验证码的文本特征，优先拦截防止误抓 IP、端口、日期等数字
    private static readonly string[] NonCodeNotificationMarkers =
    [
        "new login",
        "we detected a login",
        "logged in from",
        "新设备登录",
        "新的登录",
        "вошли в ваш аккаунт",
        "вход с нового устройства",
    ];

    public static Maybe<ParsedTelegramCode> Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Maybe<ParsedTelegramCode>.None;
        }

        var trimmed = text.Trim();

        // 1. 优先匹配 Telegram Web 登录码（如 "Web login code: ..." 或 "Your login code for Telegram Web..."）
        var webMatch = WebLoginCodeRegex().Match(trimmed);
        if (webMatch.Success)
        {
            var webCode = webMatch.Groups["code"].Value.Trim();
            if (webCode.Length is >= 5 and <= 16)
            {
                return Maybe.From(new ParsedTelegramCode(webCode, TelegramCodeType.WebLoginCode));
            }
        }

        // 2. 匹配官方多语言客户端登录码模板（5-6 位纯数字）
        var appMatch = AppLoginCodeRegex().Match(trimmed);
        if (appMatch.Success)
        {
            return Maybe.From(new ParsedTelegramCode(appMatch.Groups["code"].Value, TelegramCodeType.AppLoginCode));
        }

        // 3. 若整条消息仅包含登录提醒而无验证码关键词，直接拒绝
        foreach (var marker in NonCodeNotificationMarkers)
        {
            if (trimmed.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return Maybe<ParsedTelegramCode>.None;
            }
        }

        return Maybe<ParsedTelegramCode>.None;
    }

    [GeneratedRegex(
        @"(?:web\s+login\s+code|telegram\s+web[^:\r\n]{0,30}code|网页版登录(?:验证)?码)\s*[:：]?\s*(?<code>[A-Za-z0-9_-]{6,16})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex WebLoginCodeRegex();

    [GeneratedRegex(
        @"(?:login\s+code|your\s+(?:login\s+)?code|登录(?:验证)?码|登录代码|登入驗證碼|登入代碼|код\s+(?:для\s+)?входа|код\s+подтверждения|c[oó]digo\s+de\s+(?:inicio\s+de\s+sesi[oó]n|acceso|verificaci[oó]n)|c[oó]digo\s+de\s+login|kode\s+masuk|kode\s+login|giri[sş]\s+kodu|kirish\s+kodi)\s*[:：\-]?\s*(?<code>\d{5,6})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AppLoginCodeRegex();
}
