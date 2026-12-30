using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace EmuDOS.Metadata;

/// <summary>
/// Fetches DOS box art from the ScreenScraper.fr API v2. App-level dev credentials live in
/// the gitignored <see cref="Secrets"/>; the user's own ScreenScraper login is supplied per
/// instance (the API requires a registered account, but dev-cred-only access works at a low
/// quota).
/// </summary>
public sealed class ScreenScraperClient
{
    private const string BaseUrl = "https://www.screenscraper.fr/api2/";
    private const string SoftName = "EmuDOS";
    private const int DosSystemId = 135; // ScreenScraper "PC Dos"

    // Where to look, in order: later DOS games may be listed under Windows (138).
    private static readonly int[] Systems = [DosSystemId, 138];

    private static readonly string[] RegionPreference = ["us", "wor", "world", "eu", "jp"];
    private static readonly string[] BoxTypePreference = ["box-2D", "box-3D"];

    private readonly HttpClient _http;
    private readonly string _user;
    private readonly string _password;
    private const int MaxRemembered = 40;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _searches = new();
    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<JsonNode>>> _lookups = new(StringComparer.OrdinalIgnoreCase);

    public ScreenScraperClient(HttpClient http, string user, string password)
    {
        _http = http;
        _user = user ?? string.Empty;
        _password = password ?? string.Empty;
    }

    /// <summary>
    /// Find the best box-art URL for a DOS game, preferring 2D box art (falling back to 3D). Null if nothing matches.
    /// </summary>
    public async Task<string?> FindBoxArtUrlAsync(string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        var medias = (await ResolveJeuAsync(gameName, cancellationToken))?["medias"]?.AsArray();
        return medias is null ? null : PickBox(medias);
    }

    /// <summary>
    /// Find the best 3D box-render URL for a DOS game (ScreenScraper's <c>box-3D</c> media).
    /// Null if the game has no 3D box. There is no SteamGridDB equivalent, so this is SS-only.
    /// </summary>
    public async Task<string?> FindBox3DUrlAsync(string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        var medias = (await ResolveJeuAsync(gameName, cancellationToken))?["medias"]?.AsArray();
        return medias is null ? null : PickBox3D(medias);
    }

    /// <summary>Every box front, from all regions, of the games a search finds; the likeliest games first.</summary>
    public async Task<IReadOnlyList<CoverChoice>> ListCoversAsync(string text, int limit, CancellationToken cancellationToken = default)
    {
        var games = new List<(string Title, double Score, JsonNode Game)>();
        foreach (var system in Systems)
        {
            foreach (var term in TitleMatcher.SearchTerms(text))
            {
                var results = (await SearchAsync(system, term).WaitAsync(cancellationToken)).ToList();
                foreach (var game in results)
                    if (GameNames(game).OrderByDescending(n => TitleMatcher.Score(text, n)).FirstOrDefault() is { } title)
                        games.Add((title, TitleMatcher.Score(text, title), game));
                if (results.Count > 0)
                    break;
            }
        }

        return games
            .OrderByDescending(g => g.Score)
            .SelectMany(g => (g.Game["medias"]?.AsArray() ?? [])
                .Where(m => AsString(m?["type"]) == "box-2D")
                .Select(m => AsString(m?["url"]))
                .OfType<string>()
                .Select(url => new CoverChoice("ScreenScraper", g.Title, url, url + "&maxwidth=320&maxheight=400")))
            .DistinctBy(c => c.Url)
            .Take(limit)
            .ToList();
    }

    /// <summary>Find the game's manual (PDF) URL, or null if ScreenScraper has none.</summary>
    public async Task<string?> FindManualUrlAsync(string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        var medias = (await ResolveJeuAsync(gameName, cancellationToken))?["medias"]?.AsArray();
        return medias is null ? null : PickManual(medias);
    }

    // Extra media types offered in the Manage window (beyond box art / manual / video).
    private static readonly string[] ExtraTypes = ["wheel", "marquee", "fanart", "ss", "maps"];

    /// <summary>Find the available "extra" media (clear logo, marquee, fanart, screenshot, maps) for a
    /// game — one best URL per type, with its image format. Empty if none matched.</summary>
    public async Task<IReadOnlyList<(string Type, string Url, string Format)>> FindExtrasAsync(
        string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        var medias = (await ResolveJeuAsync(gameName, cancellationToken))?["medias"]?.AsArray();
        if (medias is null)
            return [];

        var result = new List<(string, string, string)>();
        foreach (var type in ExtraTypes)
            if (PickByType(medias, type) is var (url, format) && url is { Length: > 0 })
                result.Add((type, url, string.IsNullOrEmpty(format) ? "png" : format));
        return result;
    }

    // Best (regional) URL + format for a media type.
    private static (string? Url, string? Format) PickByType(JsonArray medias, string type)
    {
        var items = medias.Where(m =>
            string.Equals(m?["type"]?.GetValue<string>(), type, StringComparison.OrdinalIgnoreCase)).ToList();
        if (items.Count == 0)
            return (null, null);

        JsonNode? chosen = null;
        foreach (var region in RegionPreference)
        {
            chosen = items.FirstOrDefault(m =>
                string.Equals(m?["region"]?.GetValue<string>(), region, StringComparison.OrdinalIgnoreCase));
            if (chosen is not null)
                break;
        }
        chosen ??= items[0];
        return (chosen?["url"]?.GetValue<string>(), chosen?["format"]?.GetValue<string>());
    }

    /// <summary>Find a gameplay video-snap URL (prefers the smaller "video-normalized" media, falling
    /// back to "video"), or null if ScreenScraper has none.</summary>
    public async Task<string?> FindVideoUrlAsync(string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        var medias = (await ResolveJeuAsync(gameName, cancellationToken))?["medias"]?.AsArray();
        return medias is null ? null : PickVideo(medias);
    }

    /// <summary>
    /// Fetch descriptive metadata (year, developer, publisher, genre, synopsis) for a DOS game,
    /// reusing the lookup the art path makes. Null if nothing matched.
    /// </summary>
    public async Task<EmuDOS.Core.Model.GameMetadata?> FetchMetadataAsync(
        string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);
        var jeu = await ResolveJeuAsync(gameName, cancellationToken);
        if (jeu is null)
            return null;
        var md = ExtractMetadataFromJeu(jeu);
        // Only expose the canonical Name for an auto-rename when we're confident it's the SAME game
        // (close name + compatible sequel number), so a fuzzy/wrong-sequel match can't rename a title.
        if (md is not null && md.Name is not null && TitleMatcher.Score(gameName, md.Name) < 0.85)
            md = md with { Name = null };
        return md;
    }

    /// <summary>Resolve a lookup term to ScreenScraper's canonical game name (ungated — used by the
    /// manual "Rename from ScreenScraper" action where the user supplies the term). Null if no match.</summary>
    public async Task<string?> ResolveNameAsync(string gameName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);
        var jeu = await ResolveJeuAsync(gameName, cancellationToken);
        return jeu is null ? null : Nz(PickRegional(jeu["noms"]?.AsArray(), "text", ["us", "wor", "world", "eu", "ss"]));
    }

    private static EmuDOS.Core.Model.GameMetadata? ExtractMetadataFromJeu(JsonNode jeu)
    {
        var year = PickRegional(jeu["dates"]?.AsArray(), "text", ["us", "wor", "ss", "eu", "jp"]);
        if (!string.IsNullOrEmpty(year) && year.Length >= 4 && int.TryParse(year[..4], out _))
            year = year[..4];

        var developer = jeu["developpeur"]?["text"]?.GetValue<string>();
        var publisher = jeu["editeur"]?["text"]?.GetValue<string>();

        string? genre = null;
        var genres = jeu["genres"]?.AsArray();
        if (genres is { Count: > 0 })
            genre = PickRegional(genres[0]?["noms"]?.AsArray(), "text", ["en", "us", "wor"], langField: "langue");

        var description = PickRegional(jeu["synopsis"]?.AsArray(), "text", ["en", "us", "wor"], langField: "langue");

        var name = PickRegional(jeu["noms"]?.AsArray(), "text", ["us", "wor", "world", "eu", "ss"]);

        var md = new EmuDOS.Core.Model.GameMetadata
        {
            Name = Nz(name),
            Year = Nz(year),
            Developer = Nz(developer),
            Publisher = Nz(publisher),
            Genre = Nz(genre),
            Description = Nz(description),
        };
        return md.IsEmpty ? null : md;
    }

    // Walk a ScreenScraper regional array, preferring entries whose region/langue matches one of
    // the preferred values; fall back to the first non-empty text.
    private static string? PickRegional(JsonArray? arr, string textField, string[] preferred, string langField = "region")
    {
        if (arr is null || arr.Count == 0)
            return null;
        foreach (var pref in preferred)
            foreach (var entry in arr)
                if (string.Equals(entry?[langField]?.GetValue<string>(), pref, StringComparison.OrdinalIgnoreCase)
                    && entry?[textField]?.GetValue<string>() is { Length: > 0 } text)
                    return text;
        foreach (var entry in arr)
            if (entry?[textField]?.GetValue<string>() is { Length: > 0 } text)
                return text;
        return null;
    }

    private static string? Nz(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// Verify the configured user login (with the dev creds) via <c>ssuserInfos.php</c>.
    /// Returns whether the account is recognised, its <c>maxthreads</c> allowance (the number of
    /// concurrent API requests the account may make — paid tiers get more; free/anonymous = 1), and a
    /// short <c>Detail</c> string for the log. ScreenScraper's API flakes (503 / overload / non-JSON
    /// blips), so transient failures are retried a few times before reporting a real failure — that's
    /// what kept a perfectly good login intermittently showing "failed".
    /// </summary>
    public async Task<(bool Ok, int MaxThreads, string Detail)> ValidateLoginAsync(CancellationToken cancellationToken = default)
    {
        const int attempts = 3;
        string detail = "no response";
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync($"{BaseUrl}ssuserInfos.php?{Auth()}", cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    // 401/403 = real credential rejection (don't retry); others (429/503/5xx) are transient.
                    detail = $"HTTP {(int)response.StatusCode} {Snippet(body)}";
                    if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized
                                            or System.Net.HttpStatusCode.Forbidden)
                        return (false, 1, detail);
                }
                else if (TryParseUser(body, out var maxThreads))
                {
                    return (true, maxThreads, attempt == 1 ? "ok" : $"ok (after {attempt} tries)");
                }
                else
                {
                    // 200 but no ssuser node — usually a server-busy / non-JSON page; transient.
                    detail = $"unrecognised response {Snippet(body)}";
                }
            }
            catch (Exception ex)
            {
                detail = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (attempt < attempts)
                await Task.Delay(700 * attempt, cancellationToken); // brief backoff before retrying
        }
        return (false, 1, $"failed after {attempts} tries — {detail}");
    }

    private static bool TryParseUser(string body, out int maxThreads)
    {
        maxThreads = 1;
        try
        {
            var ssuser = JsonNode.Parse(body)?["response"]?["ssuser"] ?? JsonNode.Parse(body)?["ssuser"];
            if (ssuser is null)
                return false;
            // ScreenScraper returns maxthreads as a string; be tolerant of a numeric node too.
            if (ssuser["maxthreads"] is { } node && int.TryParse(node.ToString(), out var parsed) && parsed > 0)
                maxThreads = parsed;
            return true;
        }
        catch
        {
            return false; // not JSON (an HTML/plain-text error page) — transient
        }
    }

    // First line of a response body, trimmed, for the log (ScreenScraper error pages are short text).
    private static string Snippet(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;
        var line = body.Trim().Split('\n', 2)[0].Trim();
        return line.Length > 120 ? "— " + line[..120] : "— " + line;
    }

    /// <summary>Download an image URL to bytes, or null on failure.</summary>
    public async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        using var response = await _http.GetAsync(url, cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadAsByteArrayAsync(cancellationToken)
            : null;
    }

    // Resolve a game to its ScreenScraper "jeu" node, shared by every art/metadata/snap/manual lookup.
    private async Task<JsonNode?> ResolveJeuAsync(string gameName, CancellationToken ct) =>
        (await FindGamesAsync(gameName, ct)).FirstOrDefault();

    // The search results that are this game, best first; remembered, since the cover, the details and
    // the video of a game are asked for one after the other.
    private async Task<IReadOnlyList<JsonNode>> FindGamesAsync(string gameName, CancellationToken ct)
    {
        if (_lookups.Count > MaxRemembered)
            _lookups.Clear();
        var lookup = _lookups.GetOrAdd(gameName, name => SearchGamesAsync(name));
        try
        {
            return await lookup.WaitAsync(ct);
        }
        catch when (lookup.IsFaulted)
        {
            _lookups.TryRemove(gameName, out _); // the service was unreachable: ask again next time
            throw;
        }
    }

    private async Task<IReadOnlyList<JsonNode>> SearchGamesAsync(string gameName)
    {
        var found = new Dictionary<string, (JsonNode Game, double Score)>();
        var seen = new Dictionary<string, JsonNode>();
        foreach (var system in Systems)
        {
            foreach (var term in TitleMatcher.SearchTerms(gameName))
            {
                foreach (var game in await SearchAsync(system, term))
                    if (game["id"]?.ToString() is { Length: > 0 } id && seen.TryAdd(id, game))
                    {
                        var score = GameNames(game).Select(n => TitleMatcher.Score(gameName, n)).DefaultIfEmpty(0).Max();
                        if (score >= TitleMatcher.Accept)
                            found[id] = (game.DeepClone(), score); // a copy, so the rest of the answer can go
                    }

                // The first game of a series may be listed without its number, but so may a spin-off. A
                // spin-off came out after a numbered sequel; the first game did not.
                if (TitleMatcher.EntryNumberOf(gameName) == 1)
                    foreach (var (id, match) in found.ToList())
                        if (IsSpinOff(match.Game, seen.Values))
                            found.Remove(id);

                if (found.Values.Any(f => f.Score >= 0.9 && HasBox(f.Game)))
                    return Rank(found.Values);
            }
        }
        return Rank(found.Values);
    }

    private static bool IsSpinOff(JsonNode game, IEnumerable<JsonNode> others)
    {
        var names = GameNames(game).ToList();
        return names.All(n => TitleMatcher.EntryNumberOf(n) is null)
            && others.Any(o => string.CompareOrdinal(ReleaseDate(o), ReleaseDate(game)) < 0
                && GameNames(o).Any(n => TitleMatcher.EntryNumberOf(n) > 1 && names.Any(m => TitleMatcher.SameSeries(n, m))));
    }

    private static string ReleaseDate(JsonNode game) =>
        PickRegional(game["dates"]?.AsArray(), "text", ["us", "wor", "eu"]) ?? "9999";

    // Best score first. Among about equally good ones: with a box, the DOS release, then the original
    // before its remakes.
    private static List<JsonNode> Rank(IEnumerable<(JsonNode Game, double Score)> found)
    {
        var all = found.ToList();
        var best = all.Select(f => f.Score).DefaultIfEmpty(0).Max();
        return all
            .OrderByDescending(f => f.Score >= best - 0.1)
            .ThenByDescending(f => HasBox(f.Game))
            .ThenByDescending(f => f.Score >= best - 0.03)
            .ThenByDescending(f => f.Game["systeme"]?["id"]?.ToString() == DosSystemId.ToString())
            .ThenBy(f => ReleaseDate(f.Game), StringComparer.Ordinal)
            .Select(f => f.Game)
            .ToList();
    }

    private static bool HasBox(JsonNode game) =>
        game["medias"]?.AsArray() is { } medias && PickBox(medias) is not null;

    private async Task<IEnumerable<JsonNode>> SearchAsync(int system, string term)
    {
        // Every game of a series asks for the same search, so the answer is shared. The text is kept, not
        // the parsed nodes: those are not safe to read from several lookups at once.
        if (_searches.Count > MaxRemembered)
            _searches.Clear();
        var key = $"{system}|{term.ToLowerInvariant()}";
        var search = _searches.GetOrAdd(key, _ => new Lazy<Task<string>>(() => DownloadSearchAsync(system, term)));
        string body;
        try
        {
            body = await search.Value;
        }
        catch
        {
            _searches.TryRemove(key, out _);
            throw;
        }

        try
        {
            return JsonNode.Parse(body)?["response"]?["jeux"]?.AsArray().OfType<JsonNode>().ToList() ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return []; // malformed response: the next term may do better
        }
    }

    private async Task<string> DownloadSearchAsync(int system, string term)
    {
        try
        {
            using var response = await _http.GetAsync($"{BaseUrl}jeuRecherche.php?{Auth()}&systemeid={system}&recherche={Esc(term)}");
            if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
                return "{}"; // nothing by that name
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
        catch (TaskCanceledException ex)
        {
            throw new HttpRequestException("ScreenScraper took too long to answer.", ex);
        }
    }

    // All textual names a jeuRecherche result carries (regional names array + a flat "nom").
    private static IEnumerable<string> GameNames(JsonNode jeu)
    {
        if (AsString(jeu["nom"]) is { } flat)
            yield return flat;
        if (jeu["noms"]?.AsArray() is { } noms)
            foreach (var item in noms)
            {
                if (AsString(item) is { } direct)
                    yield return direct;
                else if (item is JsonObject obj)
                    foreach (var kv in obj)
                        if ((kv.Key == "text" || kv.Key.StartsWith("nom", StringComparison.Ordinal))
                            && AsString(kv.Value) is { } t)
                            yield return t;
            }
    }

    private static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static string? PickBox(JsonArray medias) =>
        BoxTypePreference.Select(type => PickBoxOfType(medias, type)).FirstOrDefault(url => url is not null);

    private static string? PickBox3D(JsonArray medias) => PickBoxOfType(medias, "box-3D");

    // The front of the box in the preferred region. The type must match exactly: "box-2D-side" and
    // "box-2D-back" are the spine and the back.
    private static string? PickBoxOfType(JsonArray medias, string boxType) => PickByType(medias, boxType).Url;

    // Prefer "video-normalized" (smaller, consistent), fall back to "video". Snaps carry no region.
    private static string? PickVideo(JsonArray medias)
    {
        foreach (var wanted in new[] { "video-normalized", "video" })
        {
            var match = medias.FirstOrDefault(m =>
                string.Equals(m?["type"]?.GetValue<string>(), wanted, StringComparison.OrdinalIgnoreCase));
            if (match?["url"]?.GetValue<string>() is { Length: > 0 } url)
                return url;
        }
        return null;
    }

    private static string? PickManual(JsonArray medias)
    {
        var manuals = medias
            .Where(m => string.Equals(m?["type"]?.GetValue<string>(), "manuel", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (manuals.Count == 0)
            return null;

        foreach (var region in RegionPreference)
        {
            var match = manuals.FirstOrDefault(m =>
                string.Equals(m?["region"]?.GetValue<string>(), region, StringComparison.OrdinalIgnoreCase));
            if (match?["url"]?.GetValue<string>() is { Length: > 0 } regionalUrl)
                return regionalUrl;
        }

        return manuals[0]?["url"]?.GetValue<string>();
    }

    private string Auth() =>
        $"devid={Esc(Secrets.ScreenScraperDevId)}&devpassword={Esc(Secrets.ScreenScraperDevPass)}"
        + $"&softname={Esc(SoftName)}&output=json"
        + $"&ssid={Esc(_user)}&sspassword={Esc(_password)}";

    private static string Esc(string value) => Uri.EscapeDataString(value);
}
