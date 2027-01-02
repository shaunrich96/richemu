using System.Buffers.Binary;
using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Native;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class DiscTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private static byte[] Sega(string console, string device, string product, string title, int productAt, int deviceAt, int titleAt)
    {
        var data = Enumerable.Repeat((byte)' ', 0x100).Concat(new byte[40 * 2048 - 0x100]).ToArray();
        void Put(int at, string text) => Encoding.ASCII.GetBytes(text).CopyTo(data, at);
        Put(0, console); Put(deviceAt, device); Put(productAt, product); Put(titleAt, title);
        return data;
    }
    private static byte[] Saturn(string disc = "CD-1/1") => Sega("SEGA SEGASATURN SEGA ENTERPRISES", disc, "T-12705H  ", "RESIDENT EVIL", 0x20, 0x38, 0x60);
    private static byte[] Dreamcast(string disc = "GD-ROM1/1") => Sega("SEGA SEGAKATANA SEGA ENTERPRISES", "0000 " + disc, "MK-51000  ", "SONIC  ADVENTURE", 0x40, 0x20, 0x80);

    /// <summary>Puts 2048-byte sectors in the 2352-byte form that .bin files hold.</summary>
    private static byte[] Raw(byte[] data)
    {
        var raw = new byte[data.Length / 2048 * 2352];
        for (int i = 0; i < data.Length / 2048; i++)
        {
            raw.AsSpan(i * 2352 + 1, 10).Fill(255);
            raw[i * 2352 + 15] = 1;
            data.AsSpan(i * 2048, 2048).CopyTo(raw.AsSpan(i * 2352 + 16));
        }
        return raw;
    }

    private static byte[] GameCube(int disc = 0)
    {
        var data = new byte[0x8000];
        "GM4E01"u8.CopyTo(data);
        data[6] = (byte)disc;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1C), 0xC2339F3D);
        "Mario Kart: Double Dash!!"u8.CopyTo(data.AsSpan(0x20));
        return data;
    }

    /// <summary>An Xbox disc's game part: its folder, and in it a program that carries the game's number and name.</summary>
    private static byte[] Xbox()
    {
        var data = new byte[0x13000];
        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
        "MICROSOFT*XBOX*MEDIA"u8.CopyTo(data.AsSpan(0x10000));
        U32(0x10014, 0x22); U32(0x10018, 2048);
        void Entry(int at, uint sector, string name) { U32(0x11000 + at + 4, sector); data[0x11000 + at + 13] = (byte)name.Length; Encoding.ASCII.GetBytes(name).CopyTo(data, 0x11000 + at + 14); }
        Entry(0, 0x30, "media"); Entry(20, 0x24, "default.xbe");
        "XBEH"u8.CopyTo(data.AsSpan(0x12000));
        U32(0x12104, 0x10000); U32(0x12118, 0x10180);
        U32(0x12188, 0x4D530004);
        Encoding.Unicode.GetBytes("Halo").CopyTo(data, 0x1218C);
        return data;
    }

    private void Check(string path, SystemId system, string id, params string[] keys)
    {
        var game = RomIdentifier.Identify(path);
        Assert.NotNull(game);
        Assert.Equal((system, id), (game.System, game.Id));
        Assert.Equal(keys, game.Keys);
    }

    [Fact]
    public void PlayStation_disc_is_known_by_its_program_name()
    {
        string path = _folder.File("game.bin", TestRom.For(SystemId.Ps1).Data);
        var game = RomIdentifier.Identify(path);
        Assert.Equal(SystemId.Ps1, game?.System);
        string cue = _folder.File("game.cue", "FILE \"game.bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00\n"u8.ToArray());
        Assert.Equal(game!.Id, RomIdentifier.Identify(cue)!.Id);
        Assert.Null(RomIdentifier.Identify(path)); // its .cue file stands for it now
    }

    [Fact]
    public void Saturn_discs_in_every_form()
    {
        Check(_folder.File("a.iso", Saturn()), SystemId.Saturn, "saturn-t12705h", "T12705H");
        _folder.File("b (Track 1).bin", Raw(Saturn()));
        Check(_folder.File("b.cue", "FILE \"b (Track 1).bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"u8.ToArray()), SystemId.Saturn, "saturn-t12705h", "T12705H");
        Check(_folder.File("c.iso", Saturn("CD-2/2")), SystemId.Saturn, "saturn-t12705h-disc2", "T12705H");
        Assert.Equal("RESIDENT EVIL", RomIdentifier.Identify(Path.Combine(_folder.Path, "a.iso"))!.EmbeddedTitle);
    }

    /// <summary>A Dreamcast disc begins with a track for PCs, which can hold anything.</summary>
    [Fact]
    public void A_compressed_dreamcast_disc_whose_first_track_is_empty()
    {
        _ = Engine.Folder;
        Check(_folder.File("game.chd", TestRom.Program("Dreamcast.chd")), SystemId.Dreamcast, "dreamcast-t00000n", "T00000N");
    }

    [Fact]
    public void Dreamcast_discs_in_every_form()
    {
        _folder.File("track01.bin", Raw(new byte[8 * 2048]));
        _folder.File("track02.raw", new byte[8 * 2352]);
        _folder.File("track03.bin", Raw(Dreamcast()));
        Check(_folder.File("disc.gdi", "3\n1 0 4 2352 track01.bin 0\n2 600 0 2352 track02.raw 0\n3 45000 4 2352 track03.bin 0\n"u8.ToArray()),
            SystemId.Dreamcast, "dreamcast-51000", "51000");
        Check(_folder.File("disc.cdi", [.. new byte[(4 << 20) - 20], .. Dreamcast("GD-ROM2/3")]), SystemId.Dreamcast, "dreamcast-51000-disc2", "51000");
    }

    [Fact]
    public void GameCube_discs_in_every_form()
    {
        Check(_folder.File("a.iso", GameCube()), SystemId.GameCube, "gamecube-gm4e01", "GM4E");
        Check(_folder.File("b.gcm", GameCube(1)), SystemId.GameCube, "gamecube-gm4e01-disc2", "GM4E");
        Check(_folder.File("c.rvz", [.. new byte[0x58], .. GameCube()]), SystemId.GameCube, "gamecube-gm4e01", "GM4E");
        Check(_folder.File("d.ciso", [.. new byte[0x8000], .. GameCube()]), SystemId.GameCube, "gamecube-gm4e01", "GM4E");
    }

    [Fact]
    public void Xbox_discs_in_every_form()
    {
        Check(_folder.File("a.iso", Xbox()), SystemId.Xbox, "xbox-4d530004", "MS004");
        Check(_folder.File("b.xiso", Xbox()), SystemId.Xbox, "xbox-4d530004", "MS004");
        string whole = Path.Combine(_folder.Path, "c.iso");
        using (var file = File.Create(whole)) { file.Position = 0x18300000; file.Write(Xbox()); }
        Check(whole, SystemId.Xbox, "xbox-4d530004", "MS004");
    }

    [Fact]
    public void Vita_games_as_packages_and_archives()
    {
        foreach (string name in new[] { "a.vpk", "b.zip" })
        {
            string path = _folder.File(name, TestRom.Program("Vita.vpk"));
            Check(path, SystemId.Vita, "vita-rich00001", "RICH00001");
            Assert.Equal("RichEMU test", RomIdentifier.Identify(path)!.EmbeddedTitle);
        }
    }

    [Fact]
    public void PlayStation_2_discs_and_programs()
    {
        var disc = TestRom.Program("Ps2.iso");
        Check(_folder.File("a.iso", disc), SystemId.Ps2, "ps2-rich00001", "RICH00001");
        Check(_folder.File("b.bin", Raw(disc)), SystemId.Ps2, "ps2-rich00001", "RICH00001");
        string cue = _folder.File("b.cue", "FILE \"b.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"u8.ToArray());
        Check(cue, SystemId.Ps2, "ps2-rich00001", "RICH00001");
        Assert.Equal(Path.Combine(_folder.Path, "b.bin"), RomIdentifier.ForEngine(cue, SystemId.Ps2, "ps2-rich00001", _folder.Path));
        // The same kind of program file as a PSP's, but for the processor's mark.
        var program = new byte[0x100];
        new byte[] { 0x7F, 0x45, 0x4C, 0x46, 1, 1, 1 }.CopyTo(program, 0);
        new byte[] { 0x01, 0x40, 0x92, 0x20 }.CopyTo(program, 0x24);
        Assert.Equal(SystemId.Ps2, RomIdentifier.Identify(_folder.File("c.elf", program))!.System);
        program[0x26] = 0xA2;
        Assert.Equal(SystemId.Psp, RomIdentifier.Identify(_folder.File("d.elf", program))!.System);
    }

    /// <summary>The list of facts that Sony's consoles keep about a game.</summary>
    private static byte[] Sfo(params (string Key, string Value)[] facts)
    {
        var keys = new MemoryStream();
        var values = new MemoryStream();
        var index = new MemoryStream();
        foreach (var (key, value) in facts)
        {
            index.Write(BitConverter.GetBytes((ushort)keys.Length));
            index.Write([4, 2]);
            foreach (int number in new[] { value.Length + 1, value.Length + 1, (int)values.Length }) index.Write(BitConverter.GetBytes(number));
            keys.Write(Encoding.ASCII.GetBytes(key + "\0"));
            values.Write(Encoding.ASCII.GetBytes(value + "\0"));
        }
        int start = 20 + facts.Length * 16;
        return [0, .. "PSF"u8, 1, 1, 0, 0, .. BitConverter.GetBytes(start), .. BitConverter.GetBytes(start + (int)keys.Length), .. BitConverter.GetBytes(facts.Length), .. index.ToArray(), .. keys.ToArray(), .. values.ToArray()];
    }

    [Fact]
    public void PlayStation_3_games_in_every_form()
    {
        string Folder(string name, string category)
        {
            string inside = Directory.CreateDirectory(Path.Combine(_folder.Path, name, "PS3_GAME", "USRDIR")).FullName;
            File.WriteAllBytes(Path.Combine(inside, "..", "PARAM.SFO"), Sfo(("CATEGORY", category), ("TITLE", "Some Game"), ("TITLE_ID", "BLUS30289")));
            string program = Path.Combine(inside, "EBOOT.BIN");
            File.WriteAllBytes(program, new byte[2048]);
            return program;
        }
        string game = Folder("game", "DG");
        Check(game, SystemId.Ps3, "ps3-blus30289", "BLUS30289");
        Assert.Equal("Some Game", RomIdentifier.Identify(game)!.EmbeddedTitle);
        Assert.Null(RomIdentifier.Identify(Folder("update", "GD")));

        byte[] Package(byte console, byte contents)
        {
            var data = new byte[0x200];
            new byte[] { 0x7F, (byte)'P', (byte)'K', (byte)'G', 0x80, 0, 0, console, 0, 0, 1, 0, 0, 0, 0, 1 }.CopyTo(data, 0);
            "UP0001-NPUB30000_00-SOMEGAME00000000"u8.CopyTo(data.AsSpan(0x30));
            new byte[] { 0, 0, 0, 2, 0, 0, 0, 4, 0, 0, 0, contents }.CopyTo(data, 0x100);
            return data;
        }
        Check(_folder.File("a.pkg", Package(1, 5)), SystemId.Ps3, "ps3-npub30000", "NPUB30000");
        Assert.Null(RomIdentifier.Identify(_folder.File("update.pkg", Package(1, 4))));
        Assert.Null(RomIdentifier.Identify(_folder.File("vita.pkg", Package(2, 5))));

        var program = new byte[0x100];
        new byte[] { 0x7F, 0x45, 0x4C, 0x46, 2, 2, 1 }.CopyTo(program, 0);
        program[0x13] = 21;
        Assert.Equal(SystemId.Ps3, RomIdentifier.Identify(_folder.File("own.elf", program))!.System);
    }

    [Theory]
    [InlineData(".iso"), InlineData(".cue"), InlineData(".chd"), InlineData(".gdi"), InlineData(".cdi"), InlineData(".bin"), InlineData(".gcm"),
     InlineData(".rvz"), InlineData(".gcz"), InlineData(".wia"), InlineData(".ciso"), InlineData(".pbp"), InlineData(".xiso"), InlineData(".vpk"), InlineData(".cso"), InlineData(".pkg"), InlineData(".self"), InlineData(".elf")]
    public void Files_that_are_not_games_are_passed_over(string type)
    {
        Assert.Null(RomIdentifier.Identify(_folder.File("empty" + type, [])));
        Assert.Null(RomIdentifier.Identify(_folder.File("words" + type, "FILE \"missing.bin\" BINARY\nTRACK 01 MODE1/2352\n"u8.ToArray())));
        if (type != ".bin") Assert.Null(RomIdentifier.Identify(_folder.File("zeros" + type, new byte[100_000])));
    }
}

[Collection("engine")]
public class CompressedDiscTests
{
    [Theory]
    [InlineData(SystemId.Ps1), InlineData(SystemId.Saturn)]
    public void Compressed_discs_are_read_and_played(SystemId system)
    {
        using var folder = new TempFolder();
        _ = Engine.Folder;
        string path = folder.File(system + ".chd", TestRom.Program(system + ".chd"));
        Assert.Equal(system, RomIdentifier.Identify(path)?.System);
        using var core = CoreFactory.Create(system);
        core.Load(path, new CorePaths(CoreFactory.ResourceFolder, folder.Path), null);
        for (int i = 0; i < 60; i++) core.RunFrame(new Held());
        Assert.NotEqual(0, core.ReadMemory(system == SystemId.Ps1 ? 0x1F0010u : 0x100013u, new byte[1]));
    }
}
