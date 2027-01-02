using System.Globalization;
using System.Text.RegularExpressions;

namespace RichEmu.Core.Storage;

/// <summary>
/// One backup of a save. Its file is never changed once written and its name is unique, so a service such as OneDrive can't mix up two computers' files.
/// The name holds all that is needed to compare backups, which spares downloading ones that are only kept online.
/// </summary>
/// <param name="Step">One more than the backups it follows.</param>
/// <param name="Saved">When the save was made, in UTC. Only shown: clocks can be wrong, so nothing is decided by it.</param>
/// <param name="Content">A checksum of the files.</param>
/// <param name="Parents">The backups that this one follows. Two after two computers' saves were settled.</param>
public sealed partial record SaveVersion(string Id, int Step, DateTime Saved, string Computer, string Content, IReadOnlyList<string> Parents)
{
    private const string Time = "yyyy-MM-dd HH.mm.ss";

    public string FileName => $"{Step:D6} {Saved.ToString(Time, CultureInfo.InvariantCulture)} {Computer} {Id}-{Content}-{string.Join('.', Parents)}.zip";

    public static SaveVersion Create(int step, DateTime saved, string content, IEnumerable<string> parents) =>
        new(Convert.ToHexStringLower(Guid.NewGuid().ToByteArray().AsSpan(0, 6)), step, saved, ThisComputer, content, [.. parents.Distinct().Take(8)]);

    public static SaveVersion? Parse(string fileName)
    {
        if (Shape().Match(fileName) is not { Success: true } m || !int.TryParse(m.Groups[1].Value, out int step)
            || !DateTime.TryParseExact(m.Groups[2].Value, Time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var saved)) return null;
        return new SaveVersion(m.Groups[4].Value, step, saved, m.Groups[3].Value, m.Groups[5].Value, m.Groups[6].Value.Split('.', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string ThisComputer
    {
        get
        {
            string name = new([.. Environment.MachineName.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').Take(20)]);
            return name.Length > 0 ? name : "PC";
        }
    }

    /// <summary>The backups that no other one follows. More than one means that computers went on from the same save separately.</summary>
    public static IReadOnlyList<SaveVersion> Newest(IReadOnlyCollection<SaveVersion> versions)
    {
        var followed = versions.SelectMany(v => v.Parents).ToHashSet();
        return [.. versions.Where(v => !followed.Contains(v.Id)).OrderByDescending(v => v.Step).ThenByDescending(v => v.Saved).ThenBy(v => v.Id, StringComparer.Ordinal)];
    }

    /// <summary>Whether this backup was made from the other one, directly or through others.</summary>
    public bool Follows(string id, IReadOnlyCollection<SaveVersion> versions)
    {
        var known = versions.DistinctBy(v => v.Id).ToDictionary(v => v.Id);
        var seen = new HashSet<string>();
        var open = new Stack<string>(Parents);
        while (open.TryPop(out string? next))
        {
            if (next == id) return true;
            if (seen.Add(next) && known.TryGetValue(next, out var version)) foreach (string parent in version.Parents) open.Push(parent);
        }
        return false;
    }

    [GeneratedRegex(@"^(\d{6,9}) (\d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d) ([A-Za-z0-9-]{1,20}) ([0-9a-f]{12})-([0-9a-f]{16})-([0-9a-f.]*)\.zip$")] private static partial Regex Shape();
}
