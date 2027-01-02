using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Native;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>Playing one game together with people nearby, each on their own device.</summary>
public sealed partial class LibraryView
{
    private IDisposable? _lobby;
    private IDirectWifi? _directWifi; // kept while the game runs, because it holds the connection

    private static string DefaultPlayerName => Device.Name;
    private string PlayerName => AppSettings.Load(_paths.Settings).PlayerName is { Length: > 0 } name ? name : DefaultPlayerName;

    /// <summary>Called whenever a panel closes or is replaced.</summary>
    private void StopLooking()
    {
        _lobby?.Dispose();
        _lobby = null;
        if (_playing) return;
        _directWifi?.Dispose();
        _directWifi = null;
    }

    /// <summary>Runs something on the window's thread, unless the panel it belongs to has gone.</summary>
    private void While(IDisposable lobby, Action action) => Dispatcher.UIThread.Post(() => { if (_lobby == lobby) action(); });

    private Control NameField()
    {
        var box = new TextBox { Text = PlayerName, MaxLength = 24 };
        box.LostFocus += (_, _) =>
        {
            string name = (box.Text ?? "").Trim();
            var settings = AppSettings.Load(_paths.Settings);
            if (name == PlayerName) return;
            if (!(settings with { PlayerName = name == DefaultPlayerName ? "" : name }).Save(_paths.Settings)) SayBriefly("Your name could not be saved");
        };
        return Field("Your name, as others see it", box);
    }

    // ---- offering a game

    private async void HostGame(Game game)
    {
        if (_playing) return;
        if (!File.Exists(game.Path)) { _db.SetMissing(game.Id, true); Reload(); Locate(game); return; }
        if (await EngineOf(game.System) is not { } engine) return;
        var people = new StackPanel { Spacing = 6 };
        var start = new Button();
        var wifi = Note("");
        var lobby = new HostLobby(new Beacon(0, PlayerName, game.Title, game.System, Beacon.GameKey(game.Id), engine, 1, (byte)CoopGames.Players(game.System)));
        start = Flat("play", "Start", () => Begin());
        start.IsEnabled = false;
        var question = new StackPanel { Spacing = 8, IsVisible = false };
        OpenOverlay("Play together",
            new TextBlock { Text = game.Title, FontSize = 22, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
            Note("On the other device, open RichEMU and choose Join a nearby game. They need their own copy of this game."),
            Head("Players"), people, question, start, wifi,
            Note((Device.IsPhone ? "" : "If Windows asks whether RichEMU may use your network, allow it. ") + "Your progress is saved on this device."),
            Flat("plain", "Cancel", CloseOverlay));
        _lobby = lobby;
        void Fill()
        {
            people.Children.Clear();
            people.Children.Add(new TextBlock { Text = $"{lobby.Beacon.HostName} (you)", FontSize = 19 });
            foreach (string name in lobby.Guests) people.Children.Add(new TextBlock { Text = name, FontSize = 19 });
            for (int i = lobby.Guests.Count + 1; i < lobby.Beacon.MaxPlayers; i++) people.Children.Add(new TextBlock { Text = i == lobby.Guests.Count + 1 ? "Waiting for someone to join" : "Free place", FontSize = 19, Foreground = Brush(Look.Soft) });
            bool ready = lobby.Guests.Count > 0;
            if (ready && !start.IsEnabled) Dispatcher.UIThread.Post(() => start.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            start.IsEnabled = ready;
        }
        lobby.Changed += () => While(lobby, Fill);
        Fill();

        _directWifi = DirectWifi.Create();
        ShowWifi(wifi, _directWifi, lobby, "Devices on the same network and devices within Wi-Fi range can find this game.");
        _directWifi?.Announce(lobby.Beacon.ToBytes(), name => Ask(name));

        // Anyone within range could try to connect over Wi-Fi, so that is never accepted without asking.
        Task<bool> Ask(string name)
        {
            var answer = new TaskCompletionSource<bool>();
            if (_lobby != lobby) return Task.FromResult(false);
            void Reply(bool yes) { question.IsVisible = false; question.Children.Clear(); answer.TrySetResult(yes); }
            question.Children.Clear();
            question.Children.AddRange([new TextBlock { Text = $"{Beacon.Clean(name)} wants to connect over Wi-Fi.", FontSize = 19, TextWrapping = TextWrapping.Wrap },
                Flat("play", "Let them in", () => Reply(true)), Flat("plain", "Not now", () => Reply(false))]);
            question.IsVisible = true;
            (question.Children[1] as Button)!.Focus(NavigationMethod.Directional);
            return answer.Task;
        }

        async void Begin()
        {
            start.IsEnabled = false;
            var settings = AppSettings.Load(_paths.Settings).For(game.System, new GameSettingsStore(_paths.GameSettings).Load(game.Id));
            var ready = await lobby.StartAsync(new CoopOptions(settings.N64Scale, settings.SnesAccurate, settings.GenesisSixButtons));
            if (_lobby != lobby) return;
            if (ready is null) { Fill(); return; }
            await PlayTogether(game, ready);
        }
    }

    // ---- joining one

    private async void JoinGame()
    {
        if (_playing) return;
        var engines = new Dictionary<SystemId, ulong>();
        foreach (var system in Enum.GetValues<SystemId>().Where(s => CoopGames.Supports(s) && CoreFactory.Available(s))) if (await EngineOf(system) is { } key) engines[system] = key;
        var mine = _all.Where(g => CoopGames.Supports(g.System) && !g.Missing).GroupBy(g => Beacon.GameKey(g.Id)).ToDictionary(g => g.Key, g => g.First());
        var list = new StackPanel { Spacing = 6 };
        var status = Note("");
        var wifi = Note("");
        var name = NameField();
        var finder = new GameFinder(PlayerName);
        OpenOverlay("Nearby games", status, list, wifi, name,
            Note(Device.IsPhone ? "Phones can play together with other phones, and PCs with other PCs." : "If Windows asks whether RichEMU may use your network, allow it."),
            Flat("plain", "Close", CloseOverlay));
        _lobby = finder;
        ulong chosen = 0;
        string? problem = null;
        List<(NearbyGame, ulong)> shown = [];

        void Fill()
        {
            var games = finder.Games;
            var host = games.FirstOrDefault(g => g.Beacon.Id == chosen)?.Beacon.HostName ?? "the host";
            status.Text = problem ?? finder.State switch
            {
                JoinState.Joining => $"Joining {host}...",
                JoinState.Waiting => $"You're in. Waiting for {host} to start.",
                JoinState.Full => "That game is full.",
                JoinState.Lost => "That game is no longer there.",
                _ => games.Count == 0 ? "Looking for games. On the other device, pick a game and choose Play with someone nearby." : "Choose a game to join.",
            };
            List<(NearbyGame, ulong)> now = [.. games.Select(g => (g with { Address = null }, chosen))];
            if (now.SequenceEqual(shown)) return;
            bool first = shown.Count == 0;
            shown = now;
            ulong? focused = (FocusManager?.GetFocusedElement() as Button)?.Tag as ulong?;
            // Until now there was nothing to press, so the name has the focus. Take it from there, but not from someone who is typing.
            if (first && name.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { IsFocused: true } box && box.Text == PlayerName) focused = games[0].Beacon.Id;
            bool hadFocus = list.IsKeyboardFocusWithin || focused is not null;
            list.Children.Clear();
            foreach (var game in games)
            {
                var b = game.Beacon;
                string? cant = !mine.ContainsKey(b.Game) ? "You don't have this exact game in your library"
                    : !engines.TryGetValue(b.System, out ulong engine) || engine != b.Engine ? "Update RichEMU on both devices to play together"
                    : b.Players >= b.MaxPlayers && b.Id != chosen ? "Full" : null;
                var row = Flat("plain", new StackPanel { Children =
                {
                    new TextBlock { Text = b.Title, FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = $"{b.HostName}, {ControlNames.Of(b.System)}{(game.Address is null ? ", over Wi-Fi" : "")}", FontSize = 16, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = cant ?? (b.Id == chosen ? "Joined. Press again to leave" : $"{b.Players} of {b.MaxPlayers} players"), FontSize = 16, TextWrapping = TextWrapping.Wrap },
                } }, () => { if (cant is null) Choose(game); });
                row.Tag = b.Id;
                list.Children.Add(row);
                if (hadFocus && focused == b.Id) Dispatcher.UIThread.Post(() => row.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            }
        }

        async void Choose(NearbyGame game)
        {
            problem = null;
            if (chosen == game.Beacon.Id) { chosen = 0; finder.Leave(); Fill(); return; }
            if (chosen != 0) finder.Leave();
            chosen = game.Beacon.Id;
            if (game.Address is null && game.WifiId is { } device)
            {
                problem = $"Connecting to {game.Beacon.HostName} over Wi-Fi. They need to let you in on their device.";
                Fill();
                try
                {
                    var address = await _directWifi!.ConnectAsync(device);
                    if (_lobby != finder || chosen != game.Beacon.Id) return;
                    finder.WifiConnected(chosen, address);
                    problem = null;
                }
                catch (EmulationException e) { if (_lobby == finder) { (problem, chosen) = (e.Message, 0); Fill(); } return; }
            }
            finder.Join(chosen);
        }

        finder.Changed += () => While(finder, () => { if (finder.State is JoinState.Full or JoinState.Lost or JoinState.Looking && problem is null) chosen = 0; Fill(); });
        finder.Started += start => While(finder, async () => { if (mine.GetValueOrDefault(finder.Games.FirstOrDefault(g => g.Beacon.Id == chosen)?.Beacon.Game ?? 0) is { } game) await PlayTogether(game, start); });
        Fill();
        _directWifi = DirectWifi.Create();
        ShowWifi(wifi, _directWifi, finder, "Looking on your network and for devices within Wi-Fi range.");
        _directWifi?.Look((device, beacon) => While(finder, () => finder.WifiHeard(device, beacon is null ? null : Beacon.Parse(beacon))));
    }

    private void ShowWifi(TextBlock note, IDirectWifi? wifi, IDisposable lobby, string both)
    {
        void Fill() => note.Text = wifi is null ? "Only devices on the same network can be found."
            : wifi.Problem is { } problem ? $"Only devices on the same network can be found. {problem}" : both;
        if (wifi is not null) wifi.Changed += () => While(lobby, Fill);
        Fill();
    }

    private async Task PlayTogether(Game game, CoopStart start)
    {
        bool windowed = Environment.GetEnvironmentVariable("RICHEMU_TEST_WINDOWED") == "1";
        var playing = Launch(["--play", game.Id, "--coop", start.ToArgument(), .. windowed ? ["--windowed"] : Array.Empty<string>()], $"Playing {game.Title} together");
        CloseOverlay(); // the game is running by now, which keeps the Wi-Fi connection open
        await playing;
        StopLooking();
        Reload();
        FocusSelected();
    }

    private readonly Dictionary<string, ulong> _engineKeys = [];
    private async Task<ulong?> EngineOf(SystemId system)
    {
        string file = CoreFactory.LibraryFor(system);
        if (_engineKeys.TryGetValue(file, out ulong known)) return known;
        try { return _engineKeys[file] = await Task.Run(() => Beacon.EngineKey(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("The game engine could not be read. " + e.Message); return null; }
    }
}
