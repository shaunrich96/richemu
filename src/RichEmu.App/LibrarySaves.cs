using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>Backing saves up to a folder that the person's other computers share, and choosing between saves that went separate ways.</summary>
public sealed partial class LibraryWindow
{
    private IReadOnlyList<SaveConflict> _saveConflicts = [];
    private SyncReport? _saveReport;
    private Task<SyncReport>? _savesRunning;
    private TextBlock? _savesNews;

    private string SaveFolder => AppSettings.Load(_paths.Settings).SaveFolder;
    private string SaveChoiceButton => _saveConflicts.Count == 1 ? "Choose a save" : $"Choose {_saveConflicts.Count} saves";

    /// <summary>Saves from other computers arrive at any time, so look now and then.</summary>
    private async Task KeepSavesAsync()
    {
        try
        {
            while (true)
            {
                if (!_playing && SaveFolder.Length > 0) await SyncSaves();
                await Task.Delay(TimeSpan.FromMinutes(1), _closing.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SyncSaves()
    {
        string folder = SaveFolder;
        if (folder.Length == 0) return;
        if (_savesRunning is { } running) { await running; return; }
        _savesRunning = Task.Run(() => new SaveSync(_paths, folder).Run(cancel: _closing.Token));
        SyncReport report;
        try { report = await _savesRunning; }
        finally { _savesRunning = null; }
        if (_closing.IsCancellationRequested || folder != SaveFolder) return;
        _saveReport = report;
        if (report.Outcome == SyncOutcome.Done) SetConflicts(report.Conflicts);
        if (report.Received > 0) SayBriefly(report.Received == 1 ? "A newer save came from another PC" : $"{report.Received} newer saves came from another PC");
        if (_savesNews is not null) _savesNews.Text = SavesStatus();
    }

    private void SetConflicts(IReadOnlyList<SaveConflict> conflicts)
    {
        bool changed = conflicts.Count != _saveConflicts.Count;
        _saveConflicts = conflicts;
        if (changed) RefreshRail();
    }

    /// <summary>Rebuilding the list on the left must not lose the place of someone using it with a controller.</summary>
    private void RefreshRail()
    {
        string? focused = (FocusManager?.GetFocusedElement() as Button)?.Tag as string;
        BuildRail();
        if (focused is not null) _rail.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focused))?.Focus();
    }

    private string SavesStatus() => _saveReport switch
    {
        null => "Comparing your saves",
        { Outcome: SyncOutcome.FolderMissing } => "The folder can't be reached right now. Your saves are safe on this PC, and RichEMU will keep trying.",
        { Outcome: SyncOutcome.Busy } => "Waiting for a running game to end.",
        { Problems.Count: > 0 } r => $"{r.Problems.Count} {(r.Problems.Count == 1 ? "save" : "saves")} could not be read or written. They may still be on their way from another PC. RichEMU will keep trying.",
        _ when _saveConflicts.Count > 0 => $"Everything is backed up. {(_saveConflicts.Count == 1 ? "One save needs" : $"{_saveConflicts.Count} saves need")} you to choose.",
        _ => "Everything is backed up.",
    };

    // ---- the page in Settings

    private void ShowSaves()
    {
        string folder = SaveFolder;
        if (folder.Length == 0)
        {
            List<Control> choices =
            [
                Note("RichEMU can copy your saves and save states to a folder after every game, and keep earlier ones in case something goes wrong."),
                Note("Choose a folder that OneDrive, Dropbox or a similar service keeps the same on all your PCs, choose it on each PC, and you can carry on wherever you left off. Any other folder or drive works as a backup."),
            ];
            if (OneDrive() is { } drive) choices.Add(Flat("play", "Use my OneDrive", () => StartSaves(drive)));
            choices.AddRange([Flat(choices.Count > 2 ? "plain" : "play", "Choose a folder", ChooseSaveFolder), Flat("plain", "Back to Settings", ShowSettings), Flat("plain", "Close", CloseOverlay)]);
            OpenOverlay("Save backup and sync", [.. choices]);
            return;
        }
        _savesNews = Note(SavesStatus());
        List<Control> content = [_savesNews, Note($"Folder: {folder}")];
        if (_saveConflicts.Count > 0) content.Add(Flat("play", SaveChoiceButton, ShowSaveConflicts));
        content.AddRange(
        [
            Flat(_saveConflicts.Count > 0 ? "plain" : "play", "Back up and compare now", async () => { _savesNews!.Text = "Comparing your saves"; await SyncSaves(); }),
            Flat("plain", "Bring back an earlier save", ShowSaveList),
            Flat("plain", "Use a different folder", ChooseSaveFolder),
            Flat("plain", "Stop backing up", () => { KeepSaveFolder(""); SayBriefly("Saves are no longer backed up. Nothing was deleted."); ShowSaves(); }),
            Note("On another PC, choose the same folder here. Before you switch PCs, give OneDrive or your other service a moment to finish uploading."),
            Flat("plain", "Back to Settings", ShowSettings), Flat("plain", "Close", CloseOverlay),
        ]);
        OpenOverlay("Save backup and sync", [.. content]);
    }

    private static string? OneDrive() => OperatingSystem.IsWindows()
        ? new[] { "OneDriveConsumer", "OneDrive", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(Directory.Exists) : null;

    private async void ChooseSaveFolder()
    {
        var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should your saves be backed up?" });
        if (chosen.Count == 0) return;
        if (chosen[0].TryGetLocalPath() is { } path) StartSaves(path); else SayBriefly("That folder can't be used. Choose one on this PC or a drive.");
    }

    private async void StartSaves(string parent)
    {
        string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(parent)) == SaveSync.FolderName ? Path.TrimEndingDirectorySeparator(parent) : Path.Combine(parent, SaveSync.FolderName);
        string own = Path.GetFullPath(_paths.Root) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(folder).StartsWith(own, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) { SayBriefly("That folder belongs to RichEMU itself. Choose another one."); return; }
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("That folder can't be used. " + e.Message); return; }
        if (!KeepSaveFolder(folder)) return;
        ShowSaves();
        await SyncSaves();
        if (_saveConflicts.Count > 0 && _overlay.IsVisible) ShowSaves();
    }

    private bool KeepSaveFolder(string folder)
    {
        (_saveReport, _savesNews) = (null, null);
        SetConflicts([]);
        if ((AppSettings.Load(_paths.Settings) with { SaveFolder = folder }).Save(_paths.Settings)) return true;
        SayBriefly("Your settings could not be saved");
        return false;
    }

    // ---- saves that went separate ways

    private void ShowSaveConflicts()
    {
        if (_saveConflicts.Count == 0) { ShowSaves(); return; }
        AskForSave(_saveConflicts[0], ShowSaveConflicts, Flat("plain", "Decide later", CloseOverlay));
    }

    /// <summary>Asks which save to go on with before a game that has several. Returns false if there is nothing to ask.</summary>
    private bool OfferSaveChoice(Game game)
    {
        if (SaveFolder.Length == 0 || _saveConflicts.FirstOrDefault(c => GameSaves.Concerns(c.Unit, game)) is not { } conflict) return false;
        AskForSave(conflict, () => { CloseOverlay(); Play(game); }, Flat("plain", "Play with this PC's save and decide later", () => { CloseOverlay(); Start(game); }));
        return true;
    }

    private void AskForSave(SaveConflict conflict, Action then, Control otherwise)
    {
        var news = Note("");
        news.IsVisible = false;
        List<Control> content =
        [
            Note($"{GameSaves.NameOf(conflict.Unit, _all)} was played on more than one PC without the others knowing. Which save do you want to go on with, on all your PCs?"),
            news,
        ];
        foreach (var version in conflict.Choices)
            content.Add(Flat("plain", GameSaves.Describe(version) + (version == conflict.Here ? " (in use here)" : ""), async () =>
            {
                news.IsVisible = true;
                news.Text = "One moment";
                if (!await UseSave(conflict.Unit, version, latestHere: true)) { news.Text = "That didn't work just now. No save was lost. Try again in a moment."; return; }
                SetConflicts([.. _saveConflicts.Where(c => c.Unit.Key != conflict.Unit.Key)]);
                then();
            }));
        content.AddRange([Note("The other one isn't deleted. You can get it back with Bring back an earlier save, under Save backup and sync in Settings."), otherwise]);
        OpenOverlay("Choose a save", [.. content]);
    }

    private Task<bool> UseSave(SaveUnit unit, SaveVersion version, bool latestHere)
    {
        string folder = SaveFolder;
        return _playing || folder.Length == 0 ? Task.FromResult(false) : Task.Run(() => new SaveSync(_paths, folder).Use(unit, version, latestHere, _closing.Token));
    }

    // ---- earlier saves

    private async void ShowSaveList()
    {
        var sync = new SaveSync(_paths, SaveFolder);
        try
        {
            var units = await Task.Run(() => sync.Units().Select(u => (Unit: u, Versions: sync.Versions(u))).Where(u => u.Versions.Count > 0).ToList());
            var list = units.Select(u => (Name: GameSaves.NameOf(u.Unit, _all), u.Unit)).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase);
            OpenOverlay("Bring back an earlier save", [Note(units.Count == 0 ? "There are no backups yet." : "Which game?"),
                .. list.Select(u => Flat("plain", u.Name, () => ShowSaveVersions(u.Unit, u.Name))), Flat("plain", "Back", ShowSaves)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("The backup folder can't be read right now"); }
    }

    private void ShowSaveVersions(SaveUnit unit, string name)
    {
        IReadOnlyList<SaveVersion> versions;
        try { versions = new SaveSync(_paths, SaveFolder).Versions(unit); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("The backup folder can't be read right now"); return; }
        var news = Note("Choose the save to go back to, on all your PCs. The one you have now is backed up first.");
        OpenOverlay(name, [news, .. versions.Select(v => Flat("plain", GameSaves.Describe(v), async () =>
        {
            news.Text = "One moment";
            if (!await UseSave(unit, v, latestHere: false)) { news.Text = "That didn't work just now. No save was lost. Close any running game and try again in a moment."; return; }
            await SyncSaves();
            ShowSaveVersions(unit, name);
            SayBriefly("The earlier save is back");
        })), Flat("plain", "Back", ShowSaveList)]);
    }
}
