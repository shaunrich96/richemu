using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

/// <summary>Widescreen, 60 fps and HD textures as the engines see them, with our own programs and patches made for these.</summary>
[Collection("engine")]
public sealed class EnhancementTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private NativeCore? _last;

    /// <summary>In the app every game has a process of its own. Here the options would stay for the next test.</summary>
    public void Dispose()
    {
        foreach (string name in new[] { "gamecube_codes", "gamecube_widescreen", "dreamcast_widescreen", "ps2_patch_folder", "ps2_patches", "ps2_cycle_rate", "hd_textures" }) _last?.SetOption(name, "");
        _folder.Dispose();
    }

    private NativeCore Start(SystemId system, string game, string bios, params (string Name, string Value)[] options)
    {
        Assert.NotEmpty(Engine.Folder);
        var core = _last = (NativeCore)CoreFactory.Create(system);
        foreach (var (name, value) in options) core.SetOption(name, value);
        try { core.Load(game, new CorePaths(CoreFactory.ResourceFolder, _folder.Path, bios), []); }
        catch { core.Dispose(); throw; }
        core.Run(30);
        return core;
    }

    private string Write(SystemId system) { var rom = TestRom.For(system); return _folder.File("game" + rom.Extension, rom.Data); }

    private static uint Word(IEmulatorCore core, uint address) { var data = new byte[4]; core.ReadMemory(address, data); return BitConverter.ToUInt32(data); }

    [Fact]
    public void GameCube_runs_the_chosen_codes_and_no_others()
    {
        // In place of the file that Dolphin would bring for this game.
        string codes = Directory.CreateDirectory(Path.Combine(_folder.Path, "gamecube", "GameSettings")).FullName;
        File.WriteAllText(Path.Combine(codes, "GZZE01.ini"), """
            [ActionReplay]
            $16:9 Widescreen [Somebody]
            04200100 11223344
            $Infinite Lives
            04200104 55667788
            [ActionReplay_Enabled]
            $Infinite Lives
            """);
        string game = Write(SystemId.GameCube);
        double normal;
        using (var plain = Start(SystemId.GameCube, game, "", ("gamecube_codes", ""), ("gamecube_widescreen", "")))
        {
            Assert.Equal(0u, Word(plain, 0x200100));
            normal = plain.Video.Aspect;
            Assert.InRange(normal, 1.2, 1.5);
        }
        using (var wide = Start(SystemId.GameCube, game, "", ("gamecube_codes", "ActionReplay:16:9 Widescreen [Somebody]"), ("gamecube_widescreen", "patch")))
        {
            Assert.Equal(0x44332211u, Word(wide, 0x200100));
            Assert.Equal(0u, Word(wide, 0x200104));
            Assert.Equal(normal * 4 / 3, wide.Video.Aspect, 2);
        }
        using var view = Start(SystemId.GameCube, game, "", ("gamecube_codes", ""), ("gamecube_widescreen", "view"));
        Assert.Equal(normal * 4 / 3, view.Video.Aspect, 2);
        Assert.Equal(0u, Word(view, 0x200100));
    }

    [Fact]
    public void Dreamcast_shows_a_wide_picture()
    {
        string game = Write(SystemId.Dreamcast);
        using (var wide = Start(SystemId.Dreamcast, game, "", ("dreamcast_widescreen", "1"))) Assert.Equal(16.0 / 9, wide.Video.Aspect, 2);
        using var plain = Start(SystemId.Dreamcast, game, "", ("dreamcast_widescreen", "0"));
        Assert.Equal(4.0 / 3, plain.Video.Aspect, 2);
    }

    private NativeCore StartPs2(params (string Name, string Value)[] options)
    {
        var bios = TestRom.Program("Ps2Bios.bin");
        Array.Resize(ref bios, 4 << 20);
        string folder = Directory.CreateDirectory(Path.Combine(_folder.Path, "bios")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "test.bin"), bios);
        return Start(SystemId.Ps2, _folder.File("Ps2.iso", TestRom.Program("Ps2.iso")), folder, [("ps2_renderer", "vulkan"), ("ps2_scale", "1"), ("ps2_full_boot", "1"), .. options]);
    }

    [Fact]
    public void PlayStation_2_runs_the_chosen_patches_and_no_others()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_folder.Path, "chosen")).FullName;
        // Our stand-in for the BIOS starts no program from the disc, and without one the checksum is 0.
        File.WriteAllText(Path.Combine(folder, "RICH-00001_00000000.pnach"), """
            [Widescreen 16:9]
            gsaspectratio=16:9
            patch=1,EE,00155000,word,11223344
            [Infinite Health]
            patch=1,EE,00155004,word,55667788
            """);
        using (var wide = StartPs2(("ps2_patch_folder", folder), ("ps2_patches", "Widescreen 16:9"), ("ps2_cycle_rate", "1")))
        {
            Assert.Equal(0x11223344u, Word(wide, 0x155000));
            Assert.Equal(0u, Word(wide, 0x155004));
            Assert.Equal(16.0 / 9, wide.Video.Aspect, 2);
        }
        using var plain = StartPs2(("ps2_patch_folder", ""), ("ps2_patches", ""), ("ps2_cycle_rate", "0"));
        Assert.Equal(0u, Word(plain, 0x155000));
        Assert.Equal(4.0 / 3, plain.Video.Aspect, 2);
    }
}
