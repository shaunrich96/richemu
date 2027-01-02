using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>Everything the library does differently on a computer and on a phone. The phone's is in src/RichEmu.Android.</summary>
public static class Device
{
    public static bool IsPhone => false;
    /// <summary>What to call this device in a sentence.</summary>
    public static string Kind => "PC";
    public static string Name => Environment.MachineName;
    public static bool IsOnFreeNetwork => true;

    public static void ShowLibrary(IApplicationLifetime? app) { if (app is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new LibraryWindow(); }

    public static PadDriver? Pads(LibraryView library) => new(TopLevel.GetTopLevel(library)!);

    /// <summary>Runs RichEMU once more, in a process of its own, until the game or the controls are closed.</summary>
    public static async Task RunAsync(string[] arguments, CancellationToken cancel)
    {
        var (program, prefix) = Program.Self();
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string argument in prefix.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(cancel);
    }

    public static void BringToFront(LibraryView library) => (TopLevel.GetTopLevel(library) as Window)?.Activate();
    public static void Close(LibraryView library) => (TopLevel.GetTopLevel(library) as Window)?.Close();

    public static string ShortcutLabel => ShortcutService.Available ? "Create desktop shortcut" : "Create desktop shortcut (Windows only)";

    /// <summary>Returns what to tell the person.</summary>
    public static string? CreateShortcut(Game game, IReadOnlyList<Game> all, byte[] picture, AppPaths paths)
    {
        if (!ShortcutService.Available) return "Desktop shortcuts are made on Windows.";
        var (program, prefix) = Program.Self();
        new ShortcutService(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), program, prefix, paths).Create(game, all, picture);
        return $"{game.Title} is on your desktop";
    }

    /// <summary>A text as this kind of device should say it.</summary>
    public static string Word(string text) => text;

    /// <summary>Where the licenses are, if the person can't simply open the app's folder.</summary>
    public static string? LicenseFolder => null;

    public static void OpenFolder(string folder) => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();

    // ---- the person's files, which need no permission here

    public static Task<bool> MayReadFilesAsync(LibraryView library) => Task.FromResult(true);
    public static Task<bool> AskToReadFilesAsync(LibraryView library) => Task.FromResult(true);
    public static IReadOnlyList<(string Name, string Path)> StorageRoots => [];
    /// <summary>Where files that were downloaded or copied here usually are.</summary>
    public static string[] LikelyFolders => [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)];

    // ---- updates

    public static bool CanUpdate => OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
    /// <summary>Starts a downloaded installer, where simply running it isn't enough.</summary>
    public static Func<ProcessStartInfo, bool>? StartSetup => null;
}
