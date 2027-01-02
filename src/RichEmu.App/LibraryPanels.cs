using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RichEmu.Achievements;
using RichEmu.Core;
using RichEmu.Core.Discord;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Native;

namespace RichEmu.App;

/// <summary>Settings and the editing panels, shown over the library.</summary>
public sealed partial class LibraryView
{
    private AchievementService? _account;
    private DispatcherTimer? _accountTimer;

    private void OpenOverlay(string title, params Control[] content)
    {
        StopLooking();
        _settingsGame = null;
        if (!_overlay.IsVisible) _focusBeforeOverlay = FocusManager?.GetFocusedElement();
        var panel = new StackPanel { Spacing = 14, Margin = _compact ? new Thickness(20, 18, 20, 32) : new Thickness(34, 28, 34, 32) };
        if (_compact) panel.Children.Add(CompactBack());
        panel.Children.Add(new TextBlock { Text = title, FontSize = 32, FontWeight = FontWeight.Bold });
        panel.Children.AddRange(content);
        _overlay.Children.Clear();
        _overlay.Children.Add(new Border { Background = new SolidColorBrush(Colors.Black, 0.72) });
        _overlay.Children.Add(new Border
        {
            Width = _compact ? double.NaN : 560, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Right, Background = Brush(Look.Room), BorderBrush = Brush(Look.Line), BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = panel },
        });
        KeyboardNavigation.SetTabNavigation(_overlay, KeyboardNavigationMode.Cycle);
        _overlay.IsVisible = true;
        FocusFirst(panel, _compact ? 1 : 0);
    }

    private void CloseOverlay()
    {
        StopLooking();
        _overlay.IsVisible = false;
        _overlay.Children.Clear();
        if (_focusBeforeOverlay is Visual { IsEffectivelyVisible: true } && _focusBeforeOverlay is not GameTile) _focusBeforeOverlay.Focus(NavigationMethod.Directional); else FocusSelected();
    }

    private TextBlock Note(string text) => new() { Text = Device.Word(text), TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 22, Foreground = Brush(Look.Soft) };
    private static TextBlock Head(string text) => new() { Text = text, FontSize = 22, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 14, 0, 0) };

    private static Control Field(string label, Control input)
    {
        Avalonia.Automation.AutomationProperties.SetName(input, label);
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, FontSize = 16 }, input } };
    }

    // ---- settings

    private static Control Choice<T>(string label, (string Name, T Value)[] options, T current, Action<T> changed)
    {
        var box = new ComboBox { ItemsSource = options.Select(o => o.Name).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, current))), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(options[box.SelectedIndex].Value); };
        return Field(label, box);
    }

    private void ShowSettings()
    {
        var settings = AppSettings.Load(_paths.Settings);
        void Keep(Func<AppSettings, AppSettings> change) { settings = change(settings); if (!settings.Save(_paths.Settings)) SayBriefly("Your settings could not be saved"); }
        var folders = new StackPanel { Spacing = 4 };
        foreach (string folder in _db.Folders)
        {
            var remove = Flat("plain", "Remove", () => { _db.RemoveFolder(folder); ShowSettings(); });
            Avalonia.Automation.AutomationProperties.SetName(remove, $"Remove {folder}");
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(remove, Dock.Right);
            folders.Children.Add(new DockPanel { Children = { remove, new TextBlock { Text = folder, TextTrimming = TextTrimming.PrefixCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } } });
        }
        if (_db.Folders.Count > 0) folders.Children.Add(Note($"Removing a folder keeps its games in the library. Nothing is deleted from your {Device.Kind}."));

        OpenOverlay("Settings",
        [
            Head("Game folders"), folders, Flat("play", "Add a game folder", AddFolder), Flat("plain", "Look for new games now", () => { CloseOverlay(); _db.ForgetPassedOver(); _ = ScanAsync(); }),
            Head("RetroAchievements"), AccountPanel(),
            Head("Picture"),
            Choice("Picture size", SizeChoices, settings.Scale, v => Keep(s => s with { Scale = v })),
            Choice("Look", LookChoices, settings.Smooth, v => Keep(s => s with { Smooth = v })),
            Choice("TV filter", FilterChoices, settings.Filter, v => Keep(s => s with { Filter = v })),
            Note("The TV filter is for consoles that were played on a television. Handhelds keep a clean picture. Each game can also have its own picture settings, from its page in the library."),
            .. DetailSystems.Where(c => CoreFactory.Available(c.System)).Select(c => Choice($"{c.Name} detail", DetailChoices(c.System), settings.DetailFor(c.System)!.Value, v => Keep(s => s.WithDetail(c.System, v)))),
            Choice("SNES picture", SnesChoices, settings.SnesAccurate, v => Keep(s => s with { SnesAccurate = v })),
            Note("Save states made with one SNES setting can't be loaded with the other. Normal in-game saves always work."),
            .. GeneralEnhancements(settings, Keep),
            .. OperatingSystem.IsWindows() ? [Head("Video recording"),
                Note("While playing, press F9 or choose Record video in the pause menu. Videos have the game's picture and sound, without menus or the time spent paused."),
                Choice("Video size", [("1080p", 1080), ("720p, for slower computers", 720)], settings.RecordingHeight, v => Keep(s => s with { RecordingHeight = v })),
                Flat("plain", "Open the recordings folder", () => OpenFolder(_paths.Recordings, "The recordings folder could not be opened"))] : Array.Empty<Control>(),
            Head("Genesis controller"),
            Choice("Controller type", [("6 buttons", true), ("3 buttons, for a few older games", false)], settings.GenesisSixButtons, v => Keep(s => s with { GenesisSixButtons = v })),
            Head("Button response"),
            Choice("NES, SNES, Genesis and Game Boy systems", [("Same as the console", 0), ("Faster", 1), ($"Fastest, needs a fast {Device.Kind}", 2)], settings.RunAhead, v => Keep(s => s with { RunAhead = v })),
            Note("Shows what your buttons do one or two frames sooner, to make up for the delay of modern screens. If a game looks jumpy on Fastest, choose Faster. Games played together always respond the same as the console."),
            Head("Console BIOS files"),
            Note(Device.IsPhone ? "Everything RichEMU plays on a phone works without them. A BIOS from the real console can help with a few games."
                : "PlayStation 2, PlayStation 3, PS Vita and Xbox games need system files of the console. RichEMU can download some of them, and find or add the ones you have."),
            Flat("play", "Set up BIOS files", () => ShowBios()),
            .. DiscordPresence.Available && !Device.IsPhone ? [Head("Discord"), Choice("Show the game I'm playing on my Discord profile", [("Yes", true), ("No", false)], settings.ShowOnDiscord, v => Keep(s => s with { ShowOnDiscord = v })),
                Note("The Discord app has to be open on this computer. A change counts from the next game you start.")] : Array.Empty<Control>(),
            Head("Save backup and sync"),
            Note(settings.SaveFolder.Length > 0 ? "Your saves are backed up after every game." : "Keep a copy of your saves, and carry on with them on your other devices."),
            Flat("play", settings.SaveFolder.Length > 0 ? "Manage save backup" : "Set up save backup", ShowSaves),
            Head("Playing together"), NameField(),
            Head("Updates"), UpdatePanel(settings.AutoUpdate, v => Keep(s => s with { AutoUpdate = v })),
            Head("About"), Note(Credits), .. Device.LicenseFolder is { } licenses ? new[] { Flat("plain", "Read the licenses", () => ShowLicenses(licenses)) } : [], Flat("plain", "Close", CloseOverlay),
        ]);
    }

    private void OpenBiosFolder() => OpenFolder(_paths.Bios, "The BIOS folder could not be opened");

    private void OpenFolder(string folder, string problem)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Device.OpenFolder(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { SayBriefly(problem); }
    }

    private static string Credits => $"""
        RichEMU {Program.Version}
        NES, SNES, Genesis and Nintendo 64 games run on ares (ISC license). PSP games run on PPSSPP (GPL 2.0 or later), Game Boy, Game Boy Color and Game Boy Advance games on mGBA (MPL 2.0), DS games on melonDS (GPL 3.0 or later), PlayStation games on PCSX-ReARMed (GPL 2.0 or later), Saturn games on Ymir (GPL 3.0), Dreamcast games on Flycast (GPL 2.0 or later), GameCube games on Dolphin (GPL 2.0 or later), Xbox games on xemu (GPL 2.0), PS Vita games on Vita3K (GPL 2.0 or later), PlayStation 2 games on PCSX2 (GPL 3.0 or later) and PlayStation 3 games on RPCS3 (GPL 2.0). RichEMU as a whole is under the GPL, version 3, and its source code must be offered to anyone you give it to.
        Widescreen and 60 fps patches for PlayStation 2 games are downloaded from the PCSX2 project, which collects them from their many authors. Those for GameCube games come with Dolphin.
        Playing together uses LiteNetLib (MIT license).
        .7z files are opened with SharpCompress (MIT license).
        Trophies by RetroAchievements (rcheevos, MIT license).
        Game names and details from libretro-database (CC BY-SA 4.0), artwork from the libretro thumbnails project, descriptions from Wikipedia (CC BY-SA 4.0).
        {(Device.LicenseFolder is null ? "The full licenses are in the licenses folder." : "The source code is at github.com/shaunrich96/richemu.")}
        """;

    /// <summary>For devices on which the app's own folder can't be opened.</summary>
    private void ShowLicenses(string folder)
    {
        if (!Directory.Exists(folder)) { SayBriefly("RichEMU is still unpacking its files. Try again in a moment."); return; }
        OpenOverlay("Licenses", [.. Directory.GetFiles(folder).Order().Select(file => Flat("plain", Path.GetFileNameWithoutExtension(file), () =>
            OpenOverlay(Path.GetFileNameWithoutExtension(file), Note(File.ReadAllText(file)), Flat("plain", "Back to the list", () => ShowLicenses(folder))))), Flat("plain", "Back to Settings", ShowSettings)]);
    }

    private Control AccountPanel()
    {
        var panel = new StackPanel { Spacing = 10 };
        void Fill()
        {
            panel.Children.Clear();
            if (_account?.Account is { } account)
            {
                panel.Children.Add(Note($"Signed in as {account.Name}, {account.Score} softcore points. Trophies are earned in softcore mode."));
                panel.Children.Add(Flat("plain", "Sign out", () => { _account.Logout(); Fill(); }));
                return;
            }
            var (user, password) = (new TextBox(), new TextBox { PasswordChar = '\u2022' });
            var problem = Note("");
            problem.IsVisible = false;
            Button? button = null;
            async void SignIn()
            {
                if (string.IsNullOrWhiteSpace(user.Text) || string.IsNullOrEmpty(password.Text)) { problem.Text = "Enter your RetroAchievements username and password."; problem.IsVisible = true; return; }
                button!.IsEnabled = false;
                string? error = await _account!.LoginAsync(user.Text.Trim(), password.Text);
                password.Text = "";
                button.IsEnabled = true;
                if (error is null) { Fill(); return; }
                problem.Text = error;
                problem.IsVisible = true;
            }
            button = Flat("play", "Sign in", SignIn);
            panel.Children.AddRange([Note("Sign in to earn trophies while you play. Your password goes only to RetroAchievements and isn't kept."),
                Field("Username", user), Field("Password", password), problem, button]);
            if (!AccountStore.CanRemember) panel.Children.Add(Note("On this device the sign-in can't be remembered after RichEMU closes."));
        }
        if (_account is null)
        {
            try { _account = new AchievementService(new AccountStore(_paths.Account), Program.Version, Environment.GetEnvironmentVariable("RICHEMU_RA_HOST"), PspFiles.OpenDisc); }
            catch (DllNotFoundException) { return Note("Trophies aren't available in this copy of RichEMU."); }
            _accountTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => _account?.Idle());
            _accountTimer.Start();
            _ = Restore();
        }
        async Task Restore() { if (await _account!.LoginSavedAsync()) Fill(); }
        Fill();
        return panel;
    }

    // ---- correcting a game

    private void EditDetails(Game game)
    {
        (string Label, string Field, string Value)[] fields =
        [
            ("Title", "title", game.Title), ("Released", "released", game.Released), ("Developer", "developer", game.Developer), ("Publisher", "publisher", game.Publisher),
            ("Genre", "genre", game.Genre), ("Players", "players", game.Players), ("Region", "region", game.Region), ("Description", "description", game.Description),
        ];
        var boxes = fields.Select(f => new TextBox { Text = f.Value, AcceptsReturn = f.Field == "description", TextWrapping = f.Field == "description" ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = 200 }).ToList();
        void Save()
        {
            for (int i = 0; i < fields.Length; i++)
                if ((boxes[i].Text ?? "") != fields[i].Value && !(fields[i].Field == "title" && string.IsNullOrWhiteSpace(boxes[i].Text))) _db.Edit(game.Id, fields[i].Field, boxes[i].Text!.Trim());
            Reload();
            CloseOverlay();
        }
        OpenOverlay("Edit details", [.. fields.Select((f, i) => Field(f.Label, boxes[i])),
            Flat("plain", "Choose a different picture", () => ChoosePicture(game)),
            Flat("play", "Save changes", Save),
            Flat("plain", "Undo all my changes to this game", () => { _db.UndoEdits(game.Id); _metadata.RemoveCustomArt(game.Id); Reload(); CloseOverlay(); }),
            Flat("plain", "Cancel", CloseOverlay)]);
    }

    private async void ChoosePicture(Game game)
    {
        if ((await PickFilesAsync("Choose a picture", FilePickerFileTypes.ImageAll)).FirstOrDefault() is not { } path) return;
        try
        {
            using (var check = File.OpenRead(path)) using (new Bitmap(check)) { }
            _metadata.SetCustomArt(game.Id, await File.ReadAllBytesAsync(path));
            Reload();
            SayBriefly("Picture changed");
        }
        catch (Exception) { SayBriefly("That picture can't be used. Try a PNG or JPEG file."); }
    }

    private void FixMatch(Game game)
    {
        var box = new TextBox { Text = game.Title, PlaceholderText = "Part of the game's name" };
        var results = new StackPanel { Spacing = 2 };
        void Search()
        {
            results.Children.Clear();
            var found = GameDatabase.Search(game.System, box.Text ?? "", 30);
            if (found.Count == 0) results.Children.Add(Note("No game has all of those words. Try fewer."));
            foreach (var facts in found) results.Children.Add(Flat("plain", new TextBlock { Text = facts.Name, TextWrapping = TextWrapping.Wrap }, () => Use(facts)));
        }
        async void Use(GameFacts facts)
        {
            _db.Rematch(game.Id, facts);
            _metadata.Forget(game.Id);
            Reload();
            CloseOverlay();
            SayBriefly($"Now matched to {facts.Name}");
            if (_db.Find(game.Id) is not { } updated) return;
            await _metadata.FetchAsync(updated, _db, _closing.Token);
            Update(game.Id);
        }
        box.TextChanged += (_, _) => Search();
        OpenOverlay("Fix a wrong match", Note("Pick the game this really is. Its name, details and artwork will be replaced."), Field("Search", box), results, Flat("plain", "Cancel", CloseOverlay));
        Search();
    }

    // ---- automated checks

    /// <summary>RICHEMU_APP_SCRIPT holds "ms:key Down; ms:text mario; ms:shot file.png; ms:quit" for taking pictures of the library.</summary>
    private async void RunTestScript()
    {
        if (Environment.GetEnvironmentVariable("RICHEMU_APP_SCRIPT") is not { Length: > 0 } script) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // A button can be named by any text on it.
        static bool Named(Button button, string name) => Equals(button.Tag, name) || Equals(button.Content, name)
            || button.Content is Panel panel && panel.Children.OfType<TextBlock>().Any(t => t.Text?.Contains(name) == true);
        foreach (string step in script.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = step.IndexOf(':');
            int wait = int.Parse(step[..colon]) - (int)clock.ElapsedMilliseconds;
            if (wait > 0) await Task.Delay(wait);
            string[] parts = step[(colon + 1)..].Split(' ', 2);
            switch (parts[0])
            {
                case "key": PadDriver.Press(Top!, Enum.Parse<Key>(parts[1])); break;
                case "click": this.GetVisualDescendants().OfType<Button>().First(b => Named(b, parts[1])).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); break;
                case "wait": // for a button to appear and be usable, for at most 30 seconds
                    for (int i = 0; i < 300 && !this.GetVisualDescendants().OfType<Button>().Any(b => b.IsEnabled && Named(b, parts[1])); i++) await Task.Delay(100);
                    break;
                case "words": File.WriteAllLines(parts[1], this.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")); break;
                case "play": Play(_all.First(g => g.Title == parts[1] || Path.GetFileNameWithoutExtension(g.Path) == parts[1])); break;
                case "text": _search.Text = parts[1]; break;
                case "type": ((TextBox)FocusManager!.GetFocusedElement()!).Text = parts[1]; break;
                case "sort": _orderBox.SelectedItem = parts[1]; break;
                case "folder": _db.AddFolder(parts[1]); await ScanAsync(); break;
                case "shot":
                    using (var picture = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height))) { picture.Render(this); picture.Save(parts[1], new PngBitmapEncoderOptions()); }
                    break;
                case "quit": Device.Close(this); return;
            }
        }
    }
}
