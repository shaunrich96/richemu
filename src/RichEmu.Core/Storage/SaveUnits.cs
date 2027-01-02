using System.Text.RegularExpressions;

namespace RichEmu.Core.Storage;

public enum SaveKind { Battery, State, Xbox, Psp, Ps2Card1, Ps2Card2, Ps3, Vita }

/// <summary>Files that only make sense together, such as one game's battery save or one folder on a memory card. They are backed up, compared and replaced as one.</summary>
public sealed partial class SaveUnit
{
    private static readonly (SaveKind Kind, string Name)[] KindNames =
    [
        (SaveKind.Battery, "battery"), (SaveKind.Xbox, "xbox"), (SaveKind.Psp, "psp"),
        (SaveKind.Ps2Card1, "ps2-card1"), (SaveKind.Ps2Card2, "ps2-card2"), (SaveKind.Ps3, "ps3"), (SaveKind.Vita, "vita"),
    ];
    private const string Disk = "disk.qcow2", Eeprom = "eeprom.bin", Pointer = "shared-card.txt", Superblock = "_pcsx2_superblock";

    private readonly AppPaths _paths;
    private SaveUnit(AppPaths paths, SaveKind kind, int slot, string name) => (_paths, Kind, Slot, Name) = (paths, kind, slot, name);

    public SaveKind Kind { get; }
    /// <summary>The save state's slot, from 0.</summary>
    public int Slot { get; }
    /// <summary>The game's id, or the name that the game gave its save folder.</summary>
    public string Name { get; }
    /// <summary>The same on every computer: a kind, a slash and a name.</summary>
    public string Key => $"{Group(Kind, Slot)}/{Name}";

    /// <summary>Set when the save belongs to one game's id. The others are found by the console they are for.</summary>
    public string? GameId => Kind is SaveKind.Battery or SaveKind.State or SaveKind.Xbox ? Name : null;
    public SystemId? System => Kind switch
    {
        SaveKind.Xbox => SystemId.Xbox, SaveKind.Psp => SystemId.Psp, SaveKind.Ps2Card1 or SaveKind.Ps2Card2 => SystemId.Ps2, SaveKind.Ps3 => SystemId.Ps3, SaveKind.Vita => SystemId.Vita, _ => null,
    };
    /// <summary>Whether playing this game could read or change the save. Consoles with a shared memory card let every game see all of it.</summary>
    public bool MayBeUsedBy(string gameId, SystemId system) => GameId is { } id ? id == gameId || Kind == SaveKind.Battery && system == SystemId.Ps1 && id.StartsWith("ps1-") : System == system;

    /// <summary>
    /// The discs of a PlayStation game share the battery save of one of them, and the other discs' folders name that one in a small file.
    /// That file takes the place of the disc's own save, so replacing one with the other works like any newer save.
    /// </summary>
    public static string CardOwner(AppPaths paths, string gameId)
    {
        try { return File.ReadAllText(Path.Combine(paths.Saves, gameId, Pointer)).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return gameId; }
    }

    private static string Group(SaveKind kind, int slot) => kind == SaveKind.State ? $"state{slot + 1}" : KindNames.First(k => k.Kind == kind).Name;

    public static IEnumerable<string> Groups => [.. KindNames.Select(k => k.Name), .. Enumerable.Range(0, SaveStore.Slots).Select(slot => Group(SaveKind.State, slot))];

    /// <summary>Null if this isn't the name of a save, whatever a file or folder claims.</summary>
    public static SaveUnit? FromKey(AppPaths paths, string key)
    {
        int slash = key.IndexOf('/');
        if (slash < 0) return null;
        string group = key[..slash], name = key[(slash + 1)..];
        if (!IsName(name) || name[0] == '.' || name.StartsWith("_pcsx2_", StringComparison.OrdinalIgnoreCase)) return null;
        var (kind, slot) = (default(SaveKind), 0);
        if (group.StartsWith("state") && int.TryParse(group.AsSpan(5), out int number) && number is >= 1 and <= SaveStore.Slots && group == $"state{number}") (kind, slot) = (SaveKind.State, number - 1);
        else if (KindNames.FirstOrDefault(k => k.Name == group) is { Name: not null } known) kind = known.Kind;
        else return null;
        var unit = new SaveUnit(paths, kind, slot, name);
        return unit.GameId is null || GameIdShape().IsMatch(name) ? unit : null;
    }

    /// <summary>Every save on this computer.</summary>
    public static IReadOnlyList<SaveUnit> Local(AppPaths paths)
    {
        var found = new List<SaveUnit>();
        void Add(string group, string name) { if (FromKey(paths, $"{group}/{name}") is { } unit && unit.Files().Count > 0) found.Add(unit); }
        foreach (string folder in Folders(paths.Saves))
        {
            string id = Path.GetFileName(folder);
            Add("battery", id);
            // An Xbox keeps part of each save state on its disk, so those travel with the disk.
            if (!File.Exists(XboxFile(paths, id, ".qcow2"))) for (int slot = 0; slot < SaveStore.Slots; slot++) Add(Group(SaveKind.State, slot), id);
        }
        string xbox = Path.Combine(paths.EngineFiles, "xbox");
        if (Directory.Exists(xbox)) foreach (string disk in Directory.GetFiles(xbox, "*.qcow2")) Add("xbox", Path.GetFileNameWithoutExtension(disk));
        foreach (var (kind, name) in KindNames)
            if (Shelf(paths, kind) is { } shelf) foreach (string folder in Folders(shelf)) Add(name, Path.GetFileName(folder));
        return found;
    }

    private static string[] Folders(string path) => Directory.Exists(path) ? Directory.GetDirectories(path) : [];
    private static string XboxFile(AppPaths paths, string id, string ending) => Path.Combine(paths.EngineFiles, "xbox", id + ending);

    /// <summary>The folder in which a console keeps one folder for each save.</summary>
    private static string? Shelf(AppPaths paths, SaveKind kind) => kind switch
    {
        SaveKind.Psp => Path.Combine(paths.PspMemoryStick, "PSP", "SAVEDATA"),
        SaveKind.Ps2Card1 => Path.Combine(paths.EngineFiles, "ps2", "memcards", "Card1.ps2"),
        SaveKind.Ps2Card2 => Path.Combine(paths.EngineFiles, "ps2", "memcards", "Card2.ps2"),
        SaveKind.Ps3 => Path.Combine(paths.EngineFiles, "ps3", "dev_hdd0", "home", "00000001", "savedata"),
        SaveKind.Vita => Path.Combine(paths.EngineFiles, "vita", "fs", "ux0", "user", "00", "savedata"),
        _ => null,
    };

    /// <summary>The save's files that exist here: the name each has in a backup, and where it is.</summary>
    public IReadOnlyList<(string Name, string Path)> Files()
    {
        if (Shelf(_paths, Kind) is { } shelf)
        {
            string root = Path.Combine(shelf, Name);
            if (!Directory.Exists(root)) return [];
            return [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => (Name: Path.GetRelativePath(root, path).Replace('\\', '/'), Path: path)).Where(f => Target(f.Name) is not null).OrderBy(f => f.Name, StringComparer.Ordinal)];
        }
        string[] names = Kind switch
        {
            SaveKind.Battery => ["battery.sav", Pointer],
            SaveKind.State => [$"slot{Slot}.png", $"slot{Slot}.state"],
            _ => [Disk, Eeprom, .. Enumerable.Range(0, SaveStore.Slots).SelectMany(slot => new[] { $"slot{slot}.png", $"slot{slot}.state" })],
        };
        var files = names.Select(name => (Name: name, Path: Target(name)!)).ToList();
        if (Kind == SaveKind.Xbox)
        {
            // Older versions gave all games one console; its identity is part of some games' saves.
            int at = files.FindIndex(f => f.Name == Eeprom);
            if (!File.Exists(files[at].Path)) files[at] = (Eeprom, Path.Combine(_paths.EngineFiles, "xbox", "eeprom.bin"));
        }
        files.RemoveAll(f => !File.Exists(f.Path));
        // What is left without the file that matters is no save.
        string needed = Kind switch { SaveKind.Battery => "", SaveKind.State => $"slot{Slot}.state", _ => Disk };
        return needed == "" || files.Any(f => f.Name == needed) ? files : [];
    }

    /// <summary>Where a file from a backup goes. Null for anything that isn't part of this save, so that a backup can never write elsewhere.</summary>
    public string? Target(string name)
    {
        if (Shelf(_paths, Kind) is { } shelf)
        {
            string[] parts = name.Split('/');
            return parts.All(IsName) && !parts.Any(p => p.StartsWith("_pcsx2_deleted_")) ? Path.Combine([shelf, Name, .. parts]) : null;
        }
        string game = Path.Combine(_paths.Saves, Name);
        return Kind switch
        {
            SaveKind.Battery => name is "battery.sav" or Pointer ? Path.Combine(game, name) : null,
            SaveKind.State => name == $"slot{Slot}.state" || name == $"slot{Slot}.png" ? Path.Combine(game, name) : null,
            _ => name == Disk ? XboxFile(_paths, Name, ".qcow2") : name == Eeprom ? XboxFile(_paths, Name, ".eeprom.bin") : SlotFile().IsMatch(name) ? Path.Combine(game, name) : null,
        };
    }

    /// <summary>A PlayStation 2 memory card has to be formatted before its saves are seen. This is the part that says so, or null if there is none.</summary>
    public byte[]? CardFormat()
    {
        if (CardFormatPath is not { } path || !File.Exists(path)) return null;
        byte[] data = File.ReadAllBytes(path);
        return IsCardFormat(data) ? data : null;
    }
    private string? CardFormatPath => Kind is SaveKind.Ps2Card1 or SaveKind.Ps2Card2 ? Path.Combine(Shelf(_paths, Kind)!, Superblock) : null;
    private static bool IsCardFormat(byte[] data) => data.Length is >= 512 and <= 65536 && data.AsSpan().StartsWith("Sony PS2 Memory Card Format "u8);

    /// <summary>Formats a new card like the one the save comes from. A card that is already formatted stays as it is.</summary>
    public void FormatCard(byte[] format)
    {
        if (CardFormatPath is { } path && IsCardFormat(format) && CardFormat() is null) AtomicFile.Write(path, format);
    }

    /// <summary>One part of a path that means the same on every computer.</summary>
    private static bool IsName(string name) => name.Length is > 0 and < 200 && name[^1] is not ('.' or ' ') && !name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c));

    [GeneratedRegex("^[A-Za-z0-9_-]+$")] private static partial Regex GameIdShape();
    [GeneratedRegex(@"^slot[0-9]\.(state|png)$")] private static partial Regex SlotFile();
}
