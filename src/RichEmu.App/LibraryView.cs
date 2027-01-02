using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RichEmu.Achievements;
using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Native;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>The whole library. On a computer it fills a window, on a phone the screen.</summary>
public sealed partial class LibraryView : UserControl
{
    private enum Shelf { All, Recent, Favorites, Collection }

    /// <summary>Set when a desktop shortcut's game has moved, so the library opens on it.</summary>
    public static string? StartWithMissing { get; set; }
    /// <summary>Set when a game on a phone's home screen was chosen.</summary>
    public static string? StartWithGame { get; set; }

    private readonly AppPaths _paths = AppPaths.Default;
    private readonly LibraryDb _db;
    private readonly LibraryScanner _scanner;
    private readonly MetadataService _metadata;
    private readonly Pictures _pictures = new();
    private PadDriver? _pads;
    private readonly CancellationTokenSource _closing = new();

    private readonly StackPanel _rail = new() { Spacing = 2 };
    private readonly ListBox _rows = new() { Background = Brushes.Transparent, Padding = new Thickness(18, 4, 6, 24) };
    private readonly ContentControl _details = new();
    private readonly Panel _overlay = new() { IsVisible = false };
    private readonly TextBox _search = new() { Width = 260, Height = 42, FontSize = 17, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _heading = new() { FontSize = 40, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Panel _middle = new();
    private readonly Grid _top = new(), _layout = new();
    private readonly ScrollViewer _railHost = new(), _side = new();

    private IReadOnlyList<Game> _all = [];
    private List<Game> _shown = [];
    private Shelf _shelf = Shelf.All;
    private SystemId? _system;
    private Game? _selected;
    private int _columns = 1;
    private bool _playing, _fetching;
    private IInputElement? _focusBeforeOverlay;

    public LibraryView()
    {
        (FontFamily, FontSize) = (LibraryApp.Condensed, 17);
        _db = new LibraryDb(_paths.Library);
        _scanner = new LibraryScanner(_db, _paths.Art);
        _metadata = new MetadataService(_paths.Art, Program.Version);
        XYFocus.SetNavigationModes(this, XYFocusNavigationModes.Enabled);

        _rows.ItemTemplate = new FuncDataTemplate<Game[]>((row, _) => BuildRow(row));
        _rows.Styles.Add(new Style(s => s.OfType<ListBoxItem>())
        {
            Setters = { new Setter(PaddingProperty, new Thickness(0)), new Setter(FocusableProperty, false), new Setter(BackgroundProperty, Brushes.Transparent) },
        });
        // The list only arranges rows; the games in it are what react to the pointer.
        foreach (string state in new[] { ":pointerover", ":selected", ":pressed" })
            _rows.Styles.Add(new Style(s => s.OfType<ListBoxItem>().Class(state).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>())
                { Setters = { new Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, Brushes.Transparent) } });
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows, ScrollBarVisibility.Disabled);
        _rows.SizeChanged += (_, e) => { if (!_compact) _search.Width = e.NewSize.Width < 560 ? 170 : 260; int columns = Columns(e.NewSize.Width); if (columns != _columns) { _columns = columns; FillRows(); } };
        _search.PlaceholderText = "Search";
        _search.TextChanged += (_, _) => Refresh();
        Avalonia.Automation.AutomationProperties.SetName(_search, "Search your games");

        // The name and status give way first when the window is narrow; the search box never covers them.
        _heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.Margin = new Thickness(18, 10, 18, 0);
        _top.Children.AddRange([_openRail, _heading, _status, _search]);
        DockPanel.SetDock(_top, Dock.Top);
        var order = OrderBar();
        DockPanel.SetDock(order, Dock.Top);
        var center = new DockPanel { Children = { _top, order, _middle } };
        (_railHost.Content, _side.Content) = (_rail, _details);
        Grid.SetColumn(center, 1);
        _layout.Children.AddRange([center, _shade, _railHost, _side]);
        Content = new Panel { Children = { _layout, _overlay, _browser } };
        PrepareCompact();

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AttachedToVisualTree += async (_, _) =>
        {
            if (_opened) return;
            _opened = true;
            try { _pads = Device.Pads(this); if (_pads is not null) _pads.PadsChanged += ShowStatus; }
            catch (DllNotFoundException) { } // keyboard and mouse still work
            if (StartWithMissing is { } missing) { _db.SetMissing(missing, true); Reload(); _selected = _all.FirstOrDefault(g => g.Id == missing); ShowDetails(); SayBriefly($"{_selected?.Title} has moved. Choose Find the file."); }
            FocusSelected();
            PlayWanted();
            RunTestScript();
            _ = KeepUpdatedAsync();
            _ = KeepSavesAsync();
            await ScanAsync();
        };
        // Whatever goes wrong in the background is shown, never fatal: the library must stay open.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            SayBriefly("Something went wrong. " + e.Exception.Message);
        };
        Reload();
    }

    private bool _opened, _shut;

    /// <summary>Stops everything in the background. Call when the library closes.</summary>
    public void Shut()
    {
        if (_shut) return;
        _shut = true;
        _closing.Cancel();
        StopLooking();
        foreach (var part in new IDisposable?[] { _directWifi, _pads, _account, _updates, _patchCollection, _packs, _metadata, _db }) part?.Dispose();
    }

    private TopLevel? Top => TopLevel.GetTopLevel(this);
    private IFocusManager? FocusManager => Top?.FocusManager;

    private static int Columns(double width) => Math.Max(1, (int)((width - 28) / GameTile.Pitch));
    private static SolidColorBrush Brush(Color color, double opacity = 1) => new(color, opacity);

    // ---- what is shown

    private void Reload()
    {
        _all = _db.Games();
        _collections = _db.Collections();
        if (_selected is not null) _selected = _all.FirstOrDefault(g => g.Id == _selected.Id);
        Refresh();
    }

    private void Refresh()
    {
        string[] words = (_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<Game> games = _shelf switch
        {
            Shelf.Recent => _all.Where(g => g.LastPlayed is not null).Sorted(GameOrder.RecentlyPlayed).Take(40),
            Shelf.Favorites => _all.Where(g => g.Favorite).Sorted(_order),
            Shelf.Collection => _all.Where(g => Current?.Games.Contains(g.Id) == true).Sorted(_order),
            _ => _all.Where(g => _system is null || g.System == _system).Sorted(_order),
        };
        _shown = [.. games.Where(g => words.All(w => g.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)))];
        if (_selected is null || !_shown.Contains(_selected)) _selected = _shown.FirstOrDefault();
        ApplyTheme();
        BuildRail();
        FillRows();
        ShowDetails();
        ShowStatus();
    }

    private void ApplyTheme()
    {
        Background = Brush(Look.Room);
        Foreground = Brush(Look.Ink);
        _status.Foreground = Brush(Look.Soft);
        Styles.Clear();
        void Rule(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object Value)[] values)
        {
            var style = new Style(selector);
            foreach (var (property, value) in values) style.Setters.Add(new Setter(property, value));
            Styles.Add(style);
        }
        void Presenter(string name, string state, Color background, Color ink) => Rule(
            s => s.OfType<Button>().Class(name).Class(state).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>(),
            (Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, Brush(background)), (Avalonia.Controls.Presenters.ContentPresenter.ForegroundProperty, Brush(ink)));
        var hover = Color.FromArgb(0x24, Look.Ink.R, Look.Ink.G, Look.Ink.B);
        foreach (string name in new[] { "tile", "plain" })
        {
            Rule(s => s.OfType<Button>().Class(name), (ForegroundProperty, Brush(Look.Ink)));
            Presenter(name, ":pointerover", hover, Look.Ink);
            if (name != "tile") Presenter(name, ":focus", Look.Accent, Look.OnAccent);
        }
        Presenter("tile", "selected", hover, Look.Ink);
        // A glowing edge, so the artwork itself stays the brightest thing in the tile.
        Presenter("tile", ":focus", Look.Room, Look.Accent);
        Rule(s => s.OfType<Button>().Class("tile").Class(":focus").Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>(),
            (Avalonia.Controls.Presenters.ContentPresenter.BorderBrushProperty, Brush(Look.Accent)),
            (EffectProperty, new DropShadowEffect { Color = Look.Accent, OffsetX = 0, OffsetY = 0, BlurRadius = 18, Opacity = 0.55 }));
        Rule(s => s.OfType<Button>().Class("rail"), (ForegroundProperty, Brush(Look.Ink, 0.72)));
        Presenter("rail", ":pointerover", Color.FromArgb(0x1E, 255, 255, 255), Look.Ink);
        Presenter("rail", "current", Look.Raised, Look.Accent);
        Presenter("rail", ":focus", Look.Accent, Look.OnAccent);
        Rule(s => s.OfType<Button>().Class("play"), (BackgroundProperty, Brush(Look.Accent)), (ForegroundProperty, Brush(Look.OnAccent)));
        Presenter("play", ":pointerover", Look.Accent, Look.OnAccent);
        Presenter("play", ":focus", Look.Ink, Look.OnAccent);
    }

    private void BuildRail()
    {
        _rail.Children.Clear();
        _rail.Children.Add(new LogoView(2) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(20, 30, 0, 30) });
        void Entry(string name, int count, bool current, Action choose)
        {
            var text = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = name, FontSize = 21, TextTrimming = TextTrimming.CharacterEllipsis } } };
            var number = new TextBlock { Text = count.ToString(), FontSize = 16, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(number, 1);
            text.Children.Add(number);
            var button = Flat("rail", text, choose);
            button.Tag = name;
            if (current) button.Classes.Add("current");
            Avalonia.Automation.AutomationProperties.SetName(button, $"{name}, {count} games");
            _rail.Children.Add(button);
        }
        void Choose(Shelf shelf, SystemId? system) { CloseDrawers(); (_shelf, _system, _selected) = (shelf, system, null); string? name = (FocusManager?.GetFocusedElement() as Button)?.Tag as string; Refresh(); _rail.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, name))?.Focus(); }
        Entry("All games", _all.Count, _shelf == Shelf.All && _system is null, () => Choose(Shelf.All, null));
        Entry("Recently played", Math.Min(40, _all.Count(g => g.LastPlayed is not null)), _shelf == Shelf.Recent, () => Choose(Shelf.Recent, null));
        Entry("Favorites", _all.Count(g => g.Favorite), _shelf == Shelf.Favorites, () => Choose(Shelf.Favorites, null));
        void Tool(string name, Action open) { var b = Flat("rail", new TextBlock { Text = name, FontSize = 19 }, open); b.Tag = name; _rail.Children.Add(b); }
        _rail.Children.Add(new Border { Height = 18 });
        foreach (var collection in _collections)
            Entry(collection.Name, _all.Count(g => collection.Games.Contains(g.Id)), Current?.Id == collection.Id, () => { _collection = collection.Id; Choose(Shelf.Collection, null); });
        Tool("New collection", NewCollection);
        _rail.Children.Add(new Border { Height = 18 });
        // A system that this device can't play is only listed if its games are in the library.
        foreach (var system in Enum.GetValues<SystemId>().Where(s => CoreFactory.Available(s) || _all.Any(g => g.System == s)))
            Entry(ControlNames.Of(system), _all.Count(g => g.System == system), _shelf == Shelf.All && _system == system, () => Choose(Shelf.All, system));
        _rail.Children.Add(new Border { Height = 18 });
        Tool("Join a nearby game", JoinGame);
        Tool("Controls", () => _ = Launch(["--controls"], null));
        Tool("Settings", ShowSettings);
        if (_saveConflicts.Count > 0) Tool(SaveChoiceButton, ShowSaveConflicts);
        if (_updateReady is not null) Tool(UpdateButton, InstallUpdate);
    }

    private void FillRows()
    {
        _heading.Text = _shelf switch { Shelf.Recent => "Recently played", Shelf.Favorites => "Favorites", Shelf.Collection => Current?.Name ?? "", _ => _system is { } s ? ControlNames.Of(s) : "All games" };
        ShowOrderBar();
        _middle.Children.Clear();
        if (_shown.Count == 0) { _middle.Children.Add(EmptyShelf()); return; }
        _rows.ItemsSource = _shown.Chunk(_columns).ToList();
        _middle.Children.Add(_rows);
    }

    private Control BuildRow(Game[]? row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = GameTile.Pitch - GameTile.ArtWidth - 16 };
        foreach (var game in row ?? [])
        {
            var tile = new GameTile(game, _metadata, _pictures);
            if (game.Id == _selected?.Id) tile.Classes.Add("selected");
            tile.GotFocus += (_, _) => Select(game);
            tile.Click += (_, _) => { if (_compact) OpenGame(game); else Play(game); };
            panel.Children.Add(tile);
        }
        return panel;
    }

    private Control EmptyShelf()
    {
        bool none = _all.Count == 0;
        string title = none ? "Add your games" : "Nothing here yet";
        string text = none ? $"Choose the folder that holds your games. RichEMU plays games for Nintendo, Sega{(Device.IsPhone ? " and Sony" : ", Sony and Microsoft")} consoles and handhelds. It reads the files and never changes them."
            : !string.IsNullOrWhiteSpace(_search.Text) ? "No game matches that search." : _shelf == Shelf.Favorites ? "Press Favorite on a game to keep it here."
            : _shelf == Shelf.Collection ? "Choose a game anywhere in your library, then Collections, to put it here."
            : _shelf == Shelf.Recent ? "Games you play will show up here." : $"No {_heading.Text} games were found in your folders.";
        var panel = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(26, 60, 0, 0) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 30, FontWeight = FontWeight.Bold });
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 25, FontSize = 18 });
        if (none || _shelf == Shelf.All && string.IsNullOrWhiteSpace(_search.Text)) panel.Children.Add(Flat("play", "Add a game folder", AddFolder));
        return panel;
    }

    private void Select(Game game)
    {
        if (_selected?.Id == game.Id && _details.Content is not null) return;
        _selected = game;
        foreach (var tile in _rows.GetVisualDescendants().OfType<GameTile>()) tile.Classes.Set("selected", tile.Game.Id == game.Id);
        ShowDetails();
    }

    private static Button Flat(string name, object content, Action action)
    {
        var button = new Button { Content = content is string text ? Device.Word(text) : content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = name == "play" ? HorizontalAlignment.Center : HorizontalAlignment.Stretch };
        if (name == "play") { button.FontSize = 20; button.FontWeight = FontWeight.Bold; }
        button.Classes.Add(name);
        button.Click += (_, _) => action();
        return button;
    }

    private void ShowDetails()
    {
        if (_selected is not { } game) { _details.Content = null; return; }
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(18, 26, 26, 30) };
        if (_compact) panel.Children.Add(CompactBack());
        TextBlock Text(string text, double size, bool soft = false) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.35, Foreground = Brush(soft ? Look.Soft : Look.Ink) };

        if (_metadata.BestArt(game.Id) is { } path)
        {
            var image = new Image { MaxHeight = 280, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform, Source = _pictures.Ready(path, 620) };
            if (image.Source is null) _ = Load();
            async Task Load() => image.Source = await _pictures.LoadAsync(path, 620);
            panel.Children.Add(image);
        }
        var title = Text(game.Title, 29);
        title.FontWeight = FontWeight.Bold;
        title.LineHeight = 33;
        panel.Children.Add(title);

        if (game.Missing)
        {
            panel.Children.Add(Text("This game's file is no longer where it was.", 17));
            panel.Children.Add(Flat("play", "Find the file", () => Locate(game)));
        }
        else if (!CoreFactory.Available(game.System)) panel.Children.Add(Text($"{ControlNames.Of(game.System)} games need RichEMU on a PC. Phones can't run them yet.", 17));
        else panel.Children.Add(Flat("play", "Play", () => Play(game)));
        var actions = new StackPanel
        {
            Margin = new Thickness(-16, 0, 0, 0),
            Children =
            {
                Flat("plain", Device.ShortcutLabel, () => CreateShortcut(game)),
                Flat("plain", game.Favorite ? "Remove from favorites" : "Favorite", () => { _db.SetFavorite(game.Id, !game.Favorite); Reload(); FocusSelected(); }),
                Flat("plain", "Settings for this game", () => ShowGameSettings(game)),
                Flat("plain", "Collections", () => ChooseCollections(game)),
                Flat("plain", "Edit details", () => EditDetails(game)),
                Flat("plain", "Fix a wrong match", () => FixMatch(game)),
            },
        };
        if (!game.Missing && CoreFactory.Available(game.System) && CoopGames.Supports(game.System)) actions.Children.Insert(0, Flat("plain", "Play with someone nearby", () => HostGame(game)));
        panel.Children.Add(actions);

        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*") };
        void Fact(string name, string value)
        {
            if (value.Length == 0) return;
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var (a, b) = (Text(name, 16, soft: true), Text(value, 16));
            (a.Margin, b.Margin) = (new Thickness(0, 2), new Thickness(0, 2));
            Grid.SetRow(a, row); Grid.SetRow(b, row); Grid.SetColumn(b, 1);
            facts.Children.Add(a); facts.Children.Add(b);
        }
        Fact("Console", ControlNames.Of(game.System));
        Fact("Released", game.Released.Length == 7 && DateTime.TryParse(game.Released + "-01", out var date) ? date.ToString("MMMM yyyy") : game.Released);
        Fact("Developer", game.Developer);
        Fact("Publisher", game.Publisher);
        Fact("Genre", game.Genre);
        Fact("Players", game.Players);
        Fact("Region", game.Region);
        Fact("Collections", string.Join(", ", _collections.Where(c => c.Games.Contains(game.Id)).Select(c => c.Name)));
        Fact("Played", game.LastPlayed is null ? "" : game.PlayTime.TotalMinutes < 1 ? "Less than a minute" : game.PlayTime.TotalHours < 1 ? $"{game.PlayTime.TotalMinutes:0} minutes" : $"{game.PlayTime.TotalHours:0.0} hours");
        panel.Children.Add(facts);
        if (game.Description.Length > 0) panel.Children.Add(Text(game.Description, 16));
        if (game.DescriptionSource.StartsWith("Wikipedia")) panel.Children.Add(Text("From " + game.DescriptionSource, 13, soft: true));

        var trophies = TrophyFile.Load(_paths, game.Id);
        if (trophies.Count > 0)
        {
            panel.Children.Add(Text($"Trophies: {trophies.Count(t => t.Unlocked)} of {trophies.Count}", 22));
            foreach (var trophy in trophies)
            {
                var line = new StackPanel { Opacity = trophy.Unlocked ? 1 : 0.65, Children = { Text(trophy.Title, 17), Text(trophy.Description, 15, soft: true) } };
                string badge = Path.Combine(_paths.Badges, Path.GetFileName(Uri.TryCreate(trophy.PictureUrl, UriKind.Absolute, out var url) ? url.AbsolutePath : "none"));
                var picture = new Image { Width = 44, Height = 44, Margin = new Thickness(0, 0, 12, 0) };
                if (File.Exists(badge)) _ = LoadBadge();
                async Task LoadBadge() => picture.Source = await _pictures.LoadAsync(badge, 88);
                DockPanel.SetDock(picture, Dock.Left);
                panel.Children.Add(new DockPanel { Children = { picture, line } });
            }
        }
        _details.Content = panel;
    }

    private string? _activity;
    private void ShowStatus() => _status.Text = _activity ?? (_pads?.PadName is { } pad ? $"{pad} connected" : "");
    private void Say(string? text) { _activity = text; ShowStatus(); }
    private async void SayBriefly(string text) { Say(text); await Task.Delay(6000); if (_activity == text) Say(null); }

    // ---- moving around

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _overlay.IsVisible) { CloseOverlay(); e.Handled = true; return; }
        if (e.Key == Key.Escape && _search.IsFocused) { _search.Text = ""; FocusSelected(); e.Handled = true; return; }
        if (e.Source is not GameTile tile) return;
        int at = _shown.FindIndex(g => g.Id == tile.Game.Id);
        int? next = e.Key switch
        {
            Key.Left when at % _columns > 0 => at - 1,
            Key.Right when at % _columns < _columns - 1 && at + 1 < _shown.Count => at + 1,
            Key.Up when at >= _columns => at - _columns,
            Key.Down when at / _columns < (_shown.Count - 1) / _columns => Math.Min(at + _columns, _shown.Count - 1),
            Key.F => -1,
            _ => null,
        };
        if (next is null) return;
        e.Handled = true;
        if (next == -1) { _db.SetFavorite(tile.Game.Id, !tile.Game.Favorite); Reload(); FocusSelected(); return; }
        _selected = _shown[next.Value];
        FocusSelected();
        foreach (var other in _rows.GetVisualDescendants().OfType<GameTile>()) other.Classes.Set("selected", other.Game.Id == _selected.Id);
        ShowDetails();
    }

    private void FocusSelected()
    {
        if (Device.IsPhone && !_byPad) return;
        int at = _selected is null ? -1 : _shown.FindIndex(g => g.Id == _selected.Id);
        if (at < 0) { Dispatcher.UIThread.Post(() => _middle.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded); return; }
        _rows.ScrollIntoView(at / _columns);
        // The row may only exist after the list has scrolled to it.
        Dispatcher.UIThread.Post(() => _rows.GetVisualDescendants().OfType<GameTile>().FirstOrDefault(t => t.Game.Id == _selected?.Id)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    // ---- doing things

    /// <summary>Plays the game that was chosen on the home screen, once the one before it has closed.</summary>
    public async void PlayWanted()
    {
        for (int i = 0; _playing && i < 100; i++) await Task.Delay(100);
        if (StartWithGame is not { } wanted) return;
        StartWithGame = null;
        if (_db.Find(wanted) is { } game) Play(game); else SayBriefly("This game is no longer in your library");
    }

    private async void Play(Game game)
    {
        if (_playing || !CoreFactory.Available(game.System)) return;
        if (!await Device.MayReadFilesAsync(this)) { AskForFiles(() => Play(game)); return; }
        if (!File.Exists(game.Path)) { _db.SetMissing(game.Id, true); Reload(); Locate(game); return; }
        if (!OfferFirmware(game) && !OfferSaveChoice(game)) Start(game);
    }

    private async void Start(Game game)
    {
        await Launch(["--play", game.Id], $"Playing {game.Title}");
        Reload();
        FocusSelected();
        await SyncSaves();
    }

    private async Task Launch(string[] arguments, string? status)
    {
        if (_playing) return;
        _playing = true;
        Say(status);
        try
        {
            await Device.RunAsync(arguments, _closing.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (System.ComponentModel.Win32Exception e) { SayBriefly("RichEMU could not start the game. " + e.Message); return; }
        finally { _playing = false; }
        Say(null);
        Device.BringToFront(this);
    }

    private void CreateShortcut(Game game)
    {
        try
        {
            byte[] picture = _metadata.BestArt(game.Id) is { } art ? File.ReadAllBytes(art) : TilePicture.Draw(game);
            if (Device.CreateShortcut(game, _all, picture, _paths) is { } news) SayBriefly(news);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Runtime.InteropServices.COMException) { SayBriefly("The shortcut could not be made. " + e.Message); }
    }

    private async void AddFolder()
    {
        string[] chosen = await PickFoldersAsync("Choose a folder with games", several: true);
        foreach (string folder in chosen) _db.AddFolder(folder);
        if (_overlay.IsVisible) ShowSettings();
        if (chosen.Length > 0) await ScanAsync();
    }

    private async void Locate(Game game)
    {
        if ((await PickFilesAsync($"Where is {game.Title}?")).FirstOrDefault() is not { } path) return;
        var rom = await Task.Run(() => RomIdentifier.Identify(path));
        if (rom?.Id != game.Id) { SayBriefly($"That file isn't {game.Title}."); return; }
        _db.Relocate(game.Id, path);
        Reload();
        FocusSelected();
    }

    private bool _scanning;
    private async Task ScanAsync()
    {
        if (_scanning) return;
        // Without permission every game would look as if its file were gone.
        if (_db.Folders.Count > 0 && !await Device.MayReadFilesAsync(this)) { AskForFiles(() => _ = ScanAsync()); return; }
        _scanning = true;
        try
        {
            var progress = new Progress<ScanProgress>(p => { if (p.Done < p.Total) Say($"Looking for games: {p.Done + 1} of {p.Total}"); });
            var result = await _scanner.ScanAsync(_db.Folders, progress, _closing.Token);
            Say(null);
            if (result.Unreadable.Count > 0) SayBriefly($"{result.Unreadable.Count} files could not be read");
            bool hadFocus = FocusManager?.GetFocusedElement() is GameTile or null;
            Reload();
            if (hadFocus && !_overlay.IsVisible) FocusSelected();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { SayBriefly("The search for games stopped. " + e.Message); return; }
        finally { _scanning = false; }
        if (_all.Any(g => g.System == SystemId.Ps2)) _ = GetPatches();
        await FetchMetadataAsync();
        _ = GetTexturesAsync();
    }

    private async Task FetchMetadataAsync()
    {
        if (_fetching) return;
        _fetching = true;
        try
        {
            await Fetch("Getting artwork", _all.Where(g => g.DescriptionSource.Length == 0 || _metadata.BestArt(g.Id) is null), _metadata.FetchEssentialsAsync);
            await Fetch("Getting screenshots", _all.Where(g => g.DatabaseName.Length > 0 && !File.Exists(_metadata.ArtPath(g.Id, ArtKind.Title))), _metadata.FetchAsync);
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException) { SayBriefly("Artwork will be fetched when you're online"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { SayBriefly("Artwork could not be saved. " + e.Message); }
        finally { _fetching = false; }
    }

    private async Task Fetch(string activity, IEnumerable<Game> games, Func<Game, LibraryDb, CancellationToken, Task<bool>> fetch)
    {
        var waiting = games.ToList();
        int done = 0;
        await Parallel.ForEachAsync(waiting, new ParallelOptions { MaxDegreeOfParallelism = MetadataService.MaxRequests, CancellationToken = _closing.Token }, async (game, cancel) =>
        {
            bool online = await fetch(game, _db, cancel);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Say(++done < waiting.Count ? $"{activity}: {done} of {waiting.Count}" : null);
                Update(game.Id);
            });
            if (!online) throw new HttpRequestException();
        });
    }

    /// <summary>Shows new details of one game without disturbing anything else on screen.</summary>
    private void Update(string id)
    {
        if (_db.Find(id) is not { } game) return;
        _all = [.. _all.Select(g => g.Id == id ? game : g)];
        int at = _shown.FindIndex(g => g.Id == id);
        if (at >= 0) _shown[at] = game;
        foreach (var tile in _rows.GetVisualDescendants().OfType<GameTile>().Where(t => t.Game.Id == id).ToList())
        {
            var row = (StackPanel)tile.Parent!;
            bool focused = tile.IsFocused;
            int place = row.Children.IndexOf(tile);
            var fresh = (GameTile)((StackPanel)BuildRow([game])).Children[0];
            ((StackPanel)fresh.Parent!).Children.Clear();
            row.Children[place] = fresh;
            if (focused) fresh.Focus(NavigationMethod.Directional);
        }
        if (_selected?.Id == id) { _selected = game; if (!_details.IsKeyboardFocusWithin) ShowDetails(); }
    }
}
