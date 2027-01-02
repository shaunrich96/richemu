using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Native;

namespace RichEmu.App;

/// <summary>The consoles' own system files: shows which are there, downloads those that may be, finds and adds the person's own.</summary>
public sealed partial class LibraryView
{
    private const string XboxGuide = "https://xemu.app/docs/required-files";

    private CancellationTokenSource? _fetchingFirmware;
    private string? _biosActivity;
    private TextBlock? _biosNews;

    private static string ConsoleName(SystemId system) => system switch
    {
        SystemId.Ps1 => "PlayStation", SystemId.Ps2 => "PlayStation 2", SystemId.Ps3 => "PlayStation 3", SystemId.Vita => "PS Vita", SystemId.Saturn => "Sega Saturn", _ => system.ToString(),
    };

    // ---- the page in Settings

    private void ShowBios(string? news = null)
    {
        var installed = BiosFiles.Installed(_paths.Bios);
        using var firmware = new Firmware(_paths.Bios);
        SystemId[] needed = [.. new[] { SystemId.Ps2, SystemId.Ps3, SystemId.Vita, SystemId.Xbox }.Where(CoreFactory.Available)];
        SystemId[] missing = [.. needed.Where(firmware.Needed)], downloads = [.. missing.Where(Firmware.CanDownload)];

        _biosNews = Note(_biosActivity ?? news ?? "");
        _biosNews.IsVisible = _biosNews.Text != "";
        List<Control> content =
        [
            Note(needed.Length == 0 ? "No console that RichEMU plays on a phone needs files of its own. Everything you add is copied; your own files stay where they are."
                : "Some consoles can't start a game without files of their own. Everything you add is copied into RichEMU's BIOS folder; your own files stay where they are."),
            _biosNews,
        ];
        if (_fetchingFirmware is not null) content.Add(Flat("plain", "Stop downloading", () => { _fetchingFirmware?.Cancel(); }));
        else if (downloads.Length > 0) content.Add(Flat("play", downloads.Length == 1 ? $"Download what {ConsoleName(downloads[0])} needs" : "Download everything available", () => DownloadBios(downloads)));
        content.Add(Flat(downloads.Length > 0 ? "plain" : "play", $"Search this {Device.Kind} for BIOS files", () => SearchBios()));
        content.Add(Flat("plain", "Add BIOS files", () => AddBios(null)));

        void Row(SystemId system, string status, string? add, string? download)
        {
            content.Add(Head(ConsoleName(system)));
            content.Add(Note(status));
            if (download is not null && _fetchingFirmware is null) content.Add(Flat("plain", download, () => DownloadBios([system])));
            if (add is not null) content.Add(Flat("plain", add, () => AddBios(system)));
        }
        string Ready(SystemId system) => "Ready. " + string.Join(" ", installed.Where(f => f.Kind.System() == system)
            .Select(f => $"{f.Kind.Label()}: {Path.GetFileName(f.Path)}{(f.Detail == "" ? "" : $" ({f.Detail})")}."));

        if (needed.Length > 0) NeededRows();
        void NeededRows()
        {
        var ps2 = installed.FirstOrDefault(f => f.Kind == BiosKind.Ps2);
        Row(SystemId.Ps2, ps2 switch
            {
                null => "Missing. RichEMU can download OpenPS2BIOS, a free replacement that isn't made by Sony. Not every game works with it, so the BIOS of your own PlayStation 2 is the better choice if you have it.",
                { IsReplacement: true } => "Ready, with the free replacement OpenPS2BIOS. If a game doesn't work, add the BIOS of your own PlayStation 2.",
                _ => $"Ready, with {Path.GetFileName(ps2.Path)} ({ps2.Detail}).",
            }, "Add my PlayStation 2 BIOS", ps2 is null ? "Download the free replacement" : ps2.IsReplacement ? "Get its newest version" : null);
        foreach (var system in new[] { SystemId.Ps3, SystemId.Vita })
        {
            bool isMissing = missing.Contains(system);
            Row(system, isMissing ? "Missing. Sony offers it for free, and RichEMU can download it from Sony's own server. Sony's terms apply to it." : Ready(system),
                $"Add my {(system == SystemId.Ps3 ? "PS3UPDAT.PUP" : "PSVUPDAT.PUP")}", isMissing ? "Download from Sony" : null);
        }
        bool boot = installed.Any(f => f.Kind == BiosKind.XboxBoot), bios = installed.Any(f => f.Kind == BiosKind.XboxBios);
        Row(SystemId.Xbox, boot && bios ? Ready(SystemId.Xbox) : XboxNeeds(boot, bios), "Add my Xbox files", null);
        if (!boot || !bios) content.Add(Flat("plain", "Read about the Xbox files on xemu's page", () => OpenPage(XboxGuide)));

        }

        content.Add(Head("Only if a game doesn't work well"));
        content.Add(Note("These consoles have a replacement built in. A BIOS from the real console can help with a few games. The other consoles never need one."));
        foreach (var system in new[] { SystemId.Ps1, SystemId.Saturn, SystemId.Dreamcast })
        {
            var own = installed.Where(f => f.Kind.System() == system).ToList();
            if (own.Count > 0) content.Add(Note($"{ConsoleName(system)}: {string.Join(", ", own.Select(f => Path.GetFileName(f.Path) + (f.Detail == "" ? "" : $" ({f.Detail})")))}"));
            content.Add(Flat("plain", $"Add a {ConsoleName(system)} BIOS", () => AddBios(system)));
        }
        content.AddRange([.. Device.IsPhone ? [] : new[] { Flat("plain", "Open the BIOS folder", OpenBiosFolder) }, Flat("plain", "Back to Settings", ShowSettings), Flat("plain", "Close", CloseOverlay)]);
        OpenOverlay("BIOS files", [.. content]);
    }

    private static string XboxNeeds(bool boot, bool bios) => "Missing: " + (boot ? "" : "the boot ROM (512 bytes)") + (boot || bios ? "" : " and ") + (bios ? "" : "the BIOS (256 KB, 512 KB or 1 MB)")
        + ". They come from a real Xbox. Nobody may offer them for download, and there is no free replacement that runs games.";

    /// <summary>Shows what is going on, on the page if it is open and always at the bottom of the library.</summary>
    private void TellBios(string? text)
    {
        _biosActivity = text;
        Say(text);
        if (_biosNews is null || text is null) return;
        _biosNews.Text = text;
        _biosNews.IsVisible = true;
    }

    private bool BiosPageIsOpen => _overlay.IsVisible && _biosNews is { } news && news.IsAttachedToVisualTree();

    private async void DownloadBios(SystemId[] systems)
    {
        if (_fetchingFirmware is not null) return;
        var stop = _fetchingFirmware = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        List<string> lines = [];
        ShowBios();
        try
        {
            using var firmware = new Firmware(_paths.Bios);
            foreach (var system in systems)
            {
                string name = ConsoleName(system);
                TellBios($"{name}: looking for the newest version");
                bool isDone = false;
                var progress = new Progress<double>(p => { if (!isDone && !stop.IsCancellationRequested) TellBios($"{name}: {p:P0} downloaded"); });
                var result = await Task.Run(() => firmware.DownloadAsync(system, progress, stop.Token));
                isDone = true;
                lines.Add(name + (result switch
                {
                    FirmwareResult.Ready => " is ready.",
                    FirmwareResult.Offline => " didn't download: the server can't be reached. Check your internet connection and try again.",
                    _ => " didn't download: the file didn't arrive correctly, so it wasn't kept. Try again later, or add your own copy.",
                }));
            }
        }
        catch (OperationCanceledException) { lines.Add("The download was stopped."); }
        finally { _fetchingFirmware = null; stop.Dispose(); }
        if (_closing.IsCancellationRequested) return;
        TellBios(null);
        string news = string.Join(" ", lines);
        if (BiosPageIsOpen) ShowBios(news); else SayBriefly(news);
    }

    /// <param name="wanted">The console the files are for, or null to go by what is in them.</param>
    /// <param name="report">Told what happened, instead of the page in Settings.</param>
    private async void AddBios(SystemId? wanted, Action<string>? report = null)
    {
        string[] files = await PickFilesAsync(wanted is { } w ? $"Choose the {ConsoleName(w)} files" : "Choose BIOS files, or .zip files with them", several: true);
        if (files.Length == 0) return;
        Say("Copying the files");
        string news;
        try
        {
            var results = await Task.Run(() => files.Select(f => (Name: Path.GetFileName(f), Found: BiosFiles.Add(f, _paths.Bios, wanted))).ToList());
            var added = results.SelectMany(r => r.Found).ToList();
            var unknown = results.Where(r => r.Found.Count == 0).Select(r => r.Name).ToList();
            news = added.Count > 0 ? "Added " + string.Join(", ", added.Select(f => f.Kind.Label()).Distinct()) + "." : "";
            if (unknown.Count > 0) news += $" {string.Join(", ", unknown)} isn't a BIOS file that RichEMU knows." + (wanted is null ? " If it is for the Xbox, Saturn or Dreamcast, add it with that console's own button." : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { news = "The files could not be copied. The drive may be full."; }
        Say(null);
        ReportBios(news.Trim(), report);
    }

    private void ReportBios(string news, Action<string>? report)
    {
        if (report is not null) report(news); else if (BiosPageIsOpen) ShowBios(news); else SayBriefly(news);
    }

    private bool _searchingBios;
    private async void SearchBios(Action<string>? report = null)
    {
        if (_searchingBios) return;
        _searchingBios = true;
        if (!await Device.MayReadFilesAsync(this)) { _searchingBios = false; AskForFiles(() => SearchBios(report)); return; }
        string[] places = [.. Device.LikelyFolders, .. _db.Folders];
        TellBios("Looking in Downloads, Desktop, Documents and your game folders");
        string news;
        try
        {
            var added = await Task.Run(() => BiosFiles.Search(places.Where(p => p != ""), _paths.Bios, _closing.Token));
            news = added.Count > 0 ? "Found and added " + string.Join(", ", added.Select(f => $"{f.Kind.Label()} ({Path.GetFileName(f.Path)})")) + "."
                : "Nothing new in Downloads, Desktop, Documents or your game folders. If you have a file somewhere else, add it yourself.";
        }
        catch (OperationCanceledException) { return; }
        finally { _searchingBios = false; }
        TellBios(null);
        ReportBios(news, report);
    }

    private async void OpenPage(string address)
    {
        if (!await Top!.Launcher.LaunchUriAsync(new Uri(address))) SayBriefly($"The page could not be opened: {address}");
    }

    // ---- when a game needs them

    /// <returns>True if the game can't start yet, because its console's files have to come first.</returns>
    private bool OfferFirmware(Game game)
    {
        using (var firmware = new Firmware(_paths.Bios)) if (!firmware.Needed(game.System)) return false;
        string console = ConsoleName(game.System);
        bool isSony = game.System is SystemId.Ps3 or SystemId.Vita;
        var installed = BiosFiles.Installed(_paths.Bios);
        var text = Note(game.System switch
        {
            SystemId.Ps2 => "PlayStation 2 games need a BIOS. RichEMU can download OpenPS2BIOS now, a free replacement that isn't made by Sony (4 MB). Not every game works with it. If you have the BIOS of your own PlayStation 2, use that instead. This happens only once.",
            SystemId.Xbox => XboxNeeds(installed.Any(f => f.Kind == BiosKind.XboxBoot), installed.Any(f => f.Kind == BiosKind.XboxBios)),
            _ => $"{console} games need the console's system software. It belongs to Sony, so it isn't part of RichEMU, but Sony offers it for free. RichEMU can download it straight from Sony now, about 200 MB. This happens only once.",
        });
        List<Control> content = [text];
        CancellationTokenSource? own = null;
        void Retry() { CloseOverlay(); Play(game); }
        // Starts the game once it has all it needs, and otherwise says here what happened and what is left.
        void Continue(string news)
        {
            if (!text.IsAttachedToVisualTree()) { SayBriefly(news); return; }
            using (var firmware = new Firmware(_paths.Bios)) if (!firmware.Needed(game.System)) { Retry(); return; }
            var now = BiosFiles.Installed(_paths.Bios);
            text.Text = game.System == SystemId.Xbox ? $"{news} {XboxNeeds(now.Any(f => f.Kind == BiosKind.XboxBoot), now.Any(f => f.Kind == BiosKind.XboxBios))}" : news;
        }
        if (isSony) content.Add(Note($"Sony's own terms apply to it. You can read about it on Sony's page: {Firmware.Page(game.System)}"));
        if (Firmware.CanDownload(game.System))
        {
            Button? fetch = null;
            fetch = Flat("play", "Download and play", async () =>
            {
                if (_fetchingFirmware is not null) { text.Text = "Another download is still running. Try again when it is done."; return; }
                fetch!.IsEnabled = false;
                var stop = own = _fetchingFirmware = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                try
                {
                    text.Text = "Looking for the newest version";
                    var progress = new Progress<double>(p => { if (_fetchingFirmware == stop && !stop.IsCancellationRequested) text.Text = $"Downloading: {p:P0}"; });
                    using var firmware = new Firmware(_paths.Bios);
                    var result = await Task.Run(() => firmware.DownloadAsync(game.System, progress, stop.Token));
                    if (stop.IsCancellationRequested) return;
                    bool isWaiting = text.IsAttachedToVisualTree();
                    _fetchingFirmware = null;
                    if (result == FirmwareResult.Ready && isWaiting) { Retry(); return; }
                    if (!isWaiting) { SayBriefly(result == FirmwareResult.Ready ? $"{console} games are ready to play" : $"What {console} games need didn't download"); return; }
                    text.Text = result == FirmwareResult.Offline
                        ? "The server can't be reached. Check your internet connection and try again."
                        : "The file didn't arrive correctly, so it wasn't kept. Try again, or add your own copy.";
                }
                catch (OperationCanceledException) { return; }
                finally { own = null; if (_fetchingFirmware == stop) _fetchingFirmware = null; stop.Dispose(); }
                fetch.IsEnabled = true;
                fetch.Focus(Avalonia.Input.NavigationMethod.Directional);
            });
            content.Add(fetch);
        }
        content.Add(Flat(Firmware.CanDownload(game.System) ? "plain" : "play", game.System == SystemId.Xbox ? "I have the files: choose them" : "I have the file: choose it", () => AddBios(game.System, Continue)));
        content.Add(Flat("plain", $"Search this {Device.Kind} for it", () => SearchBios(Continue)));
        if (game.System == SystemId.Xbox) content.Add(Flat("plain", "Read about these files on xemu's page", () => OpenPage(XboxGuide)));
        if (isSony) content.Add(Flat("plain", "Play without it, for homemade games", () => { own?.Cancel(); CloseOverlay(); Start(game); }));
        content.Add(Flat("plain", "Cancel", () => { own?.Cancel(); CloseOverlay(); }));
        OpenOverlay($"{console} {(isSony ? "system software" : "BIOS")}", [.. content]);
        return true;
    }
}
