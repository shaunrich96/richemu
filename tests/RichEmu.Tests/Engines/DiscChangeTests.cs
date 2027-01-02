using System.Buffers.Binary;
using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Player;
using RichEmu.Tests.Library;

namespace RichEmu.Tests.Engines;

/// <summary>The test game reads a new disc's settings once it has seen the lid open and close.</summary>
[Collection("engine")]
public sealed class DiscChangeTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _one, _two;
    public DiscChangeTests() => (_one, _two) = (_folder.File("one.bin", DiscSetTests.Disc("RICH00001")), _folder.File("ゲーム two.bin", DiscSetTests.Disc("RICH00002")));
    public void Dispose() => _folder.Dispose();

    private static string DiscRead(IEmulatorCore core)
    {
        var text = new byte[32];
        core.ReadMemory(0x1F0030, text);
        return Encoding.ASCII.GetString(text).TrimEnd('\0');
    }
    private static int Counter(IEmulatorCore core)
    {
        var count = new byte[4];
        core.ReadMemory(0x1F0010, count);
        return BinaryPrimitives.ReadInt32LittleEndian(count);
    }

    [Fact]
    public void A_running_game_reads_the_disc_that_was_put_in()
    {
        using var core = Engine.Open(SystemId.Ps1, _one, _folder);
        core.Run(60);
        byte[] card = core.GetSave();
        Assert.Equal("", DiscRead(core));
        core.InsertDisc(_two, 0, openLid: true);
        core.Run(600);
        Assert.StartsWith("BOOT = cdrom:\\RICH_000.02", DiscRead(core));
        Assert.InRange(Counter(core), 640, 660); // the same game carried on
        Assert.Equal(card, core.GetSave());
        core.InsertDisc(_one, 0, openLid: true);
        core.Run(600);
        Assert.StartsWith("BOOT = cdrom:\\RICH_000.01", DiscRead(core));
    }

    [Fact]
    public void A_disc_that_cannot_be_read_leaves_the_old_one_in()
    {
        using var core = Engine.Open(SystemId.Ps1, _one, _folder);
        core.Run(30);
        Assert.Contains("could not be opened", Assert.Throws<EmulationException>(() => core.InsertDisc(_two + "x", 0, true)).Message);
        Assert.Contains("not a valid", Assert.Throws<EmulationException>(() => core.InsertDisc(_folder.File("bad.bin", new byte[500_000]), 0, true)).Message);
        core.Reset(); // starts the game from the disc
        core.Run(60);
        Assert.InRange(Counter(core), 30, 60);
    }

    [Fact]
    public void Nothing_is_noticed_when_the_lid_stays_closed()
    {
        using var core = Engine.Open(SystemId.Ps1, _one, _folder);
        core.Run(60);
        core.InsertDisc(_two, 0, openLid: false);
        core.Run(400);
        Assert.Equal("", DiscRead(core));
        Assert.Equal(1, core.DiscsInside);
    }

    private DiscTray Tray(IEmulatorCore core, string started) => new(core, [new(1, _one, "ps1-rich00001"), new(2, _two, "ps1-rich00002")], started);

    [Fact]
    public void A_state_brings_back_the_disc_it_was_saved_with()
    {
        using var core = Engine.Open(SystemId.Ps1, _one, _folder);
        var tray = Tray(core, _one);
        core.Run(60);
        byte[] first = tray.SaveState([1]);
        tray.Insert(tray.Discs[1]);
        core.Run(600);
        byte[] second = tray.SaveState([2, 3]);
        Assert.Equal(2, tray.Current!.Number);

        Assert.Equal([1], tray.LoadState(first));
        Assert.Equal(1, tray.Current.Number);
        Assert.Equal([2, 3], tray.LoadState(second));
        Assert.Equal(2, tray.Current.Number);
        core.Reset();
        core.Run(30);
        Assert.InRange(Counter(core), 1, 40);
    }

    [Fact]
    public void A_state_whose_disc_is_gone_or_that_is_damaged_changes_nothing()
    {
        using var core = Engine.Open(SystemId.Ps1, _one, _folder);
        var tray = Tray(core, _one);
        core.Run(60);
        tray.Insert(tray.Discs[1]);
        byte[] second = tray.SaveState([]);
        var alone = new DiscTray(core, [new(1, _one, "ps1-rich00001")], _one);
        Assert.Contains("disc 2", Assert.Throws<EmulationException>(() => alone.LoadState(second)).Message);
        tray.Insert(tray.Discs[0]);
        second.AsSpan(12, 500).Clear();
        Assert.Throws<EmulationException>(() => tray.LoadState(second));
        Assert.Throws<EmulationException>(() => tray.LoadState(null));
        Assert.Throws<EmulationException>(() => tray.LoadState([1, 2, 3, 4, 5, 6, 7, 8, 9]));
        Assert.Equal(1, tray.Current!.Number);
        core.Run(5);
    }

    [Fact]
    public void States_from_before_discs_could_be_changed_belong_to_the_disc_the_game_was_started_with()
    {
        using var core = Engine.Open(SystemId.Ps1, _two, _folder);
        core.Run(30);
        byte[] game = core.SaveState();
        byte[] old = [.. "RST1"u8, .. BitConverter.GetBytes(game.Length), .. game, 7];
        var tray = Tray(core, _two);
        tray.Insert(tray.Discs[0]);
        Assert.Equal([7], tray.LoadState(old));
        Assert.Equal(2, tray.Current!.Number);
        // A game on one disc still writes the same kind of file.
        Assert.Equal("RST1"u8.ToArray(), new DiscTray(core, [new(1, _two, "ps1-rich00002")], _two).SaveState([])[..4]);
    }

    /// <summary>A PlayStation game in the form that Sony's store used, which can hold several discs.</summary>
    private static byte[] Store(params byte[][] discs)
    {
        const int start = 0x100, block = 16 * 2352;
        var file = new MemoryStream();
        void Put(long at, byte[] data) { file.Position = at; file.Write(data); }
        Put(0, [0, .. "PBP"u8]);
        Put(0x24, BitConverter.GetBytes(start));
        Put(start, "PSTITLEIMG000000"u8.ToArray());
        for (int i = 0; i < discs.Length; i++)
        {
            int at = 0x8000 + i * 0x200000, image = start + at;
            Put(start + 0x200 + i * 4, BitConverter.GetBytes(at));
            Put(image, "PSISOIMG0000"u8.ToArray());
            Put(image + 0x800, [0x41, 0, 0xA0, 0, 0, 0, 0, 1, 0, 0, 0x41, 0, 0xA1, 0, 0, 0, 0, 1, 0, 0, 0x41, 0, 0xA2, 0, 0, 0, 0, 0, 4, 0, 0x41, 0, 1, 0, 0, 0, 0, 0, 2, 0]);
            byte[] data = [.. discs[i], .. new byte[(block - discs[i].Length % block) % block]];
            for (int part = 0; part < data.Length / block; part++) Put(image + 0x4000 + part * 32, [.. BitConverter.GetBytes(part * block), .. BitConverter.GetBytes(block)]);
            Put(image + 0x100000, data);
        }
        return file.ToArray();
    }

    [Fact]
    public void One_file_that_holds_all_discs_lets_them_be_changed_too()
    {
        string path = _folder.File("game.pbp", Store(File.ReadAllBytes(_one), File.ReadAllBytes(_two)));
        Assert.Equal(SystemId.Ps1, RomIdentifier.Identify(path)?.System);
        using var core = Engine.Open(SystemId.Ps1, path, _folder);
        var tray = new DiscTray(core, [new(1, path, "game")], path);
        Assert.Equal([1, 2], tray.Discs.Select(d => d.Number));
        core.Run(60);
        tray.Insert(tray.Discs[1]);
        core.Run(600);
        Assert.StartsWith("BOOT = cdrom:\\RICH_000.02", DiscRead(core));
        Assert.Equal(2, tray.Current!.Number);
    }

    [Fact]
    public void Packed_discs_are_found_and_unpacked_when_they_are_put_in()
    {
        foreach (var (name, file) in new[] { ("Game (Disc 1)", _one), ("Game (Disc 2)", _two) })
        {
            using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(_folder.Path, name + ".zip"), System.IO.Compression.ZipArchiveMode.Create);
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, "game.iso");
        }
        string path = Path.Combine(_folder.Path, "Game (Disc 1).zip"), cache = Path.Combine(_folder.Path, "cache");
        string Ready(Disc disc) => PackedGames.Ready(disc.Path, SystemId.Ps1, disc.GameId, cache);
        var discs = DiscSet.Find(path, RomIdentifier.Identify(path)!.Id, []);
        Assert.Equal(["ps1-rich00001", "ps1-rich00002"], discs.Select(d => d.GameId));
        using var core = Engine.Open(SystemId.Ps1, Ready(discs[0]), _folder);
        var tray = new DiscTray(core, discs, path, Ready);
        core.Run(60);
        tray.Insert(tray.Discs[1]);
        core.Run(600);
        Assert.StartsWith("BOOT = cdrom:\\RICH_000.02", DiscRead(core));
    }
}
