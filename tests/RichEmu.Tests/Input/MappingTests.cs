using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Tests.Engines;
using static RichEmu.Core.Input.PadButton;

namespace RichEmu.Tests.Input;

public sealed class MappingTests : IDisposable
{
    private const string Pad = "8bitdo-2c";
    private readonly TempFolder _folder = new();
    private readonly MappingStore _store;
    private readonly RawPad _raw = new();
    private TimeSpan _now = TimeSpan.Zero;

    public MappingTests() => _store = new MappingStore(File());
    private string File() => System.IO.Path.Combine(_folder.Path, "controls.json");
    public void Dispose() => _folder.Dispose();

    private InputMapper Mapper(SystemId system, string? game = null) =>
        new(player => _store.Resolve(Pad, player, system, game));

    private InputMapper Press(InputMapper mapper, double seconds = 1 / 60.0)
    {
        _now += TimeSpan.FromSeconds(seconds);
        mapper.BeginFrame();
        mapper.Update(0, _raw, _now);
        return mapper;
    }

    [Theory]
    [InlineData(SystemId.Nes, South, EmuButton.A)]
    [InlineData(SystemId.Nes, West, EmuButton.B)]
    [InlineData(SystemId.Nes, Back, EmuButton.Select)]
    [InlineData(SystemId.Nes, Start, EmuButton.Start)]
    [InlineData(SystemId.Nes, DPadUp, EmuButton.Up)]
    [InlineData(SystemId.Snes, South, EmuButton.B)]
    [InlineData(SystemId.Snes, East, EmuButton.A)]
    [InlineData(SystemId.Snes, West, EmuButton.Y)]
    [InlineData(SystemId.Snes, North, EmuButton.X)]
    [InlineData(SystemId.Snes, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.Snes, RightShoulder, EmuButton.R)]
    [InlineData(SystemId.Snes, Back, EmuButton.Select)]
    [InlineData(SystemId.Snes, Start, EmuButton.Start)]
    [InlineData(SystemId.Genesis, South, EmuButton.B)]
    [InlineData(SystemId.Genesis, East, EmuButton.C)]
    [InlineData(SystemId.Genesis, West, EmuButton.A)]
    [InlineData(SystemId.Genesis, North, EmuButton.Y)]
    [InlineData(SystemId.Genesis, LeftShoulder, EmuButton.X)]
    [InlineData(SystemId.Genesis, RightShoulder, EmuButton.Z)]
    [InlineData(SystemId.Genesis, Back, EmuButton.Mode)]
    [InlineData(SystemId.Genesis, Start, EmuButton.Start)]
    [InlineData(SystemId.N64, South, EmuButton.A)]
    [InlineData(SystemId.N64, West, EmuButton.B)]
    [InlineData(SystemId.N64, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.N64, RightShoulder, EmuButton.R)]
    [InlineData(SystemId.N64, Start, EmuButton.Start)]
    [InlineData(SystemId.N64, DPadLeft, EmuButton.Left)]
    [InlineData(SystemId.Psp, South, EmuButton.Cross)]
    [InlineData(SystemId.Psp, East, EmuButton.Circle)]
    [InlineData(SystemId.Psp, West, EmuButton.Square)]
    [InlineData(SystemId.Psp, North, EmuButton.Triangle)]
    [InlineData(SystemId.Psp, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.Psp, RightShoulder, EmuButton.R)]
    [InlineData(SystemId.Psp, Back, EmuButton.Select)]
    [InlineData(SystemId.Psp, Start, EmuButton.Start)]
    [InlineData(SystemId.GameBoy, South, EmuButton.A)]
    [InlineData(SystemId.GameBoy, West, EmuButton.B)]
    [InlineData(SystemId.GameBoy, Back, EmuButton.Select)]
    [InlineData(SystemId.Gba, South, EmuButton.A)]
    [InlineData(SystemId.Gba, West, EmuButton.B)]
    [InlineData(SystemId.Gba, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.Gba, RightShoulder, EmuButton.R)]
    [InlineData(SystemId.Ds, East, EmuButton.A)]
    [InlineData(SystemId.Ds, South, EmuButton.B)]
    [InlineData(SystemId.Ds, North, EmuButton.X)]
    [InlineData(SystemId.Ds, West, EmuButton.Y)]
    [InlineData(SystemId.Ds, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.Ps1, South, EmuButton.Cross)]
    [InlineData(SystemId.Ps1, East, EmuButton.Circle)]
    [InlineData(SystemId.Ps1, West, EmuButton.Square)]
    [InlineData(SystemId.Ps1, North, EmuButton.Triangle)]
    [InlineData(SystemId.Ps1, LeftShoulder, EmuButton.L)]
    [InlineData(SystemId.Saturn, West, EmuButton.A)]
    [InlineData(SystemId.Saturn, South, EmuButton.B)]
    [InlineData(SystemId.Saturn, East, EmuButton.C)]
    [InlineData(SystemId.Saturn, LeftShoulder, EmuButton.X)]
    [InlineData(SystemId.Saturn, North, EmuButton.Y)]
    [InlineData(SystemId.Saturn, RightShoulder, EmuButton.Z)]
    [InlineData(SystemId.Dreamcast, South, EmuButton.A)]
    [InlineData(SystemId.Dreamcast, East, EmuButton.B)]
    [InlineData(SystemId.Dreamcast, West, EmuButton.X)]
    [InlineData(SystemId.Dreamcast, North, EmuButton.Y)]
    [InlineData(SystemId.Dreamcast, Start, EmuButton.Start)]
    [InlineData(SystemId.GameCube, South, EmuButton.A)]
    [InlineData(SystemId.GameCube, West, EmuButton.B)]
    [InlineData(SystemId.GameCube, East, EmuButton.X)]
    [InlineData(SystemId.GameCube, North, EmuButton.Y)]
    [InlineData(SystemId.GameCube, RightShoulder, EmuButton.Z)]
    public void Default_layout_matches_the_design(SystemId system, PadButton pressed, EmuButton expected)
    {
        _raw.Set(pressed, true);
        var mapper = Press(Mapper(system));
        Assert.Equal([expected], Enum.GetValues<EmuButton>().Where(b => mapper.Button(0, b)));
    }

    [Theory]
    [InlineData(SystemId.Nes, true), InlineData(SystemId.Snes, true), InlineData(SystemId.Genesis, true)]
    [InlineData(SystemId.N64, false), InlineData(SystemId.Psp, false)]
    public void Left_stick_is_a_dpad_only_on_systems_without_a_stick(SystemId system, bool dpad)
    {
        _raw.Set(PadAxis.LeftX, -1f);
        var mapper = Press(Mapper(system));
        Assert.Equal(dpad, mapper.Button(0, EmuButton.Left));
        Assert.Equal(dpad ? (short)0 : (short)-32767, mapper.Stick(0).X);
    }

    [Fact]
    public void N64_right_stick_is_the_C_buttons_and_left_trigger_is_Z()
    {
        _raw.Set(PadAxis.RightY, -1f);
        _raw.Set(PadAxis.LeftTrigger, 0.9f);
        var mapper = Press(Mapper(SystemId.N64));
        Assert.True(mapper.Button(0, EmuButton.CUp));
        Assert.False(mapper.Button(0, EmuButton.CDown));
        Assert.True(mapper.Button(0, EmuButton.Z));
    }

    [Fact]
    public void Game_beats_system_beats_default()
    {
        _store.SetBinding(new(Pad, 0, MappingScope.Default), EmuControl.A, [PadInput.Of(North)]);
        Assert.Equal([PadInput.Of(North)], _store.Resolve(Pad, 0, SystemId.Nes, "g")[EmuControl.A]);
        _store.SetBinding(new(Pad, 0, MappingScope.ForSystem(SystemId.Nes)), EmuControl.A, [PadInput.Of(East)]);
        Assert.Equal([PadInput.Of(East)], _store.Resolve(Pad, 0, SystemId.Nes, "g")[EmuControl.A]);
        _store.SetBinding(new(Pad, 0, MappingScope.ForGame("g")), EmuControl.A, [PadInput.Of(LeftShoulder)]);
        Assert.Equal([PadInput.Of(LeftShoulder)], _store.Resolve(Pad, 0, SystemId.Nes, "g")[EmuControl.A]);
        Assert.Equal([PadInput.Of(East)], _store.Resolve(Pad, 0, SystemId.Nes, "other")[EmuControl.A]);
        Assert.Equal([PadInput.Of(North)], _store.Resolve(Pad, 0, SystemId.Snes, null)[EmuControl.A]);
    }

    [Fact]
    public void Players_and_controller_models_are_separate()
    {
        _store.SetBinding(new(Pad, 0, MappingScope.Default), EmuControl.A, [PadInput.Of(North)]);
        Assert.Equal([PadInput.Of(South)], _store.Resolve(Pad, 1, SystemId.Nes, null)[EmuControl.A]);
        Assert.Equal([PadInput.Of(South)], _store.Resolve("other", 0, SystemId.Nes, null)[EmuControl.A]);
    }

    [Fact]
    public void Changes_survive_a_restart()
    {
        var key = new MappingKey(Pad, 0, MappingScope.ForSystem(SystemId.N64));
        _store.SetBinding(key, EmuControl.Z, [PadInput.Of(PadAxis.RightTrigger, 1), PadInput.Key("Space")]);
        _store.Change(key, s => s with { LeftDeadZone = 0.3f });
        var again = new MappingStore(File()).Resolve(Pad, 0, SystemId.N64, null);
        Assert.Equal([PadInput.Of(PadAxis.RightTrigger, 1), PadInput.Key("Space")], again[EmuControl.Z]);
        Assert.Equal(0.3f, again.Settings.LeftDeadZone);
    }

    [Fact]
    public void A_damaged_controls_file_falls_back_to_defaults_and_is_kept()
    {
        System.IO.File.WriteAllText(File(), "{ not json");
        Assert.Equal([PadInput.Of(South)], new MappingStore(File()).Resolve(Pad, 0, SystemId.Nes, null)[EmuControl.A]);
        Assert.True(System.IO.File.Exists(File() + ".damaged"));
    }

    [Fact]
    public void Resets_one_control_then_everything()
    {
        var key = new MappingKey(Pad, 0, MappingScope.ForSystem(SystemId.Nes));
        _store.SetBinding(key, EmuControl.A, [PadInput.Of(North)]);
        _store.SetBinding(key, EmuControl.B, [PadInput.Of(East)]);
        _store.ResetControl(key, EmuControl.A);
        Assert.Equal([PadInput.Of(South)], _store.Resolve(Pad, 0, SystemId.Nes, null)[EmuControl.A]);
        Assert.Equal([PadInput.Of(East)], _store.Resolve(Pad, 0, SystemId.Nes, null)[EmuControl.B]);
        _store.ResetScope(key);
        Assert.Equal([PadInput.Of(West)], _store.Resolve(Pad, 0, SystemId.Nes, null)[EmuControl.B]);
        _store.SetBinding(key, EmuControl.A, [PadInput.Of(North)]);
        _store.ResetAll();
        Assert.Equal([PadInput.Of(South)], _store.Resolve(Pad, 0, SystemId.Nes, null)[EmuControl.A]);
    }

    private RemapSession Remap(EmuControl control, bool add = false) =>
        new(_store, new(Pad, 0, MappingScope.ForSystem(SystemId.Snes)), SystemId.Snes, null, control, add, _raw);

    private IReadOnlyList<PadInput> Bound(EmuControl control) => _store.Resolve(Pad, 0, SystemId.Snes, null)[control];

    [Fact]
    public void Remaps_to_an_unused_button_at_once()
    {
        Assert.Equal(CaptureStatus.Bound, Remap(EmuControl.A).Capture(PadInput.Of(LeftStick)).Status);
        Assert.Equal([PadInput.Of(LeftStick)], Bound(EmuControl.A));
    }

    [Theory]
    [InlineData(ConflictChoice.Swap, South, East)]
    [InlineData(ConflictChoice.Both, South, South)]
    [InlineData(ConflictChoice.Cancel, East, South)]
    public void Offers_a_choice_when_the_button_is_taken(ConflictChoice choice, PadButton a, PadButton b)
    {
        var session = Remap(EmuControl.A);                 // SNES A is East, B is South
        var result = session.Capture(PadInput.Of(South));
        Assert.Equal(CaptureStatus.Conflict, result.Status);
        Assert.Equal([EmuControl.B], result.UsedBy);
        Assert.Equal([PadInput.Of(East)], Bound(EmuControl.A)); // nothing changes until they choose
        session.Resolve(choice);
        Assert.Equal([PadInput.Of(a)], Bound(EmuControl.A));
        Assert.Equal([PadInput.Of(b)], Bound(EmuControl.B));
    }

    [Fact]
    public void Swap_leaves_the_other_controls_remaining_bindings_alone()
    {
        Remap(EmuControl.B, add: true).Capture(PadInput.Of(RightStick));
        var session = Remap(EmuControl.A);
        session.Capture(PadInput.Of(South));
        session.Resolve(ConflictChoice.Swap);
        Assert.Equal([PadInput.Of(South)], Bound(EmuControl.A));
        Assert.Equal([PadInput.Of(RightStick), PadInput.Of(East)], Bound(EmuControl.B));
    }

    [Fact]
    public void Adding_keeps_the_old_button_and_both_work()
    {
        Remap(EmuControl.A, add: true).Capture(PadInput.Of(PadAxis.RightTrigger, 1));
        Assert.Equal([PadInput.Of(East), PadInput.Of(PadAxis.RightTrigger, 1)], Bound(EmuControl.A));
        _raw.Set(PadAxis.RightTrigger, 1f);
        Assert.True(Press(Mapper(SystemId.Snes)).Button(0, EmuButton.A));
        _raw.Set(PadAxis.RightTrigger, 0f);
        _raw.Set(East, true);
        Assert.True(Press(Mapper(SystemId.Snes)).Button(0, EmuButton.A));
    }

    [Fact]
    public void A_button_already_held_when_capture_opens_is_ignored_until_released()
    {
        _raw.Set(North, true);
        var session = Remap(EmuControl.A);
        Assert.Null(session.Poll(_raw));
        _raw.Set(North, false);
        Assert.Null(session.Poll(_raw));
        _raw.Set(LeftStick, true);
        Assert.Equal(CaptureStatus.Bound, session.Poll(_raw)!.Status);
        Assert.Equal([PadInput.Of(LeftStick)], Bound(EmuControl.A));
    }

    [Fact]
    public void Capture_sees_triggers_and_stick_directions_but_not_drift()
    {
        var session = Remap(EmuControl.L);
        _raw.Set(PadAxis.RightX, 0.3f);
        Assert.Null(session.Poll(_raw));
        _raw.Set(PadAxis.RightX, 0.9f);
        session.Poll(_raw);
        Assert.Equal([PadInput.Of(PadAxis.RightX, 1)], Bound(EmuControl.L));
        Assert.True(Press(Mapper(SystemId.Snes)).Button(0, EmuButton.L));
    }

    [Fact]
    public void Dead_zone_sensitivity_and_inversion_shape_the_stick()
    {
        var key = new MappingKey(Pad, 0, MappingScope.ForSystem(SystemId.N64));
        _store.Change(key, s => s with { LeftDeadZone = 0.2f });
        _raw.Set(PadAxis.LeftX, 0.19f);
        Assert.Equal(0, Press(Mapper(SystemId.N64)).Stick(0).X);
        _raw.Set(PadAxis.LeftX, 0.6f);                         // halfway between the dead zone and the edge
        Assert.InRange(Press(Mapper(SystemId.N64)).Stick(0).X, 16_300, 16_460);
        _store.Change(key, s => s with { LeftSensitivity = 2f });
        Assert.InRange(Press(Mapper(SystemId.N64)).Stick(0).X, 32_700, 32_767);
        _store.Change(key, s => s with { InvertLeftX = true });
        Assert.InRange(Press(Mapper(SystemId.N64)).Stick(0).X, -32_767, -32_700);
    }

    [Fact]
    public void Trigger_threshold_is_respected()
    {
        _raw.Set(PadAxis.LeftTrigger, 0.4f);
        Assert.True(Press(Mapper(SystemId.N64)).Button(0, EmuButton.Z));
        _store.Change(new(Pad, 0, MappingScope.Default), s => s with { TriggerThreshold = 0.5f });
        Assert.False(Press(Mapper(SystemId.N64)).Button(0, EmuButton.Z));
    }

    [Fact]
    public void Turbo_presses_repeatedly_while_held()
    {
        _store.Change(new(Pad, 0, MappingScope.Default), s => s with { Turbo = [EmuControl.A] });
        _raw.Set(South, true);
        var mapper = Mapper(SystemId.Nes);
        var seen = Enumerable.Range(0, 60).Select(_ => Press(mapper).Button(0, EmuButton.A)).ToList();
        int presses = seen.Zip(seen.Skip(1)).Count(p => !p.First && p.Second);
        Assert.InRange(presses, 12, 16);
        Assert.True(seen[0]);
    }

    [Fact]
    public void Back_and_Start_together_pause_at_once_and_only_once()
    {
        var mapper = Mapper(SystemId.Nes);
        _raw.Set(Back, true);
        Assert.False(Press(mapper, 1).PauseRequested);
        _raw.Set(Back, false); _raw.Set(Start, true);
        Assert.False(Press(mapper, 1).PauseRequested);
        _raw.Set(Back, true);
        Assert.True(Press(mapper).PauseRequested);
        Assert.False(Press(mapper, 1).PauseRequested);
    }

    [Fact]
    public void Another_pair_of_buttons_must_be_held_for_half_a_second()
    {
        _store.Change(new(Pad, 0, MappingScope.Default), s => s with { PauseChord = [PadInput.Of(LeftStick), PadInput.Of(RightStick)] });
        var mapper = Mapper(SystemId.Nes);
        _raw.Set(LeftStick, true); _raw.Set(RightStick, true);
        Assert.False(Press(mapper, 0.1).PauseRequested);
        Assert.False(Press(mapper, 0.39).PauseRequested);
        Assert.True(Press(mapper, 0.15).PauseRequested);
    }

    [Fact]
    public void Buttons_that_closed_the_menu_neither_reopen_it_nor_reach_the_game_until_released()
    {
        var mapper = Mapper(SystemId.Nes);
        mapper.Resume();
        _raw.Set(Back, true); _raw.Set(Start, true);
        Assert.False(Press(mapper).PauseRequested);
        _raw.Set(Back, false);
        Assert.False(Press(mapper).Button(0, EmuButton.Start));
        _raw.Set(Start, false);
        Press(mapper);
        _raw.Set(Start, true);
        Assert.True(Press(mapper).Button(0, EmuButton.Start));
        _raw.Set(Back, true);
        Assert.True(Press(mapper).PauseRequested);
    }

    [Fact]
    public void Guide_pauses_at_once()
    {
        _raw.Set(Guide, true);
        Assert.True(Press(Mapper(SystemId.Nes)).PauseRequested);
    }

    [Fact]
    public void Pause_shortcut_cannot_be_left_empty()
    {
        var key = new MappingKey(Pad, 0, MappingScope.Default);
        Assert.Throws<ArgumentException>(() => _store.Change(key, s => s with { PauseChord = [] }));
        _store.Change(key, s => s with { PauseChord = [PadInput.Of(LeftStick), PadInput.Of(RightStick)] });
        _raw.Set(LeftStick, true); _raw.Set(RightStick, true);
        var mapper = Mapper(SystemId.Nes);
        Press(mapper, 0.01);
        Assert.True(Press(mapper, 0.6).PauseRequested);
    }

    [Fact]
    public void Unplugging_releases_everything_and_asks_to_pause()
    {
        _raw.Set(South, true);
        _raw.Set(PadAxis.LeftX, 1f);
        var mapper = Press(Mapper(SystemId.N64));
        Assert.True(mapper.Button(0, EmuButton.A));
        mapper.Disconnect(0);
        Assert.True(mapper.PauseRequested);
        Assert.DoesNotContain(true, Enum.GetValues<EmuButton>().Select(b => mapper.Button(0, b)));
        Assert.Equal((0, 0), mapper.Stick(0));
    }

    [Fact]
    public void A_pause_request_lasts_one_frame_even_if_player_one_is_gone()
    {
        var mapper = Mapper(SystemId.Snes);
        mapper.Disconnect(0);
        Assert.True(mapper.PauseRequested);
        mapper.BeginFrame();
        mapper.Update(1, _raw, _now);
        Assert.False(mapper.PauseRequested);
    }

    [Fact]
    public void A_game_can_turn_off_what_its_system_turned_on()
    {
        var system = new MappingKey(Pad, 0, MappingScope.ForSystem(SystemId.N64));
        var game = new MappingKey(Pad, 0, MappingScope.ForGame("g"));
        PadSettings Now() => _store.Resolve(Pad, 0, SystemId.N64, "g").Settings;
        _store.Change(system, s => s with { InvertLeftY = true, LeftDeadZone = 0.4f }, Now());
        _store.Change(game, s => s with { InvertLeftY = false, LeftDeadZone = 0.15f }, Now());
        Assert.False(Now().InvertLeftY);
        Assert.Equal(0.15f, Now().LeftDeadZone);
        Assert.True(_store.Resolve(Pad, 0, SystemId.N64, "other").Settings.InvertLeftY);
    }

    [Fact]
    public void Capturing_a_pause_shortcut_takes_everything_held_together()
    {
        _raw.Set(South, true);
        var capture = new ChordCapture(_raw);
        Assert.Null(capture.Poll(_raw)); // still holding the button that opened this
        _raw.Set(South, false);
        Assert.Null(capture.Poll(_raw));
        _raw.Set(LeftStick, true);
        Assert.Null(capture.Poll(_raw));
        _raw.Set(RightStick, true);
        Assert.Null(capture.Poll(_raw));
        _raw.Set(LeftStick, false);
        Assert.Equal([PadInput.Of(LeftStick), PadInput.Of(RightStick)], capture.Poll(_raw)!);
    }

    [Fact]
    public void Keyboard_keys_work_like_buttons()
    {
        _store.SetBinding(new(Pad, 0, MappingScope.Default), EmuControl.A, [PadInput.Key("X")]);
        _raw.SetKey("X", true);
        Assert.True(Press(Mapper(SystemId.Nes)).Button(0, EmuButton.A));
    }
}
