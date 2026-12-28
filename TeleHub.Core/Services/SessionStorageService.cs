namespace TeleHub.Core.Services;

public sealed class SessionStorageService
{
    public string SessionsDirectory { get; }

    public SessionStorageService(string sessionsDirectory)
    {
        SessionsDirectory = Path.GetFullPath(sessionsDirectory);
        Directory.CreateDirectory(SessionsDirectory);
    }

    public string GetSessionFilePath(long accountId) =>
        Path.Combine(SessionsDirectory, $"{accountId}.session");

    public string GetJsonFilePath(long accountId) =>
        Path.Combine(SessionsDirectory, $"{accountId}.json");

    public string SaveAccountFiles(long accountId, byte[] sessionBytes, byte[]? rawJsonBytes)
    {
        var sessionPath = SaveSessionBytes(accountId, sessionBytes);
        if (rawJsonBytes is { Length: > 0 })
        {
            var jsonPath = GetJsonFilePath(accountId);
            var tempJsonPath = jsonPath + ".tmp";
            File.WriteAllBytes(tempJsonPath, rawJsonBytes);
            File.Move(tempJsonPath, jsonPath, overwrite: true);
        }

        return sessionPath;
    }

    public string SaveSessionBytes(long accountId, byte[] bytes)
    {
        var path = GetSessionFilePath(accountId);
        var tempPath = path + ".tmp";
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, path, overwrite: true);
        return path;
    }

    public void DeleteSessionFile(string? sessionPath, long accountId)
    {
        var path = !string.IsNullOrWhiteSpace(sessionPath) ? sessionPath : GetSessionFilePath(accountId);
        DeleteIfExists(path);
        DeleteIfExists(GetJsonFilePath(accountId));
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 忽略清理阶段的 IO 异常
        }
    }
}
