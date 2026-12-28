namespace TeleHub.Core.Proxies;

public static class CountryDialCatalog
{
    private static readonly Dictionary<string, string[]> CountryDialPrefixes = new(StringComparer.Ordinal)
    {
        ["US"] = ["1"],
        ["CA"] = ["1"],
        ["PR"] = ["1787", "1939"],
        ["DO"] = ["1809", "1829", "1849"],
        ["JM"] = ["1876", "1658"],
        ["TT"] = ["1868"],
        ["BB"] = ["1246"],
        ["BS"] = ["1242"],
        ["RU"] = ["7"],
        ["KZ"] = ["7"],
        ["EG"] = ["20"],
        ["ZA"] = ["27"],
        ["GR"] = ["30"],
        ["NL"] = ["31"],
        ["BE"] = ["32"],
        ["FR"] = ["33"],
        ["ES"] = ["34"],
        ["HU"] = ["36"],
        ["IT"] = ["39"],
        ["RO"] = ["40"],
        ["CH"] = ["41"],
        ["AT"] = ["43"],
        ["GB"] = ["44"],
        ["DK"] = ["45"],
        ["SE"] = ["46"],
        ["NO"] = ["47"],
        ["PL"] = ["48"],
        ["DE"] = ["49"],
        ["PE"] = ["51"],
        ["MX"] = ["52"],
        ["CU"] = ["53"],
        ["AR"] = ["54"],
        ["BR"] = ["55"],
        ["CL"] = ["56"],
        ["CO"] = ["57"],
        ["VE"] = ["58"],
        ["MY"] = ["60"],
        ["AU"] = ["61"],
        ["ID"] = ["62"],
        ["PH"] = ["63"],
        ["NZ"] = ["64"],
        ["SG"] = ["65"],
        ["TH"] = ["66"],
        ["JP"] = ["81"],
        ["KR"] = ["82"],
        ["VN"] = ["84"],
        ["CN"] = ["86"],
        ["TR"] = ["90"],
        ["IN"] = ["91"],
        ["PK"] = ["92"],
        ["AF"] = ["93"],
        ["LK"] = ["94"],
        ["MM"] = ["95"],
        ["IR"] = ["98"],
        ["MA"] = ["212"],
        ["DZ"] = ["213"],
        ["TN"] = ["216"],
        ["LY"] = ["218"],
        ["GM"] = ["220"],
        ["SN"] = ["221"],
        ["CI"] = ["225"],
        ["GH"] = ["233"],
        ["NG"] = ["234"],
        ["CM"] = ["237"],
        ["AO"] = ["244"],
        ["ET"] = ["251"],
        ["KE"] = ["254"],
        ["TZ"] = ["255"],
        ["UG"] = ["256"],
        ["MZ"] = ["258"],
        ["ZM"] = ["260"],
        ["ZW"] = ["263"],
        ["PT"] = ["351"],
        ["LU"] = ["352"],
        ["IE"] = ["353"],
        ["IS"] = ["354"],
        ["AL"] = ["355"],
        ["MT"] = ["356"],
        ["CY"] = ["357"],
        ["FI"] = ["358"],
        ["BG"] = ["359"],
        ["LT"] = ["370"],
        ["LV"] = ["371"],
        ["EE"] = ["372"],
        ["MD"] = ["373"],
        ["AM"] = ["374"],
        ["BY"] = ["375"],
        ["UA"] = ["380"],
        ["RS"] = ["381"],
        ["ME"] = ["382"],
        ["HR"] = ["385"],
        ["SI"] = ["386"],
        ["BA"] = ["387"],
        ["MK"] = ["389"],
        ["CZ"] = ["420"],
        ["SK"] = ["421"],
        ["BZ"] = ["501"],
        ["GT"] = ["502"],
        ["SV"] = ["503"],
        ["HN"] = ["504"],
        ["NI"] = ["505"],
        ["CR"] = ["506"],
        ["PA"] = ["507"],
        ["HT"] = ["509"],
        ["BO"] = ["591"],
        ["GY"] = ["592"],
        ["EC"] = ["593"],
        ["PY"] = ["595"],
        ["SR"] = ["597"],
        ["UY"] = ["598"],
        ["TL"] = ["670"],
        ["BN"] = ["673"],
        ["PG"] = ["675"],
        ["FJ"] = ["679"],
        ["HK"] = ["852"],
        ["MO"] = ["853"],
        ["KH"] = ["855"],
        ["LA"] = ["856"],
        ["BD"] = ["880"],
        ["TW"] = ["886"],
        ["MV"] = ["960"],
        ["LB"] = ["961"],
        ["JO"] = ["962"],
        ["SY"] = ["963"],
        ["IQ"] = ["964"],
        ["KW"] = ["965"],
        ["SA"] = ["966"],
        ["YE"] = ["967"],
        ["OM"] = ["968"],
        ["PS"] = ["970"],
        ["AE"] = ["971"],
        ["IL"] = ["972"],
        ["BH"] = ["973"],
        ["QA"] = ["974"],
        ["BT"] = ["975"],
        ["MN"] = ["976"],
        ["NP"] = ["977"],
        ["TJ"] = ["992"],
        ["TM"] = ["993"],
        ["AZ"] = ["994"],
        ["GE"] = ["995"],
        ["KG"] = ["996"],
        ["UZ"] = ["998"],
    };

    public static bool IsTwoLetterAsciiUpper(string? code) =>
        code is { Length: 2 } && char.IsAsciiLetterUpper(code[0]) && char.IsAsciiLetterUpper(code[1]);

    public static string ResolveTargetCountry(string? configuredCountryCode, string? accountCountryCode)
    {
        var configured = (configuredCountryCode ?? "").Trim().ToUpperInvariant();
        var account = (accountCountryCode ?? "").Trim().ToUpperInvariant();

        if (string.Equals(configured, "AUTO", StringComparison.Ordinal))
        {
            if (!IsTwoLetterAsciiUpper(account))
            {
                throw new InvalidOperationException("账号未识别归属国家代码，无法在 AUTO 模式下匹配达可云代理国家");
            }

            return account;
        }

        if (!IsTwoLetterAsciiUpper(configured))
        {
            throw new InvalidOperationException("达可云代理国家代码须为 AUTO 或两位大写国家代码");
        }

        if (IsTwoLetterAsciiUpper(account) && !string.Equals(account, configured, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"账号归属国家 {account} 与达可云手动指定国家 {configured} 不一致，已拦截");
        }

        return configured;
    }

    public static bool TryValidatePhoneMatchesCountry(string? phoneNumber, string proxyCountryCode, out string errorMessage)
    {
        if (!IsTwoLetterAsciiUpper(proxyCountryCode))
        {
            errorMessage = $"达可云代理国家代码无效：{proxyCountryCode}";
            return false;
        }

        var digits = NormalizePhoneDigits(phoneNumber);
        if (digits.Length < 7)
        {
            errorMessage = "账号手机号格式无效，无法核验国际区号";
            return false;
        }

        if (CountryDialPrefixes.TryGetValue(proxyCountryCode, out var expectedPrefixes))
        {
            foreach (var prefix in expectedPrefixes)
            {
                if (digits.StartsWith(prefix, StringComparison.Ordinal))
                {
                    errorMessage = "";
                    return true;
                }
            }

            var expectedDisplay = string.Join(" / ", expectedPrefixes.Select(p => "+" + p));
            errorMessage = $"账号手机号 +{digits} 与达可云代理国家 {proxyCountryCode}（期望区号 {expectedDisplay}）不匹配，已拦截";
            return false;
        }

        foreach (var (otherCountry, prefixes) in CountryDialPrefixes)
        {
            if (string.Equals(otherCountry, proxyCountryCode, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var prefix in prefixes)
            {
                if (prefix is "1" or "7")
                {
                    continue;
                }

                if (digits.StartsWith(prefix, StringComparison.Ordinal))
                {
                    errorMessage = $"账号手机号 +{digits} 命中 {otherCountry} 区号（+{prefix}），与达可云代理国家 {proxyCountryCode} 不匹配，已拦截";
                    return false;
                }
            }
        }

        errorMessage = "";
        return true;
    }

    public static bool TryInferCountryFromPhone(string? phoneNumber, out string countryCode)
    {
        var digits = NormalizePhoneDigits(phoneNumber);
        if (digits.Length < 7)
        {
            countryCode = "";
            return false;
        }

        var bestCountry = "";
        var bestPrefixLen = 0;
        foreach (var (country, prefixes) in CountryDialPrefixes)
        {
            if (country is "CA" or "KZ")
            {
                continue;
            }

            foreach (var prefix in prefixes)
            {
                if (prefix.Length > bestPrefixLen && digits.StartsWith(prefix, StringComparison.Ordinal))
                {
                    bestPrefixLen = prefix.Length;
                    bestCountry = country;
                }
            }
        }

        if (bestPrefixLen == 1 && bestCountry == "RU" && digits.Length >= 2 && digits[1] is '6' or '7')
        {
            countryCode = "KZ";
            return true;
        }

        if (bestPrefixLen > 0)
        {
            countryCode = bestCountry;
            return true;
        }

        countryCode = "";
        return false;
    }

    private static string NormalizePhoneDigits(string? phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            return "";
        }

        var span = phoneNumber.AsSpan().Trim();
        if (span.Length > 0 && span[0] == '+')
        {
            span = span[1..];
        }

        for (var i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiDigit(span[i]))
            {
                return "";
            }
        }

        return span.ToString();
    }
}
