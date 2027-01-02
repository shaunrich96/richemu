using System.Text.Json;
using System.Text.Json.Serialization;

namespace RichEmu.Core.Storage;

public enum ScaleMode { Fit, WholePixels, Stretch }
/// <summary>How the games on a shelf are sorted.</summary>
public enum GameOrder { Title, RecentlyPlayed, RecentlyAdded, MostPlayed, Released, Console }

/// <summary>Makes the picture look like an old television's.</summary>
public enum ScreenFilter { Off, Scanlines, Crt, CurvedCrt }

public sealed record AppSettings
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true };

    public ScaleMode Scale { get; init; } = ScaleMode.Fit;
    public bool Smooth { get; init; }
    /// <summary>Only for consoles that were played on a television; see <see cref="Systems.UsedTelevision"/>.</summary>
    public ScreenFilter Filter { get; init; }
    public int Volume { get; init; } = 100;
    /// <summary>How clearly the buttons on a touchscreen are drawn, in percent. 0 hides them.</summary>
    public int TouchButtons { get; init; } = 60;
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
    /// <summary>A wide picture in games that were made for a 4:3 television, where a patch or the engine can give one. Off, as on the console.</summary>
    public bool Widescreen { get; init; }
    /// <summary>60 pictures a second in games that ran at 30, where someone made a patch for it. Off, as on the console.</summary>
    public bool SixtyFps { get; init; }
    /// <summary>Find, download and use texture packs, and sharpen the textures of consoles whose engines can. Off, as on the console.</summary>
    public bool HdTextures { get; init; }
    /// <summary>A few early Genesis games misbehave with the 6-button pad.</summary>
    public bool GenesisSixButtons { get; init; } = true;
    /// <summary>How many frames sooner than the console the older systems show what a button does: 0, 1 or 2.</summary>
    public int RunAhead { get; init; } = 1;
    /// <summary>Shows the running game on the player's Discord profile.</summary>
    public bool ShowOnDiscord { get; init; } = true;

    /// <summary>Download new versions and install them when the library opens.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>What other players see when playing together. Empty means the computer's name.</summary>
    public string PlayerName { get; init; } = "";

    /// <summary>Where saves are backed up and shared with the person's other computers. Empty means nowhere.</summary>
    public string SaveFolder { get; init; } = "";
    public GameOrder LibraryOrder { get; init; } = GameOrder.Title;

    /// <summary>The console's detail setting, or null if its engine has none.</summary>
    public int? DetailFor(SystemId system) => system switch
    {
        SystemId.N64 => N64Scale, SystemId.Psp => PspScale, SystemId.Dreamcast => DreamcastScale, SystemId.GameCube => GameCubeScale,
        SystemId.Xbox => XboxScale, SystemId.Vita => VitaScale, SystemId.Ps2 => Ps2Scale, SystemId.Ps3 => Ps3Scale, _ => null,
    };

    public AppSettings WithDetail(SystemId system, int scale) => system switch
    {
        SystemId.N64 => this with { N64Scale = scale }, SystemId.Psp => this with { PspScale = scale }, SystemId.Dreamcast => this with { DreamcastScale = scale },
        SystemId.GameCube => this with { GameCubeScale = scale }, SystemId.Xbox => this with { XboxScale = scale }, SystemId.Vita => this with { VitaScale = scale },
        SystemId.Ps2 => this with { Ps2Scale = scale }, SystemId.Ps3 => this with { Ps3Scale = scale }, _ => this,
    };

    /// <summary>These settings with one game's own choices in place of the general ones. Never save the result as the general settings.</summary>
    public AppSettings For(SystemId system, GameSettings game) =>
        (game.Detail is { } detail ? WithDetail(system, detail) : this) with
        {
            Scale = game.Scale ?? Scale, Smooth = game.Smooth ?? Smooth, Filter = game.Filter ?? Filter, SnesAccurate = game.SnesAccurate ?? SnesAccurate,
            Widescreen = game.Widescreen ?? Widescreen, SixtyFps = game.SixtyFps ?? SixtyFps, HdTextures = game.HdTextures ?? HdTextures,
        };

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
    /// <summary>Choices made for one game only; see <see cref="GameSettingsStore"/>.</summary>
    public string GameSettings => Path.Combine(Root, "game-settings");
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
    /// <summary>The PCSX2 project's collection of widescreen and 60 fps patches, as downloaded.</summary>
    public string Ps2Patches => Path.Combine(Root, "ps2-patches.zip");
    /// <summary>A newer version's installer, waiting to be run.</summary>
    public string Updates => Path.Combine(Root, "updates");
    /// <summary>What was last backed up, and saves on their way in.</summary>
    public string Sync => Path.Combine(Root, "sync");
    public string Badges => Path.Combine(Root, "badges");
    /// <summary>Recorded videos: a folder among the person's own videos, where they are easy to find.</summary>
    public string Recordings { get; init; } = Path.Combine(root, "recordings");
}
