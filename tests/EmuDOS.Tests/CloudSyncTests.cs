using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmuDOS.Metadata;

namespace EmuDOS.Tests;

/// <summary>Two machines sharing one repository, against a stand-in for the GitHub API.</summary>
public sealed class CloudSyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("emudos-sync").FullName;
    private readonly FakeGitHub _gitHub = new();
    private readonly HttpClient _before = GitHubSyncService.Http;

    public CloudSyncTests() => GitHubSyncService.Http = new HttpClient(_gitHub);

    public void Dispose()
    {
        GitHubSyncService.Http = _before;
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task TheNewestSaveWins_WhicheverMachineSyncsLast()
    {
        Write("a", "saves/disc.pure.zip", "old", hour: 1);
        await Sync("a");
        Write("b", "saves/disc.pure.zip", "newer", hour: 2);
        await Sync("b");

        await Sync("a");

        Assert.Equal("newer", Read("a", "saves/disc.pure.zip"));
        Assert.Equal("newer", _gitHub.Text("saves/Game/disc.pure.zip"));
    }

    [Fact]
    public async Task AnOlderSaveNeverReplacesANewerOneInTheCloud()
    {
        Write("a", "saves/disc.pure.zip", "newer", hour: 2);
        await Sync("a");
        Write("b", "saves/disc.pure.zip", "older", hour: 1);

        await Sync("b");

        Assert.Equal("newer", _gitHub.Text("saves/Game/disc.pure.zip"));
        Assert.Equal("newer", Read("b", "saves/disc.pure.zip"));
    }

    [Fact]
    public async Task SaveStatesReachTheOtherMachine()
    {
        Write("a", "saves/state_1.sav.gz", "state", hour: 1);
        await Sync("a");
        Directory.CreateDirectory(Path.Combine(_root, "b", "Game"));

        await Sync("b");

        Assert.Equal("state", Read("b", "saves/state_1.sav.gz"));
    }

    [Fact]
    public async Task NothingIsUploadedWhenTheSaveTimesCannotBeRead()
    {
        Write("a", "saves/disc.pure.zip", "newer", hour: 2);
        await Sync("a");
        Write("b", "saves/disc.pure.zip", "older", hour: 1);
        _gitHub.FailOn = "manifest.json";

        var result = await Sync("b", expectSuccess: false);

        Assert.False(result.Ok);
        Assert.Equal("newer", _gitHub.Text("saves/Game/disc.pure.zip"));
    }

    private void Write(string machine, string file, string text, int hour)
    {
        var path = Path.Combine(_root, machine, "Game", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, hour, 0, 0, DateTimeKind.Utc));
    }

    private string Read(string machine, string file) => File.ReadAllText(Path.Combine(_root, machine, "Game", file));

    private async Task<CloudSyncResult> Sync(string machine, bool expectSuccess = true)
    {
        var state = Directory.CreateDirectory(Path.Combine(_root, machine + "-state")).FullName;
        var result = await new GitHubSyncService().SyncAsync(
            "token", "user", "repo", Path.Combine(_root, machine), Path.Combine(state, "library.db"));
        if (expectSuccess)
            Assert.Null(result.Error);
        return result;
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new();

        public string? FailOn { get; set; }

        public string Text(string path) => Encoding.UTF8.GetString(_files[path]);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath).Replace("/repos/user/repo", "").TrimStart('/');
            if (FailOn is not null && path.EndsWith(FailOn, StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (path.Length == 0)
                return Json(new { default_branch = "main" });
            if (path.StartsWith("git/trees/", StringComparison.Ordinal))
                return Json(new { tree = _files.Select(f => new { type = "blob", path = f.Key, sha = Sha(f.Value) }) });
            if (path.StartsWith("git/blobs/", StringComparison.Ordinal))
                return Json(new { content = Convert.ToBase64String(_files.Values.First(v => Sha(v) == path[10..])) });

            path = path["contents".Length..].TrimStart('/');
            if (request.Method == HttpMethod.Put)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                _files[path] = Convert.FromBase64String(body.RootElement.GetProperty("content").GetString()!);
                return Json(new { });
            }
            if (_files.TryGetValue(path, out var file))
                return Json(new { content = Convert.ToBase64String(file) });

            var prefix = path.Length == 0 ? "" : path + "/";
            var entries = _files.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(f => (Name: f.Key[prefix.Length..], f.Value))
                .GroupBy(f => f.Name.Split('/')[0])
                .Select(g => new { name = g.Key, type = g.Any(f => f.Name.Contains('/')) ? "dir" : "file", sha = Sha(g.First().Value) })
                .ToList();
            return entries.Count == 0 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(entries);
        }

        private static string Sha(byte[] content) => Convert.ToHexString(SHA1.HashData(content));

        private static HttpResponseMessage Json(object value) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
    }
}
