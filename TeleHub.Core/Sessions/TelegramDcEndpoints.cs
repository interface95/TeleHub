namespace TeleHub.Core.Sessions;

public static class TelegramDcEndpoints
{
    public const int DefaultDesktopApiId = 2040;
    public const string DefaultDesktopApiHash = "b18441a1ff607e10a989891a5462e627";

    private static readonly IReadOnlyDictionary<int, string> DefaultDcIps = new Dictionary<int, string>
    {
        [1] = "149.154.175.53",
        [2] = "149.154.167.51",
        [3] = "149.154.175.100",
        [4] = "149.154.167.91",
        [5] = "91.108.56.130",
    };

    private static readonly IReadOnlyDictionary<int, (int ApiId, string ApiHash)> KnownOfficialApis =
        new Dictionary<int, (int, string)>
        {
            [4] = (4, "014b35b6184100b085b0d0572f9b5103"),
            [6] = (6, "eb06d4abfb49dc3eeb1aeb98ae0f581e"),
            [2040] = (2040, DefaultDesktopApiHash),
            [8] = (8, "7245de8e747a0d6fbe11f7cc14fcc0bb"),
            [2496] = (2496, "8da85b0d5bfe62527e5b244c209159c3"),
            [21724] = (21724, "3e0cb5efcd52300aec5994fdf55bdc10"),
        };

    public static (string Ip, int Port) Resolve(int dcId, string? explicitIp = null, int explicitPort = 0)
    {
        var ip = !string.IsNullOrWhiteSpace(explicitIp)
            ? explicitIp.Trim()
            : DefaultDcIps.TryGetValue(dcId, out var knownIp)
                ? knownIp
                : "149.154.167.51";
        var port = explicitPort is > 0 and <= 65535 ? explicitPort : 443;
        return (ip, port);
    }

    public static bool TryGetKnownApiHash(int apiId, out string apiHash)
    {
        if (KnownOfficialApis.TryGetValue(apiId, out var entry))
        {
            apiHash = entry.ApiHash;
            return true;
        }

        apiHash = "";
        return false;
    }
}
