using System.IO.Compression;
using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Tests.Engines;
using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;

namespace RichEmu.Tests.Library;

public sealed class PackedGameTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Cache => Path.Combine(_folder.Path, "cache");
    public void Dispose() => _folder.Dispose();

    private string Pack(string name, params (string Name, byte[] Data)[] files)
    {
        string path = Path.Combine(_folder.Path, name);
        if (name.EndsWith(".zip"))
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (entry, data) in files) { using var to = zip.CreateEntry(entry).Open(); to.Write(data); }
            return path;
        }
        using var to7z = File.Create(path);
        using var writer = new SevenZipWriter(to7z, new SevenZipWriterOptions(CompressionType.LZMA2));
        foreach (var (entry, data) in files) writer.Write(entry, new MemoryStream(data), null);
        return path;
    }
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
    private static (string, byte[])[] Ps1Disc(string folder = "") =>
    [
        (folder + "Game (Track 2).bin", new byte[2352 * 600]), ("readme.txt", Text("hello")), (folder + "Game (Track 1).bin", TestRom.For(SystemId.Ps1).Data),
        (folder + "Game.cue", Text("FILE \"Game (Track 1).bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00\nFILE \"Game (Track 2).bin\" BINARY\n  TRACK 02 AUDIO\n    INDEX 01 00:00:00\n")),
    ];

    [Theory, InlineData(SystemId.Nes), InlineData(SystemId.Snes), InlineData(SystemId.Genesis), InlineData(SystemId.N64),
        InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds)]
    public void Cartridges_in_a_7z_are_the_same_game_and_reach_the_engine(SystemId system)
    {
        var rom = TestRom.For(system);
        var plain = RomIdentifier.Identify(_folder.File("plain" + rom.Extension, rom.Data))!;
        string packed = Pack("Game.7z", ("readme.txt", Text("hello")), ("roms/Game" + rom.Extension, rom.Data));
        var found = RomIdentifier.Identify(packed)!;
        Assert.Equal((plain.System, plain.Id), (found.System, found.Id));
        Assert.Equal(rom.Data, RomIdentifier.ReadCartridge(packed, plain.System));
        string file = RomIdentifier.ForEngine(packed, plain.System, plain.Id, Cache);
        Assert.NotEqual(".7z", Path.GetExtension(file));
        Assert.Equal(rom.Data, File.ReadAllBytes(file));
    }

    [Fact]
    public void A_file_made_by_7_Zip_itself_opens()
    {
        string path = _folder.File("real.7z", TestRom.Program("Packed.7z"));
        var plain = RomIdentifier.Identify(_folder.File("plain.gba", TestRom.For(SystemId.Gba).Data))!;
        Assert.Equal(plain.Id, RomIdentifier.Identify(path)?.Id);
    }

    [Theory, InlineData("disc.7z", ""), InlineData("disc.zip", ""), InlineData("folder.7z", "Some Game/")]
    public void Discs_are_recognized_and_unpacked_to_play(string name, string folder)
    {
        string packed = Pack(name, Ps1Disc(folder));
        var found = RomIdentifier.Identify(packed)!;
        Assert.Equal(SystemId.Ps1, found.System);
        var seen = new List<double>();
        string ready = PackedGames.Ready(packed, found.System, found.Id, Cache, seen.Add);
        Assert.Equal("Game.cue", Path.GetFileName(ready));
        Assert.Equal(found.Id, RomIdentifier.Identify(ready)!.Id);
        Assert.Equal(new byte[2352 * 600], File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(ready)!, "Game (Track 2).bin")));
        Assert.Equal(1, seen.Last(), 3);
        seen.Clear();
        Assert.Equal(ready, PackedGames.Ready(packed, found.System, found.Id, Cache, seen.Add));
        Assert.Empty(seen); // it was ready already
    }

    [Fact]
    public void A_disc_whose_description_lies_far_in_is_still_recognized()
    {
        byte[] iso = PspTestDisc.Iso("ULUS10041", "Test Racer");
        string packed = Pack("a.7z", ("Test.iso", iso));
        foreach (int start in new[] { 4096, 20 * 2048, 64 << 20 })
        {
            var found = PackedGames.IdentifyDisc(packed, start, default)!;
            Assert.Equal(("psp-ulus10041", "Test Racer"), (found.Id, found.EmbeddedTitle));
            Assert.Equal(PspTestDisc.Icon, found.EmbeddedIcon);
        }
    }

    [Fact]
    public void Vita_games_play_from_a_zip_but_are_taken_out_of_a_7z()
    {
        byte[] vpk = TestRom.Program("Vita.vpk");
        string zip = _folder.File("a.zip", vpk), packed = Pack("b.7z", ("a.vpk", vpk));
        Assert.Equal(zip, PackedGames.Ready(zip, SystemId.Vita, "vita-rich00001", Cache));
        Assert.Equal("vita-rich00001", RomIdentifier.Identify(packed)?.Id);
        Assert.Equal(vpk, File.ReadAllBytes(PackedGames.Ready(packed, SystemId.Vita, "vita-rich00001", Cache)));
    }

    [Fact]
    public void Other_files_and_cartridges_are_left_as_they_are()
    {
        string plain = _folder.File("a.iso", [1]), cartridge = Pack("a.7z", ("a.nes", NesTestRom.Build()));
        Assert.Equal(plain, PackedGames.Ready(plain, SystemId.Psp, "x", Cache));
        Assert.Equal(cartridge, PackedGames.Ready(cartridge, SystemId.Nes, "x", Cache));
        Assert.False(Directory.Exists(Cache));
    }

    [Fact]
    public void Stopping_halfway_leaves_nothing_behind()
    {
        string packed = Pack("disc.7z", Ps1Disc());
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => PackedGames.Ready(packed, SystemId.Ps1, "ps1-x", Cache, _ => stop.Cancel(), stop.Token));
        Assert.Empty(Directory.EnumerateFiles(Cache, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Old_unpacked_games_make_room_for_new_ones()
    {
        string packed = Pack("disc.7z", Ps1Disc());
        string a = PackedGames.Ready(packed, SystemId.Ps1, "ps1-a", Cache), b = PackedGames.Ready(packed, SystemId.Ps1, "ps1-b", Cache);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(a)!, DateTime.UtcNow.AddDays(-2));
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(b)!, DateTime.UtcNow.AddDays(-3));
        long one = new DirectoryInfo(Path.GetDirectoryName(a)!).EnumerateFiles().Sum(f => f.Length);
        PackedGames.MakeRoom(Cache, one, one * 2);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(b)); // played longest ago
    }

    [Theory, InlineData(".7z"), InlineData(".zip")]
    public void Damaged_files_are_not_games(string type)
    {
        Assert.Null(RomIdentifier.Identify(_folder.File("words" + type, Text("not an archive"))));
        Assert.Null(RomIdentifier.Identify(_folder.File("empty" + type, [])));
        byte[] good = File.ReadAllBytes(Pack("good" + type, Ps1Disc()));
        var random = new Random(7);
        for (int i = 0; i < 40; i++)
        {
            byte[] bad = i % 4 == 0 ? good[..random.Next(good.Length)] : [.. good];
            for (int k = 0; k < 8 && bad.Length > 0; k++) bad[random.Next(bad.Length)] ^= (byte)random.Next(1, 256);
            RomIdentifier.Identify(_folder.File("bad" + type, bad)); // whatever it finds, it must not throw
        }
    }

    [Fact]
    public async Task A_scan_opens_packed_files_that_are_not_games_only_once()
    {
        using var db = new LibraryDb(Path.Combine(_folder.Path, "data", "library.db"));
        string games = Directory.CreateDirectory(Path.Combine(_folder.Path, "games")).FullName;
        string first = Path.Combine(games, "a.7z"), copy = Path.Combine(games, "b.7z"), other = Path.Combine(games, "c.7z");
        File.Move(Pack("x.7z", ("a.nes", NesTestRom.Build())), first);
        File.Copy(first, copy);
        File.Move(Pack("y.7z", ("holiday.iso", new byte[300_000])), other);
        var scanner = new LibraryScanner(db, Path.Combine(_folder.Path, "art"));
        bool Passed(string path) { var info = new FileInfo(path); return db.WasPassedOver(path, info.Length, info.LastWriteTimeUtc.Ticks); }
        Assert.False(Passed(other));
        Assert.Equal((2, 1), (await scanner.ScanAsync([games], null, default)) is var r ? (r.Found, r.Skipped) : default);
        Assert.True(Passed(other));
        string kept = db.Games().Single().Path, spare = kept == first ? copy : first;
        Assert.True(Passed(spare));
        File.Delete(kept); // now the spare copy is the game
        Assert.False(Passed(spare));
        await scanner.ScanAsync([games], null, default);
        Assert.Equal((spare, false), (db.Games().Single().Path, db.Games().Single().Missing));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-1));
        Assert.False(Passed(other)); // it changed
    }
}
