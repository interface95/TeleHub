using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;

namespace TeleHub.Core.Sessions;

internal sealed record ParsedAccountMetadata(
    string PhoneDigits,
    long UserId,
    int ApiId,
    string ApiHash,
    string TwoFactorPassword,
    string? ExplicitCountryCode,
    string DisplayName,
    AccountDeviceProfile DeviceProfile);

internal static class AccountMetadataJsonParser
{
    public static Maybe<ParsedAccountMetadata> Parse(ReadOnlySpan<byte> jsonBytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Maybe<ParsedAccountMetadata>.None;
            }

            var rawPhone = ReadString(root, "phone_with_plus", "phone", "session_file");
            var phoneDigits = NormalizePhoneDigits(rawPhone);
            var userId = ReadLong(root, "user_id", "id");
            var apiId = (int)ReadLong(root, "app_id", "api_id");
            var apiHash = ReadString(root, "app_hash", "api_hash").Trim();
            var twoFa = ReadString(root, "twoFA", "password", "two_fa");
            var rawCountry = ReadString(root, "country", "country_code", "iso2").ToUpperInvariant();
            string? explicitCountry = rawCountry.Length == 2
                && char.IsAsciiLetterUpper(rawCountry[0])
                && char.IsAsciiLetterUpper(rawCountry[1])
                ? rawCountry
                : null;

            var firstName = ReadString(root, "first_name");
            var lastName = ReadString(root, "last_name");
            var displayName = !string.IsNullOrWhiteSpace(firstName) && !string.IsNullOrWhiteSpace(lastName)
                ? $"{firstName} {lastName}"
                : !string.IsNullOrWhiteSpace(firstName)
                    ? firstName
                    : lastName;

            var defaults = AccountDeviceProfile.ForApiId(apiId > 0 ? apiId : TelegramDcEndpoints.DefaultDesktopApiId);
            var deviceModel = Coalesce(ReadString(root, "device", "device_model"), defaults.DeviceModel);
            var systemVersion = Coalesce(ReadString(root, "sdk", "system_version"), defaults.SystemVersion);
            var appVersion = Coalesce(ReadString(root, "app_version"), defaults.AppVersion);
            var langPack = Coalesce(ReadString(root, "lang_pack"), defaults.LangPack);
            var systemLangCode = Coalesce(ReadString(root, "system_lang_code", "system_lang_pack"), defaults.SystemLangCode);
            var langCode = Coalesce(ReadString(root, "lang_code"), defaults.LangCode);
            var tzOffset = root.TryGetProperty("tz_offset", out _) ? (int)ReadLong(root, "tz_offset") : defaults.TimeZoneOffset;
            var perfCat = root.TryGetProperty("perf_cat", out _) ? (int)ReadLong(root, "perf_cat") : defaults.PerfCategory;
            var initParamsJson = BuildInitParamsJson(root, apiId, tzOffset, perfCat);

            var profile = new AccountDeviceProfile(
                deviceModel,
                systemVersion,
                appVersion,
                langPack,
                systemLangCode,
                langCode,
                tzOffset,
                perfCat,
                initParamsJson);

            return Maybe.From(new ParsedAccountMetadata(
                phoneDigits,
                userId,
                apiId,
                apiHash,
                twoFa,
                explicitCountry,
                displayName,
                profile));
        }
        catch (JsonException)
        {
            return Maybe<ParsedAccountMetadata>.None;
        }
    }

    public static string NormalizePhoneDigits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        if (raw.Length <= 128)
        {
            Span<char> buffer = stackalloc char[raw.Length];
            var count = 0;
            foreach (var c in raw)
            {
                if (!char.IsAsciiDigit(c))
                {
                    continue;
                }

                buffer[count++] = c;
            }

            return count == 0 ? "" : new string(buffer[..count]);
        }

        var rented = ArrayPool<char>.Shared.Rent(raw.Length);
        try
        {
            var count = 0;
            foreach (var c in raw)
            {
                if (!char.IsAsciiDigit(c))
                {
                    continue;
                }

                rented[count++] = c;
            }

            return count == 0 ? "" : new string(rented, 0, count);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static string? BuildInitParamsJson(JsonElement root, int apiId, int tzOffset, int perfCat)
    {
        var isAndroid = apiId is 4 or 6;
        if (!isAndroid)
        {
            using var nonAndroidMs = new MemoryStream(64);
            using (var writer = new Utf8JsonWriter(nonAndroidMs))
            {
                writer.WriteStartObject();
                writer.WriteNumber("tz_offset", tzOffset);
                if (perfCat > 0)
                {
                    writer.WriteNumber("perf_cat", perfCat);
                }

                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(nonAndroidMs.ToArray());
        }

        var deviceToken = ReadString(root, "device_token");
        var packageId = ReadString(root, "package_id");
        deviceToken = string.IsNullOrWhiteSpace(deviceToken) ? "__NO_GOOGLE_PLAY_SERVICES__" : deviceToken;
        packageId = string.IsNullOrWhiteSpace(packageId) ? "org.telegram.messenger.web" : packageId;

        using var ms = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(ms))
        {
            writer.WriteStartObject();
            writer.WriteString("device_token", deviceToken);
            writer.WriteString("data", "49C1522548EBACD46CE322B6FD47F6092BB745D0F88082145CAF35E14DCC38E1");
            writer.WriteString("installer", "");
            writer.WriteString("package_id", packageId);
            writer.WriteNumber("tz_offset", tzOffset);
            if (perfCat > 0)
            {
                writer.WriteNumber("perf_cat", perfCat);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string Coalesce(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string ReadString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (el.ValueKind == JsonValueKind.String
                && el.GetString() is { } value
                && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }

            if (el.ValueKind == JsonValueKind.Number)
            {
                return el.GetRawText();
            }
        }

        return "";
    }

    private static long ReadLong(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var el))
            {
                continue;
            }

            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n))
            {
                return n;
            }

            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
            {
                return (long)d;
            }

            if (el.ValueKind == JsonValueKind.String
                && long.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            {
                return s;
            }
        }

        return 0;
    }
}
