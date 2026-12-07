using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FarmPhantom;

internal sealed record SteamOwnedGamesResult(IReadOnlyList<SteamGame> Games);

internal sealed partial class SteamOwnedGameClient
{
    private static readonly HttpClient HttpClient = CreateClient();

    [GeneratedRegex(
        "<div\\b(?=[^>]*\\bclass\\s*=\\s*[\"'][^\"']*(?:gameListRow|gameslistitems_)[^\"']*[\"'])[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GameRowPattern();

    [GeneratedRegex("\\bdata-(?:ds-)?appid\\s*=\\s*[\"'](?<id>[0-9]+)[\"']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppIdAttributePattern();

    [GeneratedRegex("\\bid\\s*=\\s*[\"']game_(?<id>[0-9]+)[\"']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppIdElementPattern();

    [GeneratedRegex(
        "<[^>]+\\bclass\\s*=\\s*[\"'][^\"']*(?:gameListRowItemName|GameName)[^\"']*[\"'][^>]*>(?<name>[\\s\\S]*?)</[^>]+>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GameNamePattern();

    [GeneratedRegex("<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagPattern();

    [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FarmPhantom/1.0");
        return client;
    }

    public async Task<SteamOwnedGamesResult> GetOwnedGamesAsync(
        MarketSession session,
        CancellationToken cancellationToken)
    {
        var ownedAppIds = await GetOwnedAppIdsAsync(session, cancellationToken);
        if (ownedAppIds.Count == 0)
        {
            return new SteamOwnedGamesResult([]);
        }

        IReadOnlyDictionary<uint, string> names;
        try
        {
            names = await GetCommunityGameNamesAsync(session, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or OperationCanceledException)
        {
            names = new Dictionary<uint, string>();
        }

        var games = ownedAppIds
            .Select(appId => new SteamGame(
                appId,
                names.TryGetValue(appId, out var name) ? name : $"Steam App {appId}"))
            .ToArray();
        return new SteamOwnedGamesResult(games);
    }

    private static async Task<IReadOnlyList<uint>> GetOwnedAppIdsAsync(
        MarketSession session,
        CancellationToken cancellationToken)
    {
        var uri = new Uri("https://store.steampowered.com/dynamicstore/userdata/");
        var response = await GetPageAsync(uri, session, cancellationToken);
        using var document = JsonDocument.Parse(response);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("rgOwnedApps", out var apps)
            || apps.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Steam hesabının sahip olduğu oyun listesi alınamadı. Oturum çerezlerini yenileyip tekrar dene.");
        }

        return apps.EnumerateArray()
            .Select(ParseAppId)
            .Where(appId => appId > 0)
            .Distinct()
            .ToArray();
    }

    private static uint ParseAppId(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var numericId))
        {
            return numericId;
        }

        return value.ValueKind == JsonValueKind.String
            && uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var stringId)
                ? stringId
                : 0;
    }

    private static async Task<IReadOnlyDictionary<uint, string>> GetCommunityGameNamesAsync(
        MarketSession session,
        CancellationToken cancellationToken)
    {
        var url = $"https://steamcommunity.com/profiles/{session.SteamId}/games/?tab=all&sort=name&l=english";
        var html = await GetPageAsync(new Uri(url), session, cancellationToken);
        var games = ParseGames(html);
        if (games.Count == 0)
        {
            var xmlUrl = $"https://steamcommunity.com/profiles/{session.SteamId}/games/?tab=all&xml=1";
            games = ParseGames(await GetPageAsync(new Uri(xmlUrl), session, cancellationToken));
        }

        return games.ToDictionary(game => game.AppId, game => game.Name);
    }

    private static async Task<string> GetPageAsync(
        Uri initialUri,
        MarketSession session,
        CancellationToken cancellationToken)
    {
        var uri = initialUri;
        for (var hop = 0; hop < 5; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation(
                "Cookie",
                $"sessionid={session.SessionId}; steamLoginSecure={session.SteamLoginSecure}");

            var response = await HttpClient.SendAsync(request, cancellationToken);
            var statusCode = (int)response.StatusCode;
            if (statusCode is not (301 or 302 or 303 or 307 or 308))
            {
                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        throw new HttpRequestException("Steam oyun kütüphanesi isteklerini sınırladı. Biraz bekleyip tekrar dene.");
                    }

                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        throw new InvalidDataException("Steam oturumunu kabul etmedi. Oturum çerezlerini yenileyip tekrar dene.");
                    }

                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync(cancellationToken);
                }
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
            {
                throw new InvalidDataException($"Steam boş bir yönlendirme döndürdü (HTTP {statusCode}).");
            }

            var nextUri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (!IsSteamHost(nextUri.Host))
            {
                throw new InvalidDataException($"Steam beklenmeyen bir adrese yönlendirdi ({nextUri.Host}).");
            }

            if (nextUri.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Steam seni giriş sayfasına yönlendirdi; oturum çerezlerini yenile.");
            }

            uri = nextUri;
        }

        throw new InvalidDataException("Steam çok fazla yönlendirme yaptı.");
    }

    private static bool IsSteamHost(string host) =>
        host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".steamcommunity.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("steampowered.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<SteamGame> ParseGames(string html)
    {
        var embedded = ParseEmbeddedGames(html);
        if (embedded.Count > 0)
        {
            return SortGames(embedded);
        }

        var rows = ParseGameRows(html);
        if (rows.Count > 0)
        {
            return SortGames(rows.Values);
        }

        try
        {
            return SortGames(ParseXmlGames(html));
        }
        catch (XmlException)
        {
            return [];
        }
    }

    private static IReadOnlyList<SteamGame> ParseEmbeddedGames(string html)
    {
        var marker = html.IndexOf("g_rgGames", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return [];
        }

        var arrayStart = html.IndexOf('[', marker + "g_rgGames".Length);
        if (arrayStart < 0)
        {
            return [];
        }

        var arrayEnd = FindJsonArrayEnd(html, arrayStart);
        if (arrayEnd < 0)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(html.AsMemory(arrayStart, arrayEnd - arrayStart + 1));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var games = new Dictionary<uint, SteamGame>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !TryReadAppId(item, "appid", out var appId)
                    || !item.TryGetProperty("name", out var nameElement)
                    || nameElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = nameElement.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    games[appId] = new SteamGame(appId, name);
                }
            }

            return games.Values.ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static int FindJsonArrayEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (character == '\\')
                {
                    escaped = true;
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
            }
            else if (character == '[')
            {
                depth++;
            }
            else if (character == ']' && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool TryReadAppId(JsonElement element, string propertyName, out uint appId)
    {
        appId = 0;
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return false;
        }

        return (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out appId)
                || value.ValueKind == JsonValueKind.String
                && uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out appId))
            && appId != 0;
    }

    private static Dictionary<uint, SteamGame> ParseGameRows(string html)
    {
        var games = new Dictionary<uint, SteamGame>();
        var rows = GameRowPattern().Matches(html);
        for (var index = 0; index < rows.Count; index++)
        {
            var start = rows[index];
            var end = index + 1 < rows.Count ? rows[index + 1].Index : html.Length;
            var appIdMatch = AppIdAttributePattern().Match(start.Value);
            if (!appIdMatch.Success)
            {
                appIdMatch = AppIdElementPattern().Match(start.Value);
            }

            if (!appIdMatch.Success
                || !uint.TryParse(appIdMatch.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var appId)
                || appId == 0)
            {
                continue;
            }

            var row = html[start.Index..end];
            var nameMatch = GameNamePattern().Match(row);
            if (!nameMatch.Success)
            {
                continue;
            }

            var name = NormalizeHtmlText(nameMatch.Groups["name"].Value);
            if (name.Length > 0)
            {
                games[appId] = new SteamGame(appId, name);
            }
        }

        return games;
    }

    private static IReadOnlyList<SteamGame> ParseXmlGames(string html)
    {
        var document = XDocument.Parse(html);
        return document
            .Descendants()
            .Where(element => element.Name.LocalName.Equals("game", StringComparison.OrdinalIgnoreCase))
            .Select(element =>
            {
                var appIdText = element.Elements().FirstOrDefault(child =>
                    child.Name.LocalName.Equals("appID", StringComparison.OrdinalIgnoreCase))?.Value;
                var name = element.Elements().FirstOrDefault(child =>
                    child.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value;
                return uint.TryParse(appIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var appId)
                    && appId > 0
                    && !string.IsNullOrWhiteSpace(name)
                    ? new SteamGame(appId, WebUtility.HtmlDecode(name.Trim()))
                    : null;
            })
            .OfType<SteamGame>()
            .DistinctBy(game => game.AppId)
            .ToArray();
    }

    private static string NormalizeHtmlText(string html) =>
        WhitespacePattern().Replace(WebUtility.HtmlDecode(HtmlTagPattern().Replace(html, " ")), " ").Trim();

    private static IReadOnlyList<SteamGame> SortGames(IEnumerable<SteamGame> games) =>
        games.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(game => game.AppId)
            .ToArray();
}
