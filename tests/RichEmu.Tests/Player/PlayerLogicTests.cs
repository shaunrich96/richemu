using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using RichEmu.Player;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Player;

public class PlayerLogicTests
{
    [Theory]
    [InlineData(ScaleMode.Fit, 240, 0, 1440, 1080)]
    [InlineData(ScaleMode.WholePixels, 363, 92, 1195, 896)]
    [InlineData(ScaleMode.Stretch, 0, 0, 1920, 1080)]
    public void Picture_is_placed_correctly_on_a_1080p_screen(ScaleMode mode, float x, float y, float width, float height)
    {
        var area = VideoLayout.Place(256, 224, 4 / 3.0, 1920, 1080, mode);
        Assert.Equal(new Area(x, y, width, height), area with { X = MathF.Round(area.X) });
    }

    [Fact]
    public void Wide_pictures_get_bars_above_and_below_and_small_windows_still_work()
    {
        var psp = VideoLayout.Place(480, 272, 480 / 272.0, 1200, 1000, ScaleMode.Fit);
        Assert.Equal((0f, 1200f, 680f, 160f), (psp.X, psp.Width, psp.Height, psp.Y));
        Assert.InRange(VideoLayout.Place(256, 224, 4 / 3.0, 200, 100, ScaleMode.WholePixels).Height, 99, 100);
    }

    [Fact]
    public void A_slow_computer_gets_fewer_early_frames_and_the_player_can_try_again()
    {
        var limit = new ResponseLimit();
        bool Play(double share, int early) { bool lowered = false; for (int i = 0; i < 240; i++) lowered |= limit.TooSlow(i == 50 ? 30 : share, early); return lowered; }
        Assert.False(Play(0.4, 2)); // even with one long hitch
        Assert.Equal(2, limit.Allowed);
        Assert.True(Play(0.9, 2));
        Assert.Equal(1, limit.Allowed);
        Assert.False(Play(0.6, 1));
        Assert.True(Play(0.8, 1));
        Assert.Equal(0, limit.Allowed);
        limit.Restart();
        Assert.Equal(2, limit.Allowed);
    }

    private readonly RawPad _pad = new();
    private TimeSpan _now;
    private List<MenuCommand> Step(MenuNavigator nav, double seconds = 1 / 60.0) { _now += TimeSpan.FromSeconds(seconds); return [.. nav.Update([_pad], _now)]; }

    [Fact]
    public void The_button_that_opened_the_menu_does_nothing_until_released()
    {
        var nav = new MenuNavigator();
        _pad.Set(PadButton.South, true);
        Assert.Empty(Step(nav));
        _pad.Set(PadButton.South, false);
        Assert.Empty(Step(nav));
        _pad.Set(PadButton.South, true);
        Assert.Equal([MenuCommand.Accept], Step(nav));
        Assert.Empty(Step(nav, 2)); // accept never repeats
    }

    [Fact]
    public void Back_and_Start_together_go_back_like_escape()
    {
        var nav = new MenuNavigator();
        _pad.Set(PadButton.Back, true); _pad.Set(PadButton.Start, true);
        Assert.Empty(Step(nav)); // still held from opening the menu
        _pad.Set(PadButton.Back, false);
        Assert.Empty(Step(nav));
        _pad.Set(PadButton.Back, true);
        Assert.Equal([MenuCommand.Back], Step(nav));
        Assert.Empty(Step(nav, 2));
    }

    [Fact]
    public void Holding_a_direction_repeats()
    {
        var nav = new MenuNavigator();
        Step(nav);
        _pad.Set(PadAxis.LeftY, 1f);
        int count = Enumerable.Range(0, 60).Sum(_ => Step(nav).Count(c => c == MenuCommand.Down));
        Assert.InRange(count, 6, 8);
    }

    [Fact]
    public void Selection_wraps_and_skips_disabled_entries()
    {
        string chosen = "";
        MenuItem Item(string name, bool enabled = true) => new(name) { Enabled = enabled, Select = () => chosen = name };
        var menu = new Menu();
        menu.Open(() => new MenuPage("Test", [Item("a"), Item("b", false), Item("c")]));
        menu.Handle(MenuCommand.Down);
        menu.Handle(MenuCommand.Accept);
        Assert.Equal("c", chosen);
        menu.Handle(MenuCommand.Down);
        menu.Handle(MenuCommand.Accept);
        Assert.Equal("a", chosen);
        menu.Handle(MenuCommand.Back);
        Assert.False(menu.IsOpen);
    }

    [Fact]
    public void Keyboard_has_its_own_layout_and_escape_pauses_at_once()
    {
        using var folder = new TempFolder();
        var store = new MappingStore(Path.Combine(folder.Path, "c.json"));
        foreach (var system in Enum.GetValues<SystemId>())
        {
            var profile = store.Resolve(MappingStore.Keyboard, 0, system, null);
            Assert.All(profile.Controls, c => Assert.NotEmpty(profile[c]));
            var keys = profile.Controls.SelectMany(c => profile[c]).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }
        var mapper = new InputMapper(_ => store.Resolve(MappingStore.Keyboard, 0, SystemId.N64, null));
        var keyboard = new RawPad();
        keyboard.SetKey("X", true); keyboard.SetKey("Left", true);
        mapper.BeginFrame();
        mapper.Update(0, keyboard, TimeSpan.Zero);
        Assert.True(mapper.Button(0, EmuButton.A));
        Assert.Equal(-32767, new CombinedInput(new Held(), mapper).Stick(0).X);
        Assert.False(mapper.PauseRequested);
        keyboard.SetKey("Escape", true);
        mapper.Update(0, keyboard, TimeSpan.Zero);
        Assert.True(mapper.PauseRequested);
    }

    [Fact]
    public void Logo_is_made_of_clean_bars()
    {
        Assert.InRange(Logo.Width, 70, 100);
        Assert.Equal(18, Logo.Height);
        Assert.All(Logo.Bars, b => Assert.True(b.X >= 0 && b.Width > 0 && b.X + b.Width <= Logo.Width && b.Y + b.Height <= Logo.Height));
        Assert.Equal(0xFF39FF14, Logo.Color);
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_damaged_file()
    {
        using var folder = new TempFolder();
        string path = Path.Combine(folder.Path, "settings.json");
        new AppSettings { Volume = 40, Scale = ScaleMode.WholePixels }.Save(path);
        Assert.Equal((40, ScaleMode.WholePixels), (AppSettings.Load(path).Volume, AppSettings.Load(path).Scale));
        File.WriteAllText(path, "{");
        Assert.Equal(new AppSettings(), AppSettings.Load(path));
    }
}
