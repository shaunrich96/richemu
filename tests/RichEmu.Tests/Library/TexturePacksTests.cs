using System.IO.Compression;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class TexturePacksTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private AppPaths Paths => new(Path.Combine(_folder.Path, "home"));
    public void Dispose() => _folder.Dispose();

    private static Game Of(SystemId system, string id) => new() { Id = id, System = system, Path = "", Title = "Sample" };

    private string Zip(params string[] names)
    {
        string path = Path.Combine(_folder.Path, "pack.zip");
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string name in names) using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(name);
        return path;
    }

    private string[] Added(string folder) => [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order()];

    [Theory]
    [InlineData(SystemId.Ps2, "ps2-slus21050", "engines/ps2/textures/SLUS-21050/replacements")]
    [InlineData(SystemId.GameCube, "gamecube-gale01-disc2", "engines/gamecube/Load/Textures/GALE01")]
    [InlineData(SystemId.Dreamcast, "dreamcast-51000", "engines/dreamcast/textures/dreamcast-51000")]
    [InlineData(SystemId.Psp, "psp-ulus10041", "psp/PSP/TEXTURES/ULUS10041")]
    [InlineData(SystemId.Vita, "vita-pcse00120", "engines/vita/textures/import/PCSE00120")]
    [InlineData(SystemId.Nes, "nes-0123456789abcdef", null)]
    [InlineData(SystemId.Ps2, "ps2-0123456789abcdef", null)]
    public void Knows_where_each_engine_looks(SystemId system, string id, string? expected) =>
        Assert.Equal(expected, TexturePacks.FolderFor(Of(system, id), Paths) is { } folder ? Path.GetRelativePath(Paths.Root, folder).Replace('\\', '/') : null);

    [Fact]
    public void Adds_the_part_of_a_pack_that_is_for_the_game()
    {
        var game = Of(SystemId.Ps2, "ps2-slus21050");
        string folder = TexturePacks.FolderFor(game, Paths)!;
        Assert.Equal(2, TexturePacks.Add(game, folder, Zip("Pack/SLUS-21050/replacements/a.png", "Pack/SLUS-21050/replacements/cars/b.dds", "Pack/SLES-50000/replacements/c.png", "Pack/readme.txt", "Pack/setup.exe")));
        Assert.Equal(["replacements/a.png", "replacements/cars/b.dds"], Added(folder));
        Assert.True(TexturePacks.Has(folder));
        TexturePacks.Remove(folder);
        Assert.False(TexturePacks.Has(folder));
    }

    [Fact]
    public void Puts_the_list_of_a_PSP_pack_on_top()
    {
        var game = Of(SystemId.Psp, "psp-ulus10041");
        string folder = TexturePacks.FolderFor(game, Paths)!;
        Assert.Equal(1, TexturePacks.Add(game, folder, Zip("My pack/HD/textures.ini", "My pack/HD/ui/a.png", "My pack/readme.md")));
        Assert.Equal(["textures.ini", "ui/a.png"], Added(folder));
    }

    [Fact]
    public void Takes_a_folder_too_and_leaves_it_as_it_was()
    {
        string source = Directory.CreateDirectory(Path.Combine(_folder.Path, "source", "GAL", "ui")).FullName;
        File.WriteAllText(Path.Combine(source, "tex1_1.png"), "x");
        var game = Of(SystemId.GameCube, "gamecube-gale01");
        string folder = TexturePacks.FolderFor(game, Paths)!;
        Assert.Equal(1, TexturePacks.Add(game, folder, Path.Combine(_folder.Path, "source")));
        Assert.Equal(["ui/tex1_1.png"], Added(folder));
        Assert.True(File.Exists(Path.Combine(source, "tex1_1.png")));
    }

    [Fact]
    public void Refuses_what_is_no_pack_and_what_would_leave_its_folder()
    {
        var game = Of(SystemId.GameCube, "gamecube-gale01");
        string folder = TexturePacks.FolderFor(game, Paths)!;
        Assert.Equal(0, TexturePacks.Add(game, folder, Zip("readme.txt", "textures.ini")));
        Assert.Throws<InvalidDataException>(() => TexturePacks.Add(game, folder, Zip("../../outside.png")));
        Assert.False(TexturePacks.Has(folder));
    }

    [Fact]
    public void Skips_notes_that_stand_in_for_textures_kept_elsewhere()
    {
        string path = Path.Combine(_folder.Path, "notes.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) using (var writer = new StreamWriter(zip.CreateEntry("tex1_1.png").Open())) writer.Write("version https://git-lfs.github.com/spec/v1\noid sha256:00");
        var game = Of(SystemId.GameCube, "gamecube-gale01");
        Assert.Equal(0, TexturePacks.Add(game, TexturePacks.FolderFor(game, Paths)!, path));
    }

    [Theory]
    [InlineData(SystemId.GameCube, "gamecube-gale01", "GAL/tex1_64x64_0123456789abcdef_14.dds", true)]
    [InlineData(SystemId.GameCube, "gamecube-gale01", "GZLE01/tex1_64x64_0123456789abcdef_14.dds", false)]
    [InlineData(SystemId.GameCube, "gamecube-gale01", "art/icon.png", false)]
    [InlineData(SystemId.Ps2, "ps2-slus21050", "a/946426627c1292a1-5dd8fd5d5b9a7b0f-00005dd3.dds", true)]
    [InlineData(SystemId.Psp, "psp-ulus10041", "ULUS10041/ui/a.png", false)]
    [InlineData(SystemId.Dreamcast, "dreamcast-51000", "T1201N/1a2b3c4d.png", true)]
    public void Recognizes_textures_by_their_names(SystemId system, string id, string name, bool fits) => Assert.Equal(fits, TexturePacks.Fits(Of(system, id), [name, "readme.md"]));
}
