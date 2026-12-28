using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;

namespace TeleHub.Core.Sessions;

internal sealed record WTelegramSessionData(
    int ApiId,
    long UserId,
    int MainDcId,
    string DcIp,
    int DcPort,
    byte[] AuthKey);

public static class WTelegramSessionCodec
{
    internal static Maybe<WTelegramSessionData> Decrypt(byte[] fileBytes, string apiHashHex)
    {
        var cleanHash = (apiHashHex ?? "").Trim();
        if (cleanHash.Length != 32 || fileBytes.Length < 48)
        {
            return Maybe<WTelegramSessionData>.None;
        }

        byte[] keyBytes;
        try
        {
            keyBytes = Convert.FromHexString(cleanHash);
        }
        catch (FormatException)
        {
            return Maybe<WTelegramSessionData>.None;
        }

        var jsonBytes = TryDecryptDiskBlock(fileBytes, keyBytes) ?? TryDecryptRawBlock(fileBytes, keyBytes);
        if (jsonBytes is null)
        {
            return Maybe<WTelegramSessionData>.None;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            var root = doc.RootElement;
            if (!root.TryGetProperty("MainDC", out var mainDcEl) || mainDcEl.ValueKind != JsonValueKind.Number)
            {
                return Maybe<WTelegramSessionData>.None;
            }

            var mainDc = mainDcEl.GetInt32();
            if (mainDc <= 0)
            {
                return Maybe<WTelegramSessionData>.None;
            }

            var apiId = root.TryGetProperty("ApiId", out var apiIdEl) && apiIdEl.ValueKind == JsonValueKind.Number
                ? apiIdEl.GetInt32()
                : 0;
            var userId = root.TryGetProperty("UserId", out var uidEl) && uidEl.ValueKind == JsonValueKind.Number
                ? uidEl.GetInt64()
                : 0L;

            if (!root.TryGetProperty("DCSessions", out var dcSessionsEl)
                || !dcSessionsEl.TryGetProperty(mainDc.ToString(CultureInfo.InvariantCulture), out var dcEl))
            {
                return Maybe<WTelegramSessionData>.None;
            }

            if (!dcEl.TryGetProperty("AuthKey", out var keyEl)
                || keyEl.GetString() is not { Length: > 0 } keyBase64)
            {
                return Maybe<WTelegramSessionData>.None;
            }

            var authKey = Convert.FromBase64String(keyBase64);
            if (authKey.Length != 256)
            {
                return Maybe<WTelegramSessionData>.None;
            }

            var (resolvedIp, resolvedPort) = ReadDataCenterEndpoint(dcEl, mainDc);
            return Maybe.From(new WTelegramSessionData(apiId, userId, mainDc, resolvedIp, resolvedPort, authKey));
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return Maybe<WTelegramSessionData>.None;
        }
    }

    private static (string Ip, int Port) ReadDataCenterEndpoint(JsonElement dcEl, int mainDc)
    {
        if (!dcEl.TryGetProperty("DataCenter", out var dcInfoEl) || dcInfoEl.ValueKind != JsonValueKind.Object)
        {
            return TelegramDcEndpoints.Resolve(mainDc);
        }

        var dcIp = dcInfoEl.TryGetProperty("ip_address", out var ipEl) && ipEl.ValueKind == JsonValueKind.String
            ? ipEl.GetString() ?? ""
            : "";
        var dcPort = dcInfoEl.TryGetProperty("port", out var portEl) && portEl.ValueKind == JsonValueKind.Number
            ? portEl.GetInt32()
            : 0;
        return TelegramDcEndpoints.Resolve(mainDc, dcIp, dcPort);
    }

    public static byte[] BuildEncryptedMemorySession(StoredSessionPayload payload)
    {
        if (payload.AuthKey.Length != 256)
        {
            throw new ArgumentException("AuthKey 必须为 256 字节", nameof(payload));
        }

        if (payload.ApiHash.Trim().Length != 32)
        {
            throw new ArgumentException("ApiHash 必须为 32 位十六进制字符", nameof(payload));
        }

        var (dcIp, dcPort) = TelegramDcEndpoints.Resolve(payload.DcId, payload.DcIp, payload.DcPort);
        using var jsonStream = new MemoryStream(1024);
        using (var writer = new Utf8JsonWriter(jsonStream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("ApiId", payload.ApiId);
            if (payload.UserId > 0)
            {
                writer.WriteNumber("UserId", payload.UserId);
            }

            writer.WriteNumber("MainDC", payload.DcId);
            writer.WritePropertyName("DCSessions");
            writer.WriteStartObject();
            writer.WritePropertyName(payload.DcId.ToString(CultureInfo.InvariantCulture));
            writer.WriteStartObject();
            writer.WriteString("AuthKey", Convert.ToBase64String(payload.AuthKey));
            if (payload.UserId > 0)
            {
                writer.WriteNumber("UserId", payload.UserId);
            }

            writer.WritePropertyName("DataCenter");
            writer.WriteStartObject();
            writer.WriteNumber("id", payload.DcId);
            writer.WriteString("ip_address", dcIp);
            writer.WriteNumber("port", dcPort);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var utf8Json = jsonStream.ToArray();
        var plain = new byte[32 + utf8Json.Length];
        SHA256.HashData(utf8Json, plain.AsSpan(0, 32));
        utf8Json.CopyTo(plain.AsSpan(32));

        var iv = new byte[16];
        RandomNumberGenerator.Fill(iv);

        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(payload.ApiHash.Trim());
        var cipher = aes.EncryptCbc(plain, iv, PaddingMode.PKCS7);

        var encrypted = new byte[16 + cipher.Length];
        iv.CopyTo(encrypted, 0);
        cipher.CopyTo(encrypted.AsSpan(16));
        return encrypted;
    }

    private static byte[]? TryDecryptDiskBlock(byte[] data, byte[] keyBytes)
    {
        if (data.Length < 8)
        {
            return null;
        }

        var pos = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4));
        var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        if (pos < 8 || length <= 48 || (long)pos + length > data.Length || ((length - 16) & 15) != 0)
        {
            return null;
        }

        return DecryptBlock(data.AsSpan(pos, 16), data.AsSpan(pos + 16, length - 16), keyBytes);
    }

    private static byte[]? TryDecryptRawBlock(byte[] data, byte[] keyBytes)
    {
        if (data.Length <= 48 || ((data.Length - 16) & 15) != 0)
        {
            return null;
        }

        return DecryptBlock(data.AsSpan(0, 16), data.AsSpan(16), keyBytes);
    }

    private static byte[]? DecryptBlock(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> cipher, byte[] keyBytes)
    {
        try
        {
            using var aes = Aes.Create();
            aes.Key = keyBytes;
            var plain = aes.DecryptCbc(cipher, iv, PaddingMode.PKCS7);
            if (plain.Length <= 32)
            {
                return null;
            }

            Span<byte> actualHash = stackalloc byte[32];
            SHA256.HashData(plain.AsSpan(32), actualHash);
            return actualHash.SequenceEqual(plain.AsSpan(0, 32)) ? plain[32..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
