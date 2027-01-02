using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using RichEmu.App;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class TexturePackFinderTests : IDisposable
{
    private const string Texture = "946426627c1292a1-00001100.png";
    private readonly TempFolder _folder = new();
    private readonly GitHub _hub = new();
    private readonly Game _game = new() { Id = "ps2-slus21050", System = SystemId.Ps2, Path = "", Title = "Sample Racer" };
    private AppPaths Paths => new(Path.Combine(_folder.Path, "home"));
    private string Folder => TexturePacks.FolderFor(_game, Paths)!;
    private TexturePackFinder Finder => field ??= new(Paths, _hub, TimeSpan.Zero);
    public void Dispose() { Finder.Dispose(); _folder.Dispose(); }

    /// <summary>Answers like GitHub, with the repositories that a test puts there.</summary>
    private sealed class GitHub : HttpMessageHandler
    {
        public readonly List<string> Asked = [];
        public readonly Dictionary<string, object> Pages = [];
        public readonly Dictionary<string, byte[]> Files = [];
        private readonly List<object> _numbered = [], _titled = [];
        public Func<HttpResponseMessage>? Instead;

        public void Add(string name, string[] files, bool numbered = true, string description = "HD texture pack", byte[]? zip = null)
        {
            (numbered ? _numbered : _titled).Add(new { full_name = name, owner = new { login = name.Split('/')[0] }, html_url = "https://github.com/" + name, default_branch = "main", description, name = name.Split('/')[1], topics = Array.Empty<string>() });
            Pages[$"/repos/{name}/git/trees/main"] = new { tree = files.Select(f => new { path = f, type = "blob", size = 10 }) };
            if (zip is not null || files.Length > 0) Files[$"/repos/{name}/zipball/main"] = zip ?? Zip([.. files.Select(f => "repo-main/" + f)]);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string path = request.RequestUri!.AbsolutePath, query = Uri.UnescapeDataString(request.RequestUri.Query);
            Asked.Add(path + query);
            if (Instead is not null) return Task.FromResult(Instead());
            HttpContent? content = path == "/search/repositories" ? Json(new { items = query.Contains("readme") ? query.Contains("\"SLUS-21050\"") ? _numbered : [] : _titled })
                : Pages.TryGetValue(path, out var page) ? Json(page) : Files.TryGetValue(path, out var file) ? new ByteArrayContent(file) : null;
            return Task.FromResult(new HttpResponseMessage(content is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content ?? new StringContent("") });
        }

        private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    }

    private static byte[] Zip(params string[] names)
    {
        var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, true))
            foreach (string name in names) using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("picture");
        return content.ToArray();
    }

    private Task<PackSearch> Get(long largest = long.MaxValue) => Finder.GetAsync(_game, largest, 0, null, default);

    [Fact]
    public async Task Installs_the_pack_that_names_the_games_number()
    {
        _hub.Add("someone/list-of-games", ["games.json"], description: "All games"); // mentions the number, but is no pack
        _hub.Add("artist/racer-hd", [$"SLUS-21050/replacements/{Texture}", "readme.md", "run.exe"]);
        Assert.True(Finder.ShouldLook(_game));
        Assert.Equal(PackSearch.Added, await Get());
        Assert.Equal(["replacements/" + Texture], Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/')));
        Assert.Equal(("https://github.com/artist/racer-hd", "artist"), (Finder.Source(_game)!.Page, Finder.Source(_game)!.Author));
        Assert.False(Finder.ShouldLook(_game));
        Assert.Empty(Directory.GetFiles(Paths.Cache));
    }

    [Fact]
    public async Task Takes_the_release_when_the_textures_are_not_in_the_open()
    {
        _hub.Add("artist/racer-hd", ["readme.md"]);
        object Asset(string name, int size) => new { name, size, browser_download_url = $"https://github.com/artist/racer-hd/releases/download/v1/{name}" };
        _hub.Pages["/repos/artist/racer-hd/releases/latest"] = new { assets = new[] { Asset("setup.exe", 900), Asset("extras.zip", 800), Asset("SLUS-21050.zip", 100) } };
        _hub.Files["/artist/racer-hd/releases/download/v1/SLUS-21050.zip"] = Zip($"replacements/{Texture}");
        Assert.Equal(PackSearch.Added, await Get());
        Assert.True(TexturePacks.Has(Folder));
    }

    [Fact]
    public async Task Leaves_packs_of_other_games_and_remembers_that_there_is_none()
    {
        _hub.Add("artist/other", [$"SLES-50000/replacements/{Texture}"]);
        _hub.Add("artist/sample-racer-2", [Texture], numbered: false, description: "Sample Racer 2 texture pack");
        _hub.Add("artist/app", ["icon.png", "logo.png"]);
        Assert.Equal(PackSearch.None, await Get());
        Assert.False(Directory.Exists(Folder));
        Assert.DoesNotContain(_hub.Asked, a => a.Contains("zipball"));
        Assert.False(Finder.ShouldLook(_game));
        Finder.Forget(_game);
        Assert.True(Finder.ShouldLook(_game));
    }

    [Fact]
    public async Task Finds_a_pack_by_the_games_title()
    {
        _hub.Add("artist/racer", [Texture], numbered: false, description: "HD textures: Sample Racer (PCSX2)");
        Assert.Equal(PackSearch.Added, await Get());
    }

    [Fact]
    public async Task Leaves_nothing_behind_when_a_pack_is_too_large_or_damaged()
    {
        _hub.Add("artist/racer-hd", [Texture]);
        Assert.Equal(PackSearch.TooLarge, await Get(largest: 20));
        _hub.Files["/repos/artist/racer-hd/zipball/main"] = "no zip"u8.ToArray();
        Assert.Equal(PackSearch.None, await Get());
        Assert.False(Directory.Exists(Folder));
        Assert.Empty(Directory.GetFiles(Paths.Cache));
    }

    [Fact]
    public async Task Waits_when_GitHub_says_so_and_says_when_there_is_no_connection()
    {
        _hub.Instead = () => { var busy = new HttpResponseMessage(HttpStatusCode.Forbidden); busy.Headers.Add("x-ratelimit-reset", DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds().ToString()); return busy; };
        Assert.Equal(PackSearch.Busy, await Get());
        Assert.InRange(Finder.Free, DateTime.UtcNow.AddMinutes(2), DateTime.UtcNow.AddMinutes(4));
        _hub.Instead = () => throw new HttpRequestException("offline");
        Assert.Equal(PackSearch.Offline, await Get());
        Assert.True(Finder.ShouldLook(_game)); // neither means that there is no pack
    }

    [Theory]
    [InlineData("luigis mansion", " luigis mansion 720p hd texture pack", true)]
    [InlineData("kingdom hearts", " kingdom hearts ii hd texture pack", false)]
    [InlineData("kingdom hearts ii", " kingdom hearts ii hd texture pack", true)]
    [InlineData("ico", " lexicon texture tools", false)]
    public void Compares_titles(string title, string words, bool same) => Assert.Equal(same, TexturePackFinder.SameTitle(title, words));
}
