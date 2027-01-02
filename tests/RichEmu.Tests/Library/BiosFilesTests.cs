using System.IO.Compression;
using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class BiosFilesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Bios => Path.Combine(_folder.Path, "bios");
    public void Dispose() => _folder.Dispose();

    /// <summary>The table of files that every PlayStation 2 BIOS has, with the first file's contents before it.</summary>
    internal static byte[] Ps2(string version, int size = 4 << 20)
    {
        var data = new byte[size];
        int at = 0x2700;
        void Entry(string name, int length) { Encoding.ASCII.GetBytes(name).CopyTo(data, at); BitConverter.TryWriteBytes(data.AsSpan(at + 12), length); at += 16; }
        Entry("RESET", 0x2700); Entry("ROMDIR", 64); Entry("ROMVER", 16);
        Encoding.ASCII.GetBytes(version).CopyTo(data, 0x2700 + 64);
        return data;
    }

    private static byte[] BootRom(byte middle = 1) => [0x33, 0xC0, .. Enumerable.Repeat(middle, 508), 0x02, 0xEE];
    private static byte[] Ps1(char region) { var data = new byte[512 << 10]; "PS compatible"u8.CopyTo(data.AsSpan(0x12C)); data[0x7FF51] = (byte)' '; data[0x7FF52] = (byte)region; return data; }
    private static byte[] Filled(int size, byte with) { var data = new byte[size]; Array.Fill(data, with); return data; }
    private IEnumerable<string> Names => Directory.EnumerateFiles(Bios, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Bios, f).Replace('\\', '/')).Order(StringComparer.Ordinal);

    [Fact]
    public void Knows_files_by_what_is_in_them()
    {
        Assert.Equal((BiosKind.Ps2, "Europe, version 2.20"), Kind(Ps2("0220EC20060905")));
        Assert.Equal((BiosKind.XboxBoot, ""), Kind(BootRom()));
        Assert.Equal((BiosKind.Ps1, "Japan"), Kind(Ps1('J')));
        Assert.Null(Kind(Filled(512, 1)));
        Assert.Null(Kind(Filled(4 << 20, 1)));
        Assert.Null(Kind(Filled(256 << 10, 1))); // could be an Xbox BIOS, and many other things
        Assert.Null(Kind([]));
        (BiosKind, string)? Kind(byte[] data) => BiosFiles.Recognize(_folder.File("x", data)) is { } f ? (f.Kind, f.Detail) : null;
    }

    [Fact]
    public void Knows_our_own_PlayStation_2_bios_like_the_engine_does()
    {
        var data = TestRom.Program("Ps2Bios.bin");
        Array.Resize(ref data, 4 << 20);
        Assert.Equal(BiosKind.Ps2, BiosFiles.Recognize(_folder.File("x", data))?.Kind);
    }

    [Fact]
    public void Puts_each_file_where_its_engine_looks()
    {
        _folder.File("scph.rom1", [1, 2, 3]);
        Assert.Single(BiosFiles.Add(_folder.File("scph.bin", Ps2("0160AC20011004")), Bios));
        Assert.True(BiosFiles.IsMissing(SystemId.Xbox, BiosFiles.Installed(Bios)));
        BiosFiles.Add(_folder.File("mcpx.bin", BootRom()), Bios);
        Assert.True(BiosFiles.IsMissing(SystemId.Xbox, BiosFiles.Installed(Bios))); // it needs both
        BiosFiles.Add(_folder.File("flash.bin", Filled(256 << 10, 7)), Bios, SystemId.Xbox);
        Assert.False(BiosFiles.IsMissing(SystemId.Xbox, BiosFiles.Installed(Bios)));
        BiosFiles.Add(_folder.File("any.bin", Filled(512 << 10, 8)), Bios, SystemId.Saturn);
        BiosFiles.Add(_folder.File("boot.bin", Filled(2 << 20, 9)), Bios, SystemId.Dreamcast);
        BiosFiles.Add(_folder.File("us.bin", Ps1('A')), Bios);
        BiosFiles.Add(_folder.File("jp.bin", Ps1('J')), Bios);
        Assert.Equal(["dc_boot.bin", "jp.bin", "ps2/scph.bin", "ps2/scph.rom1", "saturn any.bin", "us.bin", "xbox/flash.bin", "xbox/mcpx.bin"], Names);
        Assert.Equal(8 - 1, BiosFiles.Installed(Bios).Count);
        Assert.True(File.Exists(Path.Combine(_folder.Path, "scph.bin"))); // the person's own stays
    }

    [Fact]
    public void The_last_one_added_is_used_and_the_one_before_is_kept()
    {
        BiosFiles.Add(_folder.File("a.bin", Ps2("0160AC20011004")), Bios);
        BiosFiles.Add(_folder.File("b.bin", Ps2("0220EC20060905")), Bios);
        Assert.Equal(["ps2/b.bin", "ps2/not used/a.bin"], Names);
        BiosFiles.Add(Path.Combine(_folder.Path, "b.bin"), Bios);
        BiosFiles.Add(Path.Combine(Bios, "ps2", "b.bin"), Bios); // chosen from the BIOS folder itself
        Assert.Equal(["ps2/b.bin", "ps2/not used/a.bin"], Names);
        BiosFiles.Add(_folder.File("b.bin", Ps2("0100JC20000117")), Bios); // another one under the same name
        Assert.Equal("Japan, version 1.00", BiosFiles.Installed(Bios).Single().Detail);
        Assert.Equal(["ps2/b.bin", "ps2/not used/a.bin", "ps2/not used/b.bin"], Names);
    }

    [Fact]
    public void A_real_PlayStation_2_bios_goes_before_the_replacement()
    {
        Directory.CreateDirectory(Bios);
        File.WriteAllBytes(Path.Combine(Bios, BiosFiles.OpenPs2), Ps2("0200XC20270101"));
        Assert.True(BiosFiles.Installed(Bios)[0].IsReplacement);
        Assert.False(BiosFiles.IsMissing(SystemId.Ps2, BiosFiles.Installed(Bios)));
        File.WriteAllBytes(Path.Combine(Bios, "scph.bin"), Ps2("0160AC20011004")); // put there by hand
        Assert.False(BiosFiles.Installed(Bios)[0].IsReplacement);
    }

    private string Zip(string name, params (string Name, byte[] Data)[] files)
    {
        string path = Path.Combine(_folder.Path, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, data) in files) { using var to = zip.CreateEntry(entry).Open(); to.Write(data); }
        return path;
    }

    [Fact]
    public void Takes_files_out_of_a_zip()
    {
        string zip = Zip("all.zip", ("../../outside.bin", Ps2("0160AC20011004")), ("x/mcpx.bin", BootRom()), ("readme.txt", [1]));
        Assert.Equal(2, BiosFiles.Add(zip, Bios).Count);
        Assert.Equal(["ps2/outside.bin", "xbox/mcpx.bin"], Names);
        Assert.Empty(BiosFiles.Add(_folder.File("broken.zip", [1, 2, 3]), Bios));
        Assert.Empty(BiosFiles.Add(Zip("other.zip", ("a.txt", [1])), Bios));
    }

    [Fact]
    public void Search_adds_only_what_is_lacking()
    {
        string downloads = Directory.CreateDirectory(Path.Combine(_folder.Path, "Downloads", "deep", "er")).FullName;
        File.WriteAllBytes(Path.Combine(downloads, "one.bin"), Ps2("0160AC20011004"));
        File.WriteAllBytes(Path.Combine(downloads, "two.bin"), Ps2("0220EC20060905"));
        File.WriteAllBytes(Path.Combine(downloads, "photo.jpg"), BootRom());
        File.WriteAllBytes(Path.Combine(downloads, "my xbox bios.bin"), Filled(1 << 20, 3));
        File.Move(Zip("boot.zip", ("mcpx.bin", BootRom())), Path.Combine(downloads, "boot.zip"));
        Directory.CreateDirectory(Bios);
        File.WriteAllBytes(Path.Combine(Bios, BiosFiles.OpenPs2), Ps2("0200XC20270101")); // doesn't count as having one
        string[] places = [_folder.Path, Path.Combine(_folder.Path, "missing")]; // has the BIOS folder in it
        Assert.Equal([BiosKind.Ps2, BiosKind.XboxBoot, BiosKind.XboxBios], BiosFiles.Search(places, Bios).Select(f => f.Kind).Order());
        Assert.False(BiosFiles.IsMissing(SystemId.Xbox, BiosFiles.Installed(Bios)));
        Assert.Empty(BiosFiles.Search(places, Bios));
    }

    [Fact]
    public void Vita_fonts_alone_are_not_its_system_software()
    {
        byte[] update = [.. "SCEUF\0\0"u8, 1, .. new byte[100]];
        BiosFiles.Add(_folder.File("PSP2UPDAT.PUP", update), Bios);
        Assert.True(BiosFiles.IsMissing(SystemId.Vita, BiosFiles.Installed(Bios)));
        update[50] = 1;
        BiosFiles.Add(_folder.File("PSVUPDAT.PUP", update), Bios);
        Assert.False(BiosFiles.IsMissing(SystemId.Vita, BiosFiles.Installed(Bios)));
    }
}
