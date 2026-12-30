using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace EmuDOS.Metadata;

/// <summary>
/// Minimal SteamGridDB API client — a fallback art source for games ScreenScraper doesn't
/// have. Uses 600×900 "grids", which are portrait box-art-shaped, matching the shelf.
/// </summary>
public sealed class SteamGridDbClient(HttpClient http, string apiKey)
{
    // Games released later are mostly remakes that share a name with a DOS game: taken only when nothing
    // else fits and the title is exactly the same.
    private const long Year2001 = 978_307_200; // seconds since 1970

    private const string BaseUrl = "https://www.steamgriddb.com/api/v2/";

    /// <summary>True if the API key is accepted by SteamGridDB.</summary>
    public async Task<bool> ValidateKeyAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return false;

        try
        {
            using var response = await Get($"search/autocomplete/doom", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Find a portrait box-art URL for a game by name, or null.</summary>
    public async Task<string?> FindBoxArtUrlAsync(string gameName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(gameName))
            return null;

        try
        {
            var gameId = await SearchGameIdAsync(gameName, cancellationToken);
            if (gameId is null)
                return null;

            using var response = await Get(
                $"grids/game/{gameId}?dimensions=600x900&types=static", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["data"]?.AsArray();
            return data?.FirstOrDefault()?["url"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The covers of the games that fit a search best.</summary>
    public async Task<IReadOnlyList<CoverChoice>> ListCoversAsync(string text, int limit, CancellationToken cancellationToken = default)
    {
        const int games = 3;
        using var found = await Get($"search/autocomplete/{Uri.EscapeDataString(text)}", cancellationToken);
        found.EnsureSuccessStatusCode();
        var best = (JsonNode.Parse(await found.Content.ReadAsStringAsync(cancellationToken))?["data"]?.AsArray() ?? [])
            .Select(game => (Id: game?["id"]?.GetValue<int>(), Name: game?["name"]?.GetValue<string>() ?? "", Modern: IsModern(game)))
            .Where(game => game.Id is not null)
            .OrderByDescending(game => TitleMatcher.Score(text, game.Name) >= TitleMatcher.Accept)
            .ThenBy(game => game.Modern)
            .ThenByDescending(game => TitleMatcher.Score(text, game.Name))
            .Take(games);

        var covers = new List<CoverChoice>();
        foreach (var (id, name, _) in best)
        {
            using var response = await Get($"grids/game/{id}?dimensions=600x900&types=static", cancellationToken);
            if (!response.IsSuccessStatusCode)
                continue;
            foreach (var grid in JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["data"]?.AsArray() ?? [])
                if (grid?["url"]?.GetValue<string>() is { Length: > 0 } url)
                    covers.Add(new CoverChoice("SteamGridDB", name, url, grid["thumb"]?.GetValue<string>() ?? url));
        }
        return covers.Take(limit).ToList();
    }

    public async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadAsByteArrayAsync(cancellationToken)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<int?> SearchGameIdAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await Get($"search/autocomplete/{Uri.EscapeDataString(name)}", cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["data"]?.AsArray();
        return data?
            .Select(game => (Id: game?["id"]?.GetValue<int>(), Score: TitleMatcher.Score(name, game?["name"]?.GetValue<string>() ?? ""),
                Modern: IsModern(game)))
            .Where(game => game.Score >= (game.Modern ? 0.99 : TitleMatcher.Accept))
            .OrderBy(game => game.Modern)
            .ThenByDescending(game => game.Score)
            .Select(game => game.Id)
            .FirstOrDefault();
    }

    private static bool IsModern(JsonNode? game) =>
        game?["release_date"] is JsonValue date && date.TryGetValue<long>(out var seconds) && seconds >= Year2001;

    private Task<HttpResponseMessage> Get(string path, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return http.SendAsync(request, cancellationToken);
    }
}
