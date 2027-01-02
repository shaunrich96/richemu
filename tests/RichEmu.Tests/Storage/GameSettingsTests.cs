using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Storage;

public sealed class GameSettingsTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly GameSettingsStore _store;
    public GameSettingsTests() => _store = new GameSettingsStore(Path.Combine(_folder.Path, "games"));
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_game_without_choices_follows_the_general_settings()
    {
        var general = new AppSettings { Smooth = true, Filter = ScreenFilter.Crt, Ps2Scale = 3 };
        Assert.Equal(general, general.For(SystemId.Ps2, _store.Load("game")));
    }

    [Fact]
    public void A_games_own_choices_win_and_the_rest_still_follows()
    {
        Assert.True(_store.Change("one", s => s with { Filter = ScreenFilter.Off, Detail = 4 }));
        Assert.True(_store.Change("one", s => s with { Smooth = false }));
        var general = new AppSettings { Smooth = true, Filter = ScreenFilter.Crt, Scale = ScaleMode.Stretch };
        Assert.Equal(general with { Filter = ScreenFilter.Off, Smooth = false, Ps2Scale = 4 }, general.For(SystemId.Ps2, _store.Load("one")));
        Assert.Equal(general, general.For(SystemId.Ps2, _store.Load("two")));
    }

    [Fact]
    public void Taking_back_every_choice_leaves_no_file()
    {
        Assert.True(_store.Change("one", s => s)); // not even the folder exists yet
        _store.Change("one", s => s with { Smooth = true, Detail = 2 });
        Assert.Equal(2, _store.Load("one").WithPicture(new()).Detail);
        Assert.Single(Directory.GetFiles(Path.Combine(_folder.Path, "games")));
        _store.Change("one", _ => new());
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder.Path, "games")));
    }

    [Fact]
    public void A_damaged_file_counts_as_no_choices()
    {
        Directory.CreateDirectory(Path.Combine(_folder.Path, "games"));
        File.WriteAllText(Path.Combine(_folder.Path, "games", "one.json"), "{ \"Filter\": \"Nonsense\" }");
        Assert.Equal(new GameSettings(), _store.Load("one"));
    }

    [Fact]
    public void Every_console_with_a_detail_setting_can_have_it_changed()
    {
        foreach (var system in Enum.GetValues<SystemId>())
            if (new AppSettings().DetailFor(system) is not null) Assert.Equal(3, new AppSettings().WithDetail(system, 3).DetailFor(system));
    }
}
