using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TeleHub.Core.Sessions;

internal sealed record TdataAccountData(
    int Index,
    long UserId,
    int MainDcId,
    byte[] AuthKey,
    string TwoFactorPassword,
    string PhoneDigits);

/// <summary>
/// 纯托管 Telegram Desktop tdata 解密器（TDF$ 校验 + PBKDF2-SHA512 + Old-MTProto AES-256-IGE）：
/// 支持本地目录与 ZipArchive 虚拟读取，支持空密码与本地锁屏密码。
/// </summary>
internal static class TdataSessionReader
{
    private const uint MtpAuthorizationBlockId = 0x4B;

    public static bool TryReadFromLookup(
        Func<string, byte[]?> readRelativeFile,
        string? passcode,
        string? fallbackPhoneDigits,
        out IReadOnlyList<TdataAccountData> accounts,
        out string? error)
    {
        accounts = [];
        var keyDatasRaw = readRelativeFile("key_datas");
        if (keyDatasRaw is null)
        {
            error = "tdata 目录缺少 key_datas";
            return false;
        }

        if (!TryParseTdf(keyDatasRaw, out var payload, out var tdfError))
        {
            error = $"key_datas 校验失败：{tdfError}";
            return false;
        }

        var cursor = 0;
        if (!TryReadQByteArray(payload, ref cursor, out var salt) || salt is not { Length: > 0 }
            || !TryReadQByteArray(payload, ref cursor, out var keyEncrypted) || keyEncrypted is not { Length: > 16 }
            || !TryReadQByteArray(payload, ref cursor, out var infoEncrypted) || infoEncrypted is not { Length: > 16 })
        {
            error = "key_datas 数据段结构无效";
            return false;
        }

        var passcodeKey = DerivePasscodeKey(salt, passcode ?? "");
        if (!TryDecryptLocal(keyEncrypted, passcodeKey, out var localKey) || localKey.Length < 136)
        {
            error = string.IsNullOrEmpty(passcode)
                ? "tdata 密钥解密失败（可能设置了本地锁屏密码）"
                : "tdata 本地密码错误或密钥已损坏";
            return false;
        }

        var indices = new List<int> { 0 };
        if (TryDecryptLocal(infoEncrypted, localKey, out var infoData) && infoData.Length >= 4)
        {
            var parsedIndices = ParseAccountIndices(infoData);
            if (parsedIndices.Count > 0)
            {
                indices = parsedIndices;
            }
        }

        var twoFaText = ReadOptionalTwoFactor(readRelativeFile);
        var phoneDigits = !string.IsNullOrWhiteSpace(fallbackPhoneDigits)
            ? fallbackPhoneDigits
            : "";
        var list = new List<TdataAccountData>();

        foreach (var index in indices)
        {
            var keyBase = ComputeFileKeyHex(index);
            var authRaw = readRelativeFile($"{keyBase}s")
                ?? readRelativeFile($"{keyBase}0")
                ?? readRelativeFile($"{keyBase}1");
            if (authRaw is null)
            {
                continue;
            }

            if (!TryParseMtpAuthorization(authRaw, localKey, out var userId, out var mainDcId, out var authKey, out var authErr))
            {
                error = $"tdata 账号 #{index} ({keyBase}) 解析失败：{authErr}";
                return false;
            }

            list.Add(new TdataAccountData(index, userId, mainDcId, authKey, twoFaText, phoneDigits));
        }

        if (list.Count == 0)
        {
            error = "tdata 未包含可用的授权数据文件";
            return false;
        }

        error = null;
        accounts = list;
        return true;
    }

    internal static string ComputeFileKeyHex(int index)
    {
        var name = index == 0 ? "data" : $"data#{index + 1}";
        Span<byte> nameBytes = stackalloc byte[32];
        var written = Encoding.UTF8.GetBytes(name, nameBytes);
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(nameBytes[..written], hash);

        Span<char> chars = stackalloc char[16];
        const string hex = "0123456789ABCDEF";
        for (var i = 0; i < 8; i++)
        {
            var b = hash[i];
            chars[i * 2] = hex[b & 0x0F];
            chars[(i * 2) + 1] = hex[(b >> 4) & 0x0F];
        }

        return new string(chars);
    }

    internal static bool TryParseTdf(ReadOnlySpan<byte> raw, out ReadOnlySpan<byte> payload, out string? error)
    {
        payload = default;
        if (raw.Length < 24 || raw[0] != (byte)'T' || raw[1] != (byte)'D' || raw[2] != (byte)'F' || raw[3] != (byte)'$')
        {
            error = "文件头不是 TDF$";
            return false;
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        var dataPayload = raw[8..^16];
        var expectedMd5 = raw[^16..];

        var checkLen = dataPayload.Length + 12;
        var checkBuffer = ArrayPool<byte>.Shared.Rent(checkLen);
        try
        {
            dataPayload.CopyTo(checkBuffer);
            BinaryPrimitives.WriteInt32LittleEndian(checkBuffer.AsSpan(dataPayload.Length, 4), dataPayload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(checkBuffer.AsSpan(dataPayload.Length + 4, 4), version);
            checkBuffer[dataPayload.Length + 8] = (byte)'T';
            checkBuffer[dataPayload.Length + 9] = (byte)'D';
            checkBuffer[dataPayload.Length + 10] = (byte)'F';
            checkBuffer[dataPayload.Length + 11] = (byte)'$';

            Span<byte> actualMd5 = stackalloc byte[16];
            MD5.HashData(checkBuffer.AsSpan(0, checkLen), actualMd5);
            if (!actualMd5.SequenceEqual(expectedMd5))
            {
                error = "TDF MD5 完整性校验失败";
                return false;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(checkBuffer);
        }

        error = null;
        payload = dataPayload;
        return true;
    }

    internal static byte[] EncryptLocal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key)
    {
        var totalPlain = 4 + plaintext.Length;
        var pad = (16 - (totalPlain & 15)) & 15;
        var padded = new byte[totalPlain + pad];
        BinaryPrimitives.WriteUInt32LittleEndian(padded.AsSpan(0, 4), (uint)totalPlain);
        plaintext.CopyTo(padded.AsSpan(4));
        if (pad > 0)
        {
            RandomNumberGenerator.Fill(padded.AsSpan(totalPlain));
        }

        Span<byte> msgKeyFull = stackalloc byte[20];
        SHA1.HashData(padded, msgKeyFull);
        var msgKey = msgKeyFull[..16];

        Span<byte> aesKey = stackalloc byte[32];
        Span<byte> aesIv = stackalloc byte[32];
        ComputeOldMtProtoKeyIv(msgKey, key, 8, aesKey, aesIv);

        var cipher = AesIgeCipher.Encrypt(padded, aesKey, aesIv);
        var result = new byte[16 + cipher.Length];
        msgKey.CopyTo(result);
        cipher.CopyTo(result.AsSpan(16));
        return result;
    }

    private static byte[] DerivePasscodeKey(ReadOnlySpan<byte> salt, string passcode)
    {
        var passByteCount = Encoding.UTF8.GetByteCount(passcode);
        var totalLen = salt.Length + passByteCount + salt.Length;
        var hashInput = ArrayPool<byte>.Shared.Rent(totalLen);
        Span<byte> innerHash = stackalloc byte[64];
        try
        {
            salt.CopyTo(hashInput);
            Encoding.UTF8.GetBytes(passcode, hashInput.AsSpan(salt.Length, passByteCount));
            salt.CopyTo(hashInput.AsSpan(salt.Length + passByteCount));
            SHA512.HashData(hashInput.AsSpan(0, totalLen), innerHash);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(hashInput);
        }

        var iterations = string.IsNullOrEmpty(passcode) ? 1 : 100_000;
        return Rfc2898DeriveBytes.Pbkdf2(innerHash, salt, iterations, HashAlgorithmName.SHA512, 256);
    }

    private static bool TryDecryptLocal(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> key, out byte[] decrypted)
    {
        decrypted = [];
        if (encrypted.Length <= 16 || ((encrypted.Length - 16) & 15) != 0 || key.Length < 136)
        {
            return false;
        }

        var msgKey = encrypted[..16];
        var cipher = encrypted[16..];

        Span<byte> aesKey = stackalloc byte[32];
        Span<byte> aesIv = stackalloc byte[32];
        Span<byte> plainHash = stackalloc byte[20];

        ReadOnlySpan<int> offsets = [8, 0];
        foreach (var x in offsets)
        {
            ComputeOldMtProtoKeyIv(msgKey, key, x, aesKey, aesIv);
            var plain = AesIgeCipher.Decrypt(cipher, aesKey, aesIv);
            SHA1.HashData(plain, plainHash);
            if (!plainHash[..16].SequenceEqual(msgKey))
            {
                continue;
            }

            if (plain.Length < 4)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(0, 4));
            if (length < 4 || length > plain.Length)
            {
                return false;
            }

            decrypted = plain[4..length];
            return true;
        }

        return false;
    }

    private static void ComputeOldMtProtoKeyIv(
        ReadOnlySpan<byte> msgKey,
        ReadOnlySpan<byte> key,
        int x,
        Span<byte> aesKey,
        Span<byte> aesIv)
    {
        Span<byte> buf = stackalloc byte[48];
        Span<byte> sha1A = stackalloc byte[20];
        Span<byte> sha1B = stackalloc byte[20];
        Span<byte> sha1C = stackalloc byte[20];
        Span<byte> sha1D = stackalloc byte[20];

        msgKey.CopyTo(buf[..16]);
        key.Slice(x, 32).CopyTo(buf[16..48]);
        SHA1.HashData(buf, sha1A);

        key.Slice(32 + x, 16).CopyTo(buf[..16]);
        msgKey.CopyTo(buf[16..32]);
        key.Slice(48 + x, 16).CopyTo(buf[32..48]);
        SHA1.HashData(buf, sha1B);

        key.Slice(64 + x, 32).CopyTo(buf[..32]);
        msgKey.CopyTo(buf[32..48]);
        SHA1.HashData(buf, sha1C);

        msgKey.CopyTo(buf[..16]);
        key.Slice(96 + x, 32).CopyTo(buf[16..48]);
        SHA1.HashData(buf, sha1D);

        sha1A[..8].CopyTo(aesKey[..8]);
        sha1B.Slice(8, 12).CopyTo(aesKey.Slice(8, 12));
        sha1C.Slice(4, 12).CopyTo(aesKey.Slice(20, 12));

        sha1A.Slice(8, 12).CopyTo(aesIv[..12]);
        sha1B[..8].CopyTo(aesIv.Slice(12, 8));
        sha1C.Slice(16, 4).CopyTo(aesIv.Slice(20, 4));
        sha1D[..8].CopyTo(aesIv.Slice(24, 8));
    }

    private static List<int> ParseAccountIndices(ReadOnlySpan<byte> infoData)
    {
        var indices = new List<int>();
        if (infoData.Length < 4)
        {
            return indices;
        }

        var count = BinaryPrimitives.ReadInt32BigEndian(infoData[..4]);
        if (count is <= 0 or > 64 || 4 + count * 4 > infoData.Length)
        {
            return indices;
        }

        for (var i = 0; i < count; i++)
        {
            var idx = BinaryPrimitives.ReadInt32BigEndian(infoData.Slice(4 + i * 4, 4));
            if (idx >= 0)
            {
                indices.Add(idx);
            }
        }

        return indices;
    }

    private static bool TryParseMtpAuthorization(
        ReadOnlySpan<byte> authRaw,
        ReadOnlySpan<byte> localKey,
        out long userId,
        out int mainDcId,
        out byte[] authKey,
        out string? error)
    {
        userId = 0;
        mainDcId = 0;
        authKey = [];

        if (!TryParseTdf(authRaw, out var payload, out var tdfError))
        {
            error = tdfError;
            return false;
        }

        var cursor = 0;
        if (!TryReadQByteArray(payload, ref cursor, out var authEncrypted) || authEncrypted is not { Length: > 16 })
        {
            error = "授权块 QByteArray 无效";
            return false;
        }

        if (!TryDecryptLocal(authEncrypted, localKey, out var authData) || authData.Length < 8)
        {
            error = "授权块解密失败";
            return false;
        }

        var blockId = BinaryPrimitives.ReadUInt32BigEndian(authData.AsSpan(0, 4));
        if (blockId != MtpAuthorizationBlockId)
        {
            error = $"未知授权块标识 0x{blockId:X}";
            return false;
        }

        var innerCursor = 4;
        if (!TryReadQByteArray(authData, ref innerCursor, out var serialized) || serialized is not { Length: >= 12 })
        {
            error = "MtpAuthorization 序列化体无效";
            return false;
        }

        var span = serialized.AsSpan();
        if (!TryReadAuthorizationHeader(span, out userId, out mainDcId, out var offset, out error))
        {
            return false;
        }

        if (offset + 4 > span.Length)
        {
            error = "缺少密钥计数";
            return false;
        }

        var keyCount = BinaryPrimitives.ReadInt32BigEndian(span.Slice(offset, 4));
        offset += 4;
        if (keyCount is <= 0 or > 32)
        {
            error = $"密钥计数异常 ({keyCount})";
            return false;
        }

        byte[]? fallbackKey = null;
        int fallbackDc = 0;

        for (var i = 0; i < keyCount; i++)
        {
            if (offset + 4 + 256 > span.Length)
            {
                break;
            }

            var keyDcId = BinaryPrimitives.ReadInt32BigEndian(span.Slice(offset, 4));
            offset += 4;
            var keyBytes = span.Slice(offset, 256).ToArray();
            offset += 256;

            if (fallbackKey is null)
            {
                fallbackKey = keyBytes;
                fallbackDc = keyDcId;
            }

            if (keyDcId == mainDcId)
            {
                authKey = keyBytes;
                error = null;
                return true;
            }
        }

        if (fallbackKey is not null && fallbackDc > 0)
        {
            mainDcId = fallbackDc;
            authKey = fallbackKey;
            error = null;
            return true;
        }

        error = "未能找到主 DC 的 256 字节 AuthKey";
        return false;
    }

    private static bool TryReadAuthorizationHeader(
        ReadOnlySpan<byte> span,
        out long userId,
        out int mainDcId,
        out int offset,
        out string? error)
    {
        var u1 = BinaryPrimitives.ReadUInt32BigEndian(span[..4]);
        var u2 = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(4, 4));

        if (u1 == uint.MaxValue && u2 == uint.MaxValue)
        {
            if (span.Length < 24)
            {
                userId = 0;
                mainDcId = 0;
                offset = 0;
                error = "64 位授权头长度不足";
                return false;
            }

            userId = (long)BinaryPrimitives.ReadUInt64BigEndian(span.Slice(8, 8));
            mainDcId = BinaryPrimitives.ReadInt32BigEndian(span.Slice(16, 4));
            offset = 20;
            error = null;
            return true;
        }

        userId = u1;
        mainDcId = unchecked((int)u2);
        offset = 8;
        error = null;
        return true;
    }

    private static string ReadOptionalTwoFactor(Func<string, byte[]?> readRelativeFile)
    {
        var raw = readRelativeFile("../2fa.txt")
            ?? readRelativeFile("../password.txt")
            ?? readRelativeFile("../twofa.txt");
        if (raw is null || raw.Length == 0)
        {
            return "";
        }

        return Encoding.UTF8.GetString(raw).Trim();
    }

    private static bool TryReadQByteArray(ReadOnlySpan<byte> buf, ref int cursor, out byte[]? data)
    {
        data = null;
        if (cursor + 4 > buf.Length)
        {
            return false;
        }

        var len = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(cursor, 4));
        cursor += 4;
        if (len == uint.MaxValue)
        {
            return true;
        }

        if (len > int.MaxValue || cursor + (int)len > buf.Length)
        {
            return false;
        }

        data = buf.Slice(cursor, (int)len).ToArray();
        cursor += (int)len;
        return true;
    }
}
