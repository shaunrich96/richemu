using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RichEmu.App;
using RichEmu.Core.Storage;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.App;

public class UpdateTests
{
    private static readonly byte[] Setup = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];

    private sealed class GitHub(string? answer, byte[] setup) : HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith("https://api.github.com/repositories/1520631409/releases/", url);
            if (answer is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (url.EndsWith("/latest")) return Task.FromResult(new HttpResponseMessage { Content = new StringContent(answer) });
            Assert.EndsWith("/assets/42", url);
            Assert.Equal("application/octet-stream", request.Headers.Accept.Single().MediaType);
            Downloads++;
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(setup) });
        }
    }

    private static string Answer(string tag = "v0.1.30", string? file = null, string? digest = null, bool draft = false, bool prerelease = false, long? size = null) => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease,
        assets = new object[]
        {
            new { id = 41, name = "notes.txt", size = 1L, digest = (string?)null },
            new { id = 42, name = file ?? $"RichEMU-Setup-{tag[1..]}.exe", size = size ?? Setup.Length, digest = digest ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Setup)) },
        },
    });

    [Fact]
    public async Task New_version_is_downloaded_once_and_installed_once()
    {
        using var home = new TempFolder();
        var paths = new AppPaths(home.Path);
        var github = new GitHub(Answer(), Setup);
        using var updates = new Updates(paths, "0.1.9", github);
        Assert.Null(updates.ReadyVersion);
        Assert.Equal(UpdateResult.Ready, await updates.CheckAsync(default));
        Assert.Equal(UpdateResult.Ready, await updates.CheckAsync(default));
        Assert.Equal(1, github.Downloads);
        Assert.Equal("0.1.30", updates.ReadyVersion);

        ProcessStartInfo? started = null;
        bool Start(ProcessStartInfo info) { started = info; return true; }
        Assert.True(updates.Install(asked: false, Start));
        Assert.Equal(Setup, File.ReadAllBytes(started!.FileName));
        Assert.Contains("/NOCLOSEAPPLICATIONS", started.ArgumentList);
        // It didn't take: the library opens normally, and only the person can try this version again.
        started = null;
        Assert.False(updates.Install(asked: false, Start));
        Assert.Null(started);
        Assert.True(updates.Install(asked: true, Start));

        using var after = new Updates(paths, "0.1.30", github);
        Assert.Null(after.ReadyVersion);
        Assert.False(Directory.Exists(paths.Updates));
        Assert.Equal(UpdateResult.UpToDate, await after.CheckAsync(default));
    }

    [Fact]
    public async Task Download_that_does_not_match_is_thrown_away()
    {
        using var home = new TempFolder();
        var paths = new AppPaths(home.Path);
        byte[] changed = [.. Setup];
        changed[1000] ^= 1;
        foreach (byte[] wrong in new[] { changed, Setup[..1000], [.. Setup, 0] })
        {
            using var updates = new Updates(paths, "0.1.9", new GitHub(Answer(), wrong));
            Assert.Equal(UpdateResult.Failed, await updates.CheckAsync(default));
            Assert.Null(updates.ReadyVersion);
            Assert.Empty(Directory.GetFiles(paths.Updates));
        }
    }

    [Fact]
    public async Task Setup_changed_on_disk_is_never_started()
    {
        using var home = new TempFolder();
        var paths = new AppPaths(home.Path);
        using var updates = new Updates(paths, "0.1.9", new GitHub(Answer(), Setup));
        await updates.CheckAsync(default);
        File.WriteAllText(Directory.GetFiles(paths.Updates, "*.exe").Single(), "something else");
        Assert.False(updates.Install(asked: true, _ => throw new InvalidOperationException("started")));
        Assert.Null(updates.ReadyVersion);
    }

    public static TheoryData<string?, UpdateResult> Answers => new()
    {
        { null, UpdateResult.NothingPublished },
        { Answer("v0.1.9"), UpdateResult.UpToDate },
        { Answer("v0.1.8"), UpdateResult.UpToDate },
        { Answer(draft: true), UpdateResult.Failed },
        { Answer(prerelease: true), UpdateResult.Failed },
        { Answer("v..\\evil"), UpdateResult.Failed },
        { Answer(file: "Other-Setup-0.1.30.exe"), UpdateResult.Failed },
        { Answer(digest: "md5:abc"), UpdateResult.Failed },
        { Answer(size: 0), UpdateResult.Failed },
        { "{}", UpdateResult.Failed },
        { "<html>", UpdateResult.Failed },
    };

    [Theory, MemberData(nameof(Answers))]
    public async Task Nothing_is_downloaded_for(string? answer, UpdateResult expected)
    {
        using var home = new TempFolder();
        var github = new GitHub(answer, Setup);
        using var updates = new Updates(new AppPaths(home.Path), "0.1.9", github);
        Assert.Equal(expected, await updates.CheckAsync(default));
        Assert.Equal(0, github.Downloads);
    }
}
