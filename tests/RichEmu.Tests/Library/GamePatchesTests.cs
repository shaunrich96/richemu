using System.IO.Compression;
using System.Net;
using System.Text;
using RichEmu.App;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class GamePatchesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private AppPaths Paths => new(_folder.Path);
    public void Dispose() => _folder.Dispose();

    private const string Sample = """
        gametitle=Sample

        [Widescreen 16:9]
        gsaspectratio=16:9
        author=Somebody
        patch=1,EE,00200000,word,3F400000

        [Infinite Health]
        patch=1,EE,00200004,word,00000063

        [60 FPS]
        description=Might need EE Overclock at 180%.
        patch=1,EE,00200008,word,00000001
        """;

    [Fact]
    public void Offers_only_widescreen_and_60_fps()
    {
        var offer = Ps2Patches.Offer(Sample.Replace("\n", "\r\n"));
        Assert.Equal(new GamePatch("Widescreen 16:9"), offer.Widescreen);
        Assert.Equal(new GamePatch("60 FPS", 1.8), offer.SixtyFps);
        Assert.Equal(GamePatches.None, Ps2Patches.Offer("[Infinite Health]\npatch=1,EE,00200004,word,00000063\n[60 FPS]\ndescription=Nothing in here"));
        Assert.Equal(new GamePatch("50 FPS", 1.3), Ps2Patches.Offer("[50 FPS]\ndescription=Might need EE Overclock.\npatch=1,EE,1,word,1").SixtyFps);
    }

    private Game Ps2(byte[] program)
    {
        string path = _folder.File("game.iso", Disc(("SYSTEM.CNF;1", "BOOT2 = cdrom0:\\SLUS_210.50;1\r\nVER = 1.00\r\n"u8.ToArray()), ("SLUS_210.50;1", program)));
        return new Game { Id = "ps2-slus21050", System = SystemId.Ps2, Path = path, Title = "Sample" };
    }

    /// <summary>A minimal disc with small files in its root folder.</summary>
    private static byte[] Disc(params (string Name, byte[] Content)[] files)
    {
        var disc = new byte[(19 + files.Length) * 2048];
        void Record(int at, string name, int sector, int size)
        {
            disc[at] = (byte)((33 + name.Length + 1) & ~1);
            BitConverter.GetBytes(sector).CopyTo(disc, at + 2);
            BitConverter.GetBytes(size).CopyTo(disc, at + 10);
            disc[at + 32] = (byte)name.Length;
            Encoding.ASCII.GetBytes(name).CopyTo(disc, at + 33);
        }
        "\u0001CD001"u8.CopyTo(disc.AsSpan(16 * 2048));
        Record(16 * 2048 + 156, "\0", 18, 2048);
        for (int i = 0, at = 18 * 2048; i < files.Length; at += disc[at], i++)
        {
            Record(at, files[i].Name, 19 + i, files[i].Content.Length);
            files[i].Content.CopyTo(disc, (19 + i) * 2048);
        }
        return disc;
    }

    private void Collection(string name, string content)
    {
        using var zip = ZipFile.Open(Paths.Ps2Patches, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    [Fact]
    public void Gives_a_PlayStation_2_game_what_was_chosen_and_nothing_else()
    {
        var game = Ps2([1, 0, 0, 0x80, 2, 0, 0, 0, 9, 9]); // the last two bytes are no whole word, and don't count
        Collection("SLUS-21050_80000003.pnach", Sample);
        Assert.NotNull(GamePatches.For(game, Paths, "").Widescreen);

        Assert.Equal([("hd_textures", "1")], GamePatches.Options(game, Paths, "", new AppSettings()));
        var options = GamePatches.Options(game, Paths, "", new AppSettings { SixtyFps = true, HdTextures = false }).ToDictionary(o => o.Name, o => o.Value);
        Assert.Equal(("60 FPS", "2", "0"), (options["ps2_patches"], options["ps2_cycle_rate"], options["hd_textures"]));
        string file = Assert.Single(Directory.GetFiles(options["ps2_patch_folder"]));
        Assert.Equal("SLUS-21050_80000003.pnach", Path.GetFileName(file));
        Assert.Contains("00200008", File.ReadAllText(file));
        Assert.DoesNotContain("00200000", File.ReadAllText(file));

        options = GamePatches.Options(game, Paths, "", new AppSettings { SixtyFps = true, Widescreen = true }).ToDictionary(o => o.Name, o => o.Value);
        Assert.Equal("Widescreen 16:9\n60 FPS", options["ps2_patches"]);
        Assert.Contains("gsaspectratio=16:9", File.ReadAllText(file));
        Assert.DoesNotContain("Health", File.ReadAllText(file));
    }

    [Fact]
    public void Patches_for_another_version_of_the_game_are_left_alone()
    {
        Collection("SLUS-21050_80000004.pnach", Sample);
        var game = Ps2([1, 0, 0, 0x80, 2, 0, 0, 0]);
        Assert.Equal(GamePatches.None, GamePatches.For(game, Paths, ""));
        Assert.Equal([("hd_textures", "1")], GamePatches.Options(game, Paths, "", new AppSettings { Widescreen = true, SixtyFps = true }));
    }

    private Game GameCube(string id, byte version)
    {
        var start = new byte[0x80];
        Encoding.ASCII.GetBytes(id).CopyTo(start, 0);
        start[7] = version;
        new byte[] { 0xC2, 0x33, 0x9F, 0x3D }.CopyTo(start, 0x1C);
        return new Game { Id = "gamecube-" + id.ToLowerInvariant(), System = SystemId.GameCube, Path = _folder.File(id + ".iso", start), Title = id };
    }

    [Fact]
    public void Finds_the_codes_that_Dolphin_has_for_a_GameCube_game()
    {
        string codes = Directory.CreateDirectory(Path.Combine(_folder.Path, "dolphin", "GameSettings")).FullName;
        File.WriteAllText(Path.Combine(codes, "GZZ.ini"), "[Gecko]\n$Infinite Lives\n04000000 1\n$16:9 Menu Backgrounds Add-On\n04000000 1\n[ActionReplay]\n$16:9 Widescreen [Somebody]\n04000000 00000001\n");
        File.WriteAllText(Path.Combine(codes, "GZZE01r1.ini"), "[Gecko]\n$Simple 60FPS [Somebody]\n04000000 1\n* Requires Emulated CPU Clock Override\n[OnFrame]\n$60 FPS\n");
        var (first, second) = (GameCube("GZZE01", 1), GameCube("GZZP01", 0));
        Assert.Equal(new GamePatches(new("ActionReplay:16:9 Widescreen [Somebody]"), new("Gecko:Simple 60FPS", 2)), GamePatches.For(first, Paths, _folder.Path));
        Assert.Null(GamePatches.For(second, Paths, _folder.Path).SixtyFps);

        var options = GamePatches.Options(first, Paths, _folder.Path, new AppSettings { Widescreen = true, SixtyFps = true });
        Assert.Contains(("gamecube_codes", "ActionReplay:16:9 Widescreen [Somebody]\nGecko:Simple 60FPS"), options);
        Assert.Contains(("gamecube_widescreen", "patch"), options);
        Assert.Contains(("gamecube_clock", "2"), options);
        options = GamePatches.Options(GameCube("GYYE01", 0), Paths, _folder.Path, new AppSettings { Widescreen = true });
        Assert.Contains(("gamecube_widescreen", "view"), options); // nobody made one
        Assert.DoesNotContain(GamePatches.Options(first, Paths, _folder.Path, new AppSettings()), o => o.Name.StartsWith("gamecube"));
    }

    [Fact]
    public void A_packed_disc_has_patches_once_it_is_unpacked()
    {
        string codes = Directory.CreateDirectory(Path.Combine(_folder.Path, "dolphin", "GameSettings")).FullName;
        File.WriteAllText(Path.Combine(codes, "GZZE01.ini"), "[Gecko]\n$60 FPS\n04000000 1\n");
        var game = GameCube("GZZE01", 0);
        string packed = Path.Combine(_folder.Path, "packed.zip");
        using (var zip = ZipFile.Open(packed, ZipArchiveMode.Create)) zip.CreateEntryFromFile(game.Path, "disc.iso");
        game = game with { Path = packed };
        Assert.Equal(new GamePatches(null, null, Packed: true), GamePatches.For(game, Paths, _folder.Path));
        PackedGames.Ready(packed, game.System, game.Id, Paths.Cache);
        Assert.Equal(new GamePatches(null, new("Gecko:60 FPS")), GamePatches.For(game, Paths, _folder.Path));
    }

    private sealed class Server(byte[]? answer) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked++;
            return answer is null ? throw new HttpRequestException("no connection") : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(answer) });
        }
    }

    [Fact]
    public async Task Downloads_the_collection_and_keeps_the_old_one_when_that_fails()
    {
        using (var offline = new PatchCollection(Paths.Ps2Patches, new Server(null))) Assert.False(await offline.UpdateAsync(default));
        using (var wrong = new PatchCollection(Paths.Ps2Patches, new Server("<html>"u8.ToArray()))) Assert.False(await wrong.UpdateAsync(default));
        var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, true)) for (int i = 0; i < 100; i++) zip.CreateEntry($"{i:X8}.pnach");
        var server = new Server(content.ToArray());
        using (var online = new PatchCollection(Paths.Ps2Patches, server)) { Assert.True(await online.UpdateAsync(default)); Assert.True(await online.UpdateAsync(default)); }
        Assert.Equal(1, server.Asked);
        File.SetLastWriteTimeUtc(Paths.Ps2Patches, DateTime.UtcNow.AddDays(-30));
        using (var offline = new PatchCollection(Paths.Ps2Patches, new Server(null))) Assert.True(await offline.UpdateAsync(default));
    }
}
