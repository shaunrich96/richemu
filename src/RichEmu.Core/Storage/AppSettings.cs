using System.Text.Json;
using System.Text.Json.Serialization;

namespace RichEmu.Core.Storage;

public enum ScaleMode { Fit, WholePixels, Stretch }
/// <summary>How the games on a shelf are sorted.</summary>
public enum GameOrder { Title, RecentlyPlayed, RecentlyAdded, MostPlayed, Released, Console }

public sealed record AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public ScaleMode Scale { get; init; } = ScaleMode.Fit;
    public bool Smooth { get; init; }
    public int Volume { get; init; } = 100;
    /// <summary>How many lines tall recorded videos are: 720 or 1080.</summary>
    public int RecordingHeight { get; init; } = 1080;
    /// <summary>1, 2 or 4 times the console's own resolution.</summary>
    public int N64Scale { get; init; } = 2;
    public int PspScale { get; init; } = 2;
    public int DreamcastScale { get; init; } = 2;
    public int GameCubeScale { get; init; } = 2;
    public int XboxScale { get; init; } = 2;
    public int VitaScale { get; init; } = 2;
    public int Ps2Scale { get; init; } = 2;
    /// <summary>A PlayStation 3 asks a lot of a computer as it is, so it starts at the console's own detail.</summary>
    public int Ps3Scale { get; init; } = 1;
    /// <summary>Draws SNES pictures dot by dot. About three times slower, and only a handful of games look different.</summary>
    public bool SnesAccurate { get; init; }
    /// <summary>A few early Genesis games misbehave with the 6-button pad.</summary>
    public bool GenesisSixButtons { get; init; } = true;
    /// <summary>Shows the running game on the player's Discord profile.</summary>
    public bool ShowOnDiscord { get; init; } = true;

    /// <summary>Download new versions and install them when the library opens.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>What other players see when playing together. Empty means the computer's name.</summary>
    public string PlayerName { get; init; } = "";

    /// <summary>Where saves are backed up and shared with the person's other computers. Empty means nowhere.</summary>
    public string SaveFolder { get; init; } = "";
    public GameOrder LibraryOrder { get; init; } = GameOrder.Title;

    public static AppSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }
    /// <summary>Returns false if the file could not be written.</summary>
    public bool Save(string path)
    {
        try { AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, Json)); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Where everything RichEMU writes is kept.</summary>
public sealed class AppPaths(string root)
{
    public static AppPaths Default { get; } = new(Environment.GetEnvironmentVariable("RICHEMU_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RichEMU")) { Recordings = RecordingsFolder() };

    private static string RecordingsFolder()
    {
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return Environment.GetEnvironmentVariable("RICHEMU_HOME") is { } home ? Path.Combine(home, "recordings")
            : Path.Combine(videos.Length > 0 ? videos : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "RichEMU");
    }

    public string Root { get; } = root;
    public string Library => Path.Combine(Root, "library.db");
    public string Saves => Path.Combine(Root, "saves");
    public string Art => Path.Combine(Root, "art");
    public string Controls => Path.Combine(Root, "controls.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Account => Path.Combine(Root, "account.bin");
    /// <summary>The PSP's memory stick, where its games keep their saves.</summary>
    public string PspMemoryStick => Path.Combine(Root, "psp");
    /// <summary>Other files that engines keep for themselves. Saves are not among them.</summary>
    public string EngineFiles => Path.Combine(Root, "engines");
    /// <summary>Copies of games that an engine needs in a different form.</summary>
    public string Cache => Path.Combine(Root, "cache");
    /// <summary>System files of the consoles that can't start without them. The person puts them here.</summary>
    public string Bios => Path.Combine(Root, "bios");
    /// <summary>A newer version's installer, waiting to be run.</summary>
    public string Updates => Path.Combine(Root, "updates");
    /// <summary>What was last backed up, and saves on their way in.</summary>
    public string Sync => Path.Combine(Root, "sync");
    public string Badges => Path.Combine(Root, "badges");
    /// <summary>Recorded videos: a folder among the person's own videos, where they are easy to find.</summary>
    public string Recordings { get; init; } = Path.Combine(root, "recordings");
}
