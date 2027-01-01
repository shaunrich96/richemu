using System.Buffers.Binary;
using RichEmu.App;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Tests.Engines;
using SkiaSharp;

namespace RichEmu.Tests.App;

public class ShortcutTests
{
    private static Game Game(string title, SystemId system = SystemId.Snes, string id = "snes-abcdef123456") => new() { Id = id, System = system, Path = "x", Title = title };
    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(200, 280);
        bitmap.Erase(SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void Icon_holds_all_four_sizes_with_clear_sides()
    {
        byte[] icon = IconBuilder.Build(Picture());
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(4)));
        Assert.Equal([16, 32, 48, 0], Enumerable.Range(0, 4).Select(i => (int)icon[6 + i * 16]));
        int at = BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(6 + 3 * 16 + 12));
        using var large = SKBitmap.Decode(icon.AsSpan(at).ToArray());
        Assert.Equal((256, 256), (large.Width, large.Height));
        Assert.Equal(0, large.GetPixel(2, 128).Alpha);
        Assert.Equal(SKColors.Red, large.GetPixel(128, 128));
        int small = BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(6 + 1 * 16 + 12));
        Assert.Equal((32, 64), (BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(small + 4)), BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(small + 8))));
        Assert.Throws<InvalidDataException>(() => IconBuilder.Build([1, 2, 3]));
    }

    [Theory]
    [InlineData("The Legend of Zelda: A Link to the Past", "The Legend of Zelda - A Link to the Past.lnk")]
    [InlineData("Who? <What> a/b\\c|d*\"e\"", "Who_ _What_ a_b_c_d__e_.lnk")]
    [InlineData("Mr. Do.", "Mr. Do.lnk")]
    [InlineData("CON", "Game CON.lnk")]
    [InlineData("ポケモン", "ポケモン.lnk")]
    [InlineData("...", "Game .lnk")]
    public void Names_are_safe_for_Windows(string title, string expected) => Assert.Equal(expected, ShortcutService.FileName(Game(title), []));

    [Fact]
    public void Games_with_the_same_title_get_different_shortcuts()
    {
        Game[] games = [Game("Tetris", SystemId.Nes, "nes-1111aaaaaa"), Game("Tetris", SystemId.Snes, "snes-2222bbbbbb"), Game("Tetris", SystemId.Snes, "snes-3333cccccc")];
        string[] names = [.. games.Select(g => ShortcutService.FileName(g, games))];
        Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("Tetris (NES).lnk", names[0]);
        string longTitle = new('x', 130);
        Game[] tricky = [Game("Zelda: Two", id: "snes-aaaaaa111111"), Game("Zelda - Two", id: "snes-bbbbbb222222"), Game(longTitle + "1", id: "snes-cccccc333333"), Game(longTitle + "2", id: "snes-dddddd444444")];
        Assert.Equal(4, tricky.Select(g => ShortcutService.FileName(g, tricky)).Distinct().Count());
    }

    [Fact]
    public void Shortcut_opens_the_game_directly()
    {
        using var desktop = new TempFolder();
        using var data = new TempFolder();
        string program = Environment.ProcessPath!;
        var service = new ShortcutService(desktop.Path, program, [], new AppPaths(data.Path));
        var game = Game("Pokémon: ゲーム");
        Assert.Equal("--play snes-abcdef123456", service.Arguments(game));
        if (!OperatingSystem.IsWindows()) { Assert.Throws<PlatformNotSupportedException>(() => service.Create(game, [game], Picture())); return; }
        string file = service.Create(game, [game], Picture());
        var (target, arguments, icon) = WindowsShortcut.Read(file);
        Assert.Equal(program, target, ignoreCase: true);
        Assert.Equal("--play snes-abcdef123456", arguments);
        Assert.True(File.Exists(icon));
        service.Create(game, [game], Picture());
        Assert.Single(Directory.GetFiles(desktop.Path));
    }

    [Theory]
    [InlineData("--play nes-1", "nes-1", false, null)]
    [InlineData("--play nes-1 --windowed", "nes-1", true, null)]
    [InlineData("", null, false, null)]
    [InlineData("--play", null, false, "which game")]
    [InlineData("--nonsense", null, false, "--nonsense")]
    public void Command_line_is_understood(string line, string? id, bool windowed, string? error)
    {
        var options = StartOptions.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal((id, windowed), (options.PlayId, options.Windowed));
        if (error is null) Assert.Null(options.Error); else Assert.Contains(error, options.Error);
    }
}
