using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class FirmwareTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string Bios => Path.Combine(_folder.Path, "bios");
    public void Dispose() => _folder.Dispose();

    private static byte[] Update(byte kind, byte content = 0) => [.. "SCEUF\0\0"u8, kind, .. Enumerable.Repeat(content, 100)];

    [Fact]
    public void Adds_each_update_file_once()
    {
        string first = _folder.File("PSVUPDAT.PUP", Update(1));
        Assert.Equal("PS Vita", FirmwareFiles.Add(first, Bios));
        Assert.Equal("PS Vita", FirmwareFiles.Add(_folder.File("PSVUPDAT 2.PUP", Update(1)), Bios)); // the same file under another name
        Assert.Equal([("PSVUPDAT.PUP", "PS Vita")], FirmwareFiles.Installed(Bios));
        File.WriteAllBytes(first, Update(1, 5)); // another version under the same name
        Assert.Equal("PS Vita", FirmwareFiles.Add(first, Bios));
        Assert.Equal(["PSVUPDAT 2.PUP", "PSVUPDAT.PUP"], FirmwareFiles.Installed(Bios).Select(f => f.Name));
        Assert.Equal(Update(1), File.ReadAllBytes(Path.Combine(Bios, "PSVUPDAT.PUP")));
        Assert.Equal(2, Directory.GetFiles(Bios).Length);
    }

    [Fact]
    public void Keeps_both_consoles_apart()
    {
        Assert.Equal("PlayStation 3", FirmwareFiles.Add(_folder.File("PS3UPDAT.PUP", Update(0)), Bios));
        Assert.Equal("PS Vita", FirmwareFiles.Add(_folder.File("PSVUPDAT.PUP", Update(1)), Bios));
        Assert.Equal(["PlayStation 3", "PS Vita"], FirmwareFiles.Installed(Bios).Select(f => f.Console));
    }

    [Fact]
    public void Leaves_other_files_alone()
    {
        Assert.Null(FirmwareFiles.Add(_folder.File("other.PUP", Update(2)), Bios));
        Assert.Null(FirmwareFiles.Add(_folder.File("short.PUP", [1, 2, 3]), Bios));
        Assert.Null(FirmwareFiles.Add(Path.Combine(_folder.Path, "missing.PUP"), Bios));
        Assert.Empty(FirmwareFiles.Installed(Bios));
    }
}
