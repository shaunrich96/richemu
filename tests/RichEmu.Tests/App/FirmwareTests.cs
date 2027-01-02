using System.Net;
using System.Security.Cryptography;
using RichEmu.App;
using RichEmu.Core;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.App;

public class FirmwareTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly List<string> _asked = [];
    private static readonly byte[] Ps3 = File(0), Vita = File(1);

    public void Dispose() => _folder.Dispose();

    private static byte[] File(byte mark)
    {
        var content = new byte[3 << 20];
        new Random(mark).NextBytes(content);
        "SCEUF\0\0"u8.CopyTo(content);
        content[7] = mark;
        return content;
    }

    /// <summary>Stands in for Sony. A page that is null can't be reached.</summary>
    private sealed class Sony(List<string> asked, string? page, byte[]? file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            asked.Add(request.RequestUri!.ToString());
            if (request.RequestUri.Host == "www.playstation.com") return Task.FromResult(page is null ? new(HttpStatusCode.BadGateway) : new HttpResponseMessage { Content = new StringContent(page) });
            return file is null ? throw new HttpRequestException("no connection") : Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(file) });
        }
    }

    private static string PageFor(byte[] file) =>
        $"<a href=\"http://dus01.ps3.update.playstation.net/update/ps3/image/us/2027_0101_{Convert.ToHexStringLower(MD5.HashData(file))}/PS3UPDAT.PUP\">Download</a>";

    private Firmware From(string? page, byte[]? file) => new(_folder.Path, new Sony(_asked, page, file));

    [Fact]
    public async Task Fetches_the_newest_file_that_Sonys_page_links_to()
    {
        using var firmware = From(PageFor(Ps3), Ps3);
        Assert.True(firmware.Needed(SystemId.Ps3));
        Assert.Equal(FirmwareResult.Ready, await firmware.DownloadAsync(SystemId.Ps3, null, default));
        Assert.Contains("2027_0101", _asked[1]);
        Assert.False(firmware.Needed(SystemId.Ps3));
        Assert.True(firmware.Needed(SystemId.Vita)); // its file has the same ending
        Assert.Equal(["PS3UPDAT.PUP"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Keeps_only_the_right_file()
    {
        using (var altered = From(PageFor(Ps3), [.. Ps3[..^1], 0])) Assert.Equal(FirmwareResult.Failed, await altered.DownloadAsync(SystemId.Ps3, null, default));
        using (var other = From(PageFor(Vita), Vita)) Assert.Equal(FirmwareResult.Failed, await other.DownloadAsync(SystemId.Ps3, null, default));
        using (var offline = From(PageFor(Ps3), null)) Assert.Equal(FirmwareResult.Offline, await offline.DownloadAsync(SystemId.Ps3, null, default));
        Assert.Empty(Directory.GetFiles(_folder.Path));
    }

    [Theory, InlineData(SystemId.Ps3, "2026_0318"), InlineData(SystemId.Vita, "2022_0209")]
    public async Task Uses_the_link_it_knows_when_the_page_is_gone(SystemId system, string expected)
    {
        using var firmware = From(null, Ps3);
        Assert.Equal(FirmwareResult.Failed, await firmware.DownloadAsync(system, null, default)); // our file is not Sony's
        Assert.Contains(expected, _asked[1]);
    }

    [Fact]
    public async Task Vita_games_start_without_the_fonts()
    {
        string page = PageFor(Vita).Replace("ps3", "psv").Replace("PS3UPDAT", "PSVUPDAT");
        using var firmware = From(page, Vita);
        Assert.Equal(FirmwareResult.Ready, await firmware.DownloadAsync(SystemId.Vita, null, default)); // the fonts get the wrong file here
        Assert.EndsWith("PSP2UPDAT.PUP", _asked[2]);
        Assert.Equal(["PSVUPDAT.PUP"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));
        System.IO.File.Move(Path.Combine(_folder.Path, "PSVUPDAT.PUP"), Path.Combine(_folder.Path, "PSP2UPDAT.PUP"));
        Assert.True(firmware.Needed(SystemId.Vita)); // the fonts alone are not enough
    }

    [Fact]
    public void Other_consoles_and_peoples_own_copies_need_nothing()
    {
        using var firmware = From(null, null);
        Assert.False(firmware.Needed(SystemId.GameCube));
        Directory.CreateDirectory(Path.Combine(_folder.Path, "ps3"));
        System.IO.File.WriteAllBytes(Path.Combine(_folder.Path, "ps3", "my copy.pup"), Ps3);
        Assert.False(firmware.Needed(SystemId.Ps3));
    }

    /// <summary>Stands in for GitHub, with one release of OpenPS2BIOS.</summary>
    private sealed class GitHub(byte[] file, string digest, string name = "OpenPS2BIOS-0.9.bin") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            if (request.RequestUri.Host != "api.github.com") return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(file) });
            Assert.NotEmpty(request.Headers.UserAgent);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent($$"""
                {"assets":[{"name":"{{name}}.sha256","digest":"sha256:00","browser_download_url":"https://github.com/x/sum"},
                {"name":"{{name}}","digest":"sha256:{{digest}}","browser_download_url":"https://github.com/x/{{name}}"}]}
                """) });
        }
    }

    [Fact]
    public async Task Downloads_the_free_PlayStation_2_bios()
    {
        byte[] bios = Library.BiosFilesTests.Ps2("0200XC20270101");
        using var firmware = new Firmware(_folder.Path, new GitHub(bios, Convert.ToHexString(SHA256.HashData(bios))));
        Assert.True(firmware.Needed(SystemId.Ps2));
        Assert.Equal(FirmwareResult.Ready, await firmware.DownloadAsync(SystemId.Ps2, null, default));
        Assert.False(firmware.Needed(SystemId.Ps2));
        Assert.True(RichEmu.Library.BiosFiles.Installed(_folder.Path).Single().IsReplacement);
        Assert.Single(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task Keeps_no_PlayStation_2_file_that_isnt_right()
    {
        byte[] bios = Library.BiosFilesTests.Ps2("0200XC20270101"), other = new byte[4 << 20];
        string Sum(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
        foreach (var server in new[] { new GitHub(bios, Sum(other)), new GitHub(other, Sum(other)), new GitHub(bios, Sum(bios), "Another.bin") })
        {
            using var firmware = new Firmware(_folder.Path, server);
            Assert.Equal(FirmwareResult.Failed, await firmware.DownloadAsync(SystemId.Ps2, null, default));
        }
        Assert.Empty(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task Xbox_files_are_needed_but_never_downloaded()
    {
        using var firmware = From(null, null);
        Assert.True(firmware.Needed(SystemId.Xbox));
        Assert.False(Firmware.CanDownload(SystemId.Xbox));
        Assert.Equal(FirmwareResult.Failed, await firmware.DownloadAsync(SystemId.Xbox, null, default));
        Assert.Empty(_asked);
    }
}
