using System.Text.Json;
using System.Text.Json.Serialization;

namespace RichEmu.Core.Storage;

public enum ScaleMode { Fit, WholePixels, Stretch }

public sealed record AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public ScaleMode Scale { get; init; } = ScaleMode.Fit;
    public bool Smooth { get; init; }
    public int Volume { get; init; } = 100;
    /// <summary>1, 2 or 4 times the console's own resolution.</summary>
    public int N64Scale { get; init; } = 2;
    public int PspScale { get; init; } = 2;
    /// <summary>A few early Genesis games misbehave with the 6-button pad.</summary>
    public bool GenesisSixButtons { get; init; } = true;

    public static AppSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }
    public void Save(string path) => AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, Json));
}

/// <summary>Where everything RichEMU writes is kept.</summary>
public sealed class AppPaths(string root)
{
    public static AppPaths Default { get; } = new(Environment.GetEnvironmentVariable("RICHEMU_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RichEMU"));

    public string Root { get; } = root;
    public string Library => Path.Combine(Root, "library.db");
    public string Saves => Path.Combine(Root, "saves");
    public string Art => Path.Combine(Root, "art");
    public string Controls => Path.Combine(Root, "controls.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Account => Path.Combine(Root, "account.bin");
    /// <summary>The PSP's memory stick, where its games keep their saves.</summary>
    public string PspMemoryStick => Path.Combine(Root, "psp");
    public string Badges => Path.Combine(Root, "badges");
}
