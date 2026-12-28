using System.IO.Compression;
using System.Security.Cryptography;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;

namespace TeleHub.Core.Sessions;

public sealed record UploadedSessionFile(string FileName, byte[] Content);

public sealed record ParsedImportCandidate(
    string FileName,
    string Name,
    string PhoneDigits,
    string CountryCode,
    string? TwoFactorPassword,
    byte[] RawSessionBytes,
    StoredSessionPayload SessionPayload,
    byte[]? RawJsonBytes = null);

public sealed record SessionImportParseResult(
    IReadOnlyList<ParsedImportCandidate> Candidates,
    IReadOnlyList<ImportFailureItem> Failures);

public static class SessionArchiveImporter
{
    private const long MaxZipTotalUncompressedBytes = 128L * 1024 * 1024;
    private const long MaxSingleEntryBytes = 32L * 1024 * 1024;

    public static SessionImportParseResult ParseUploadedFiles(
        IReadOnlyList<UploadedSessionFile> files,
        int? defaultApiId,
        string? defaultApiHash,
        string? defaultTwoFa)
    {
        var candidates = new List<ParsedImportCandidate>();
        var failures = new List<ImportFailureItem>();
        var jsonByPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var jsonByDir = new Dictionary<string, List<(string Path, byte[] Content)>>(StringComparer.OrdinalIgnoreCase);
        var jsonByStem = new Dictionary<string, List<byte[]>>(StringComparer.OrdinalIgnoreCase);
        var sessionFiles = new List<UploadedSessionFile>();
        var sessionCountByDir = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var normalized = file.FileName.Replace('\\', '/').TrimStart('/');
            if (IsIgnoredSystemFile(normalized))
            {
                continue;
            }

            var ext = Path.GetExtension(normalized);
            if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                jsonByPath[normalized] = file.Content;
                var dir = GetDirectoryKey(normalized);
                if (!jsonByDir.TryGetValue(dir, out var dirList))
                {
                    dirList = [];
                    jsonByDir[dir] = dirList;
                }

                dirList.Add((normalized, file.Content));

                var stem = Path.GetFileNameWithoutExtension(normalized);
                if (!string.IsNullOrWhiteSpace(stem))
                {
                    if (!jsonByStem.TryGetValue(stem, out var stemList))
                    {
                        stemList = [];
                        jsonByStem[stem] = stemList;
                    }

                    stemList.Add(file.Content);
                }

                continue;
            }

            if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
            {
                ParseZipArchive(file, defaultApiId, defaultApiHash, defaultTwoFa, candidates, failures);
                continue;
            }

            if (string.Equals(ext, ".session", StringComparison.OrdinalIgnoreCase))
            {
                sessionFiles.Add(new UploadedSessionFile(normalized, file.Content));
                var dir = GetDirectoryKey(normalized);
                sessionCountByDir[dir] = sessionCountByDir.GetValueOrDefault(dir) + 1;
                continue;
            }

            failures.Add(new ImportFailureItem(file.FileName, "不支持的文件格式，请上传 .session、同名 .json 或 .zip 压缩包"));
        }

        foreach (var sessionFile in sessionFiles)
        {
            var expectedJsonPath = Path.ChangeExtension(sessionFile.FileName, ".json");
            var stem = Path.GetFileNameWithoutExtension(sessionFile.FileName);
            var dir = GetDirectoryKey(sessionFile.FileName);

            byte[]? jsonBytes = null;
            if (!jsonByPath.TryGetValue(expectedJsonPath, out jsonBytes))
            {
                if (!string.IsNullOrEmpty(dir)
                    && sessionCountByDir.GetValueOrDefault(dir) == 1
                    && jsonByDir.TryGetValue(dir, out var dirJsons)
                    && dirJsons.Count == 1)
                {
                    jsonBytes = dirJsons[0].Content;
                }
                else if (jsonByStem.TryGetValue(stem, out var stemMatches) && stemMatches.Count == 1)
                {
                    jsonBytes = stemMatches[0];
                }
            }

            ParseSingleSession(
                Path.GetFileName(sessionFile.FileName),
                stem,
                sessionFile.Content,
                jsonBytes,
                defaultApiId,
                defaultApiHash,
                defaultTwoFa,
                candidates,
                failures);
        }

        return new SessionImportParseResult(candidates, failures);
    }

    private static void ParseZipArchive(
        UploadedSessionFile zipFile,
        int? defaultApiId,
        string? defaultApiHash,
        string? defaultTwoFa,
        List<ParsedImportCandidate> candidates,
        List<ImportFailureItem> failures)
    {
        try
        {
            using var ms = new MemoryStream(zipFile.Content, writable: false);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            var entryMap = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var normalizedPath = NormalizeZipPath(entry.FullName);
                if (normalizedPath is null)
                {
                    failures.Add(new ImportFailureItem(zipFile.FileName, $"压缩包包含非法路径：{entry.FullName}"));
                    return;
                }

                if (IsIgnoredSystemFile(normalizedPath))
                {
                    continue;
                }

                if (entry.Length > MaxSingleEntryBytes)
                {
                    failures.Add(new ImportFailureItem(entry.FullName, "压缩包内单个文件超过 32 MB 限制"));
                    continue;
                }

                totalBytes += entry.Length;
                if (totalBytes > MaxZipTotalUncompressedBytes)
                {
                    failures.Add(new ImportFailureItem(zipFile.FileName, "压缩包解压总大小超过 128 MB 限制"));
                    return;
                }

                using var entryStream = entry.Open();
                using var buffer = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
                entryStream.CopyTo(buffer);
                entryMap[normalizedPath] = buffer.ToArray();
            }

            var handledTdataDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in entryMap.Keys)
            {
                if (!string.Equals(Path.GetFileName(path), "key_datas", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var tdataDir = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                if (!handledTdataDirs.Add(tdataDir))
                {
                    continue;
                }

                ParseZipTdata(zipFile.FileName, tdataDir, entryMap, defaultApiId, defaultApiHash, defaultTwoFa, candidates, failures);
            }

            foreach (var (path, bytes) in entryMap)
            {
                if (!path.EndsWith(".session", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var jsonPath = Path.ChangeExtension(path, ".json");
                entryMap.TryGetValue(jsonPath, out var jsonBytes);
                var fileName = Path.GetFileName(path);
                var stem = Path.GetFileNameWithoutExtension(fileName);
                ParseSingleSession(
                    fileName,
                    stem,
                    bytes,
                    jsonBytes,
                    defaultApiId,
                    defaultApiHash,
                    defaultTwoFa,
                    candidates,
                    failures);
            }
        }
        catch (InvalidDataException)
        {
            failures.Add(new ImportFailureItem(zipFile.FileName, "无效的 .zip 压缩包"));
        }
    }

    private static void ParseZipTdata(
        string zipName,
        string tdataDir,
        Dictionary<string, byte[]> entryMap,
        int? defaultApiId,
        string? defaultApiHash,
        string? defaultTwoFa,
        List<ParsedImportCandidate> candidates,
        List<ImportFailureItem> failures)
    {
        byte[]? ReadRelative(string relative)
        {
            var combined = string.IsNullOrEmpty(tdataDir) ? relative : $"{tdataDir}/{relative}";
            var normalized = NormalizeRelativePath(combined);
            return normalized is not null && entryMap.TryGetValue(normalized, out var data) ? data : null;
        }

        var parentName = Path.GetFileName(Path.GetDirectoryName(tdataDir) ?? "");
        var fallbackDigits = AccountMetadataJsonParser.NormalizePhoneDigits(parentName);
        if (string.IsNullOrEmpty(fallbackDigits))
        {
            fallbackDigits = AccountMetadataJsonParser.NormalizePhoneDigits(Path.GetFileNameWithoutExtension(zipName));
        }

        if (!TdataSessionReader.TryReadFromLookup(ReadRelative, passcode: null, fallbackDigits, out var tdataAccounts, out var error))
        {
            failures.Add(new ImportFailureItem($"{zipName} ({tdataDir})", error ?? "tdata 解析失败（仅支持无锁屏密码版本）"));
            return;
        }

        var (apiId, apiHash) = ResolveApiCredentials(null, defaultApiId, defaultApiHash);
        if (apiId <= 0 || apiHash.Length != 32)
        {
            failures.Add(new ImportFailureItem($"{zipName} ({tdataDir})", "未配置有效的默认 Telegram API ID / Hash"));
            return;
        }

        foreach (var item in tdataAccounts)
        {
            var phone = item.PhoneDigits;
            if (phone.Length < 7)
            {
                failures.Add(new ImportFailureItem($"{zipName} #{item.Index}", "tdata 缺少手机号信息，请将文件夹或压缩包命名为手机号"));
                continue;
            }

            var country = CountryDialCatalog.TryInferCountryFromPhone(phone, out var inferred) ? inferred : "US";
            var twoFa = !string.IsNullOrWhiteSpace(item.TwoFactorPassword) ? item.TwoFactorPassword : NullIfEmpty(defaultTwoFa);
            var (dcIp, dcPort) = TelegramDcEndpoints.Resolve(item.MainDcId);
            var payload = new StoredSessionPayload(
                apiId,
                apiHash,
                item.UserId,
                item.MainDcId,
                dcIp,
                dcPort,
                item.AuthKey,
                Convert.ToHexString(SHA1.HashData(item.AuthKey)),
                AccountDeviceProfile.ForApiId(apiId));
            var rawBytes = WTelegramSessionCodec.BuildEncryptedMemorySession(payload);
            candidates.Add(new ParsedImportCandidate(
                $"{zipName}#{item.Index}",
                $"TG {phone[^4..]}",
                phone,
                country,
                twoFa,
                rawBytes,
                payload));
        }
    }

    private static void ParseSingleSession(
        string fileName,
        string stem,
        byte[] sessionBytes,
        byte[]? jsonBytes,
        int? defaultApiId,
        string? defaultApiHash,
        string? defaultTwoFa,
        List<ParsedImportCandidate> candidates,
        List<ImportFailureItem> failures)
    {
        ParsedAccountMetadata? meta = null;
        if (jsonBytes is not null)
        {
            AccountMetadataJsonParser.TryParse(jsonBytes, out meta);
        }

        var (apiId, apiHash) = ResolveApiCredentials(meta, defaultApiId, defaultApiHash);
        if (apiId <= 0 || apiHash.Length != 32)
        {
            failures.Add(new ImportFailureItem(fileName, "缺少有效的 API ID/Hash（请附带同名 .json 或在「设置」中配置默认凭据）"));
            return;
        }

        var phone = !string.IsNullOrWhiteSpace(meta?.PhoneDigits)
            ? meta.PhoneDigits
            : AccountMetadataJsonParser.NormalizePhoneDigits(stem);
        if (phone.Length < 7)
        {
            failures.Add(new ImportFailureItem(fileName, "无法从 .json 或文件名识别有效国际手机号"));
            return;
        }

        var country = meta?.ExplicitCountryCode is { Length: 2 } explicitCode
            ? explicitCode
            : CountryDialCatalog.TryInferCountryFromPhone(phone, out var inferred)
                ? inferred
                : "US";

        var twoFa = !string.IsNullOrWhiteSpace(meta?.TwoFactorPassword)
            ? meta.TwoFactorPassword
            : NullIfEmpty(defaultTwoFa);
        var displayName = !string.IsNullOrWhiteSpace(meta?.DisplayName)
            ? meta.DisplayName
            : $"TG {phone[^4..]}";
        var profile = meta?.DeviceProfile ?? AccountDeviceProfile.ForApiId(apiId);

        if (ManagedSqliteSessionReader.LooksLikeSqlite(sessionBytes))
        {
            if (!ManagedSqliteSessionReader.TryRead(sessionBytes, out var telethon, out var readError) || telethon is null)
            {
                failures.Add(new ImportFailureItem(fileName, readError ?? "Telethon .session 解析失败"));
                return;
            }

            var (dcIp, dcPort) = TelegramDcEndpoints.Resolve(telethon.DcId, telethon.ServerAddress, telethon.Port);
            var payload = new StoredSessionPayload(
                apiId,
                apiHash,
                meta?.UserId > 0 ? meta.UserId : telethon.EntitySelfUserId,
                telethon.DcId,
                dcIp,
                dcPort,
                telethon.AuthKey,
                Convert.ToHexString(SHA1.HashData(telethon.AuthKey)),
                profile);

            candidates.Add(new ParsedImportCandidate(fileName, displayName, phone, country, twoFa, sessionBytes, payload, jsonBytes));
            return;
        }

        if (WTelegramSessionCodec.TryDecrypt(sessionBytes, apiHash, out var wt) && wt is not null)
        {
            var payload = new StoredSessionPayload(
                wt.ApiId > 0 ? wt.ApiId : apiId,
                apiHash,
                wt.UserId > 0 ? wt.UserId : (meta?.UserId ?? 0),
                wt.MainDcId,
                wt.DcIp,
                wt.DcPort,
                wt.AuthKey,
                Convert.ToHexString(SHA1.HashData(wt.AuthKey)),
                profile);

            candidates.Add(new ParsedImportCandidate(fileName, displayName, phone, country, twoFa, sessionBytes, payload, jsonBytes));
            return;
        }

        failures.Add(new ImportFailureItem(fileName, "无法识别的 .session 格式（仅支持 Telethon SQLite 或 WTelegram 会话）"));
    }

    private static (int ApiId, string ApiHash) ResolveApiCredentials(
        ParsedAccountMetadata? meta,
        int? defaultApiId,
        string? defaultApiHash)
    {
        var apiId = meta?.ApiId > 0
            ? meta.ApiId
            : (defaultApiId is > 0 ? defaultApiId.Value : TelegramDcEndpoints.DefaultDesktopApiId);

        var apiHash = !string.IsNullOrWhiteSpace(meta?.ApiHash)
            ? meta.ApiHash.Trim()
            : !string.IsNullOrWhiteSpace(defaultApiHash)
                ? defaultApiHash.Trim()
                : TelegramDcEndpoints.TryGetKnownApiHash(apiId, out var knownHash)
                    ? knownHash
                    : TelegramDcEndpoints.DefaultDesktopApiHash;

        return (apiId, apiHash);
    }

    private static string? NormalizeZipPath(string fullName)
    {
        var normalized = fullName.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        return normalized;
    }

    private static string? NormalizeRelativePath(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count == 0)
                {
                    return null;
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(part);
        }

        return string.Join('/', stack);
    }

    private static bool IsIgnoredSystemFile(string normalizedPath)
    {
        var name = Path.GetFileName(normalizedPath);
        if (string.IsNullOrEmpty(name))
        {
            return true;
        }

        return normalizedPath.Contains("__MACOSX/", StringComparison.OrdinalIgnoreCase)
            || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("._", StringComparison.Ordinal);
    }

    private static string GetDirectoryKey(string normalizedPath) =>
        Path.GetDirectoryName(normalizedPath)?.Replace('\\', '/').Trim('/') ?? "";

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
