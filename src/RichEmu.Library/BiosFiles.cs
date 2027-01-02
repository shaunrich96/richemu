using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>The files from consoles that engines look for. The Xbox needs two.</summary>
public enum BiosKind { Ps2, XboxBoot, XboxBios, Ps3, Vita, VitaFonts, Ps1, Saturn, Dreamcast }

/// <param name="Detail">More about it that a person can use, such as its region. May be empty.</param>
/// <param name="IsReplacement">A free replacement instead of the console maker's own.</param>
public sealed record BiosFile(string Path, BiosKind Kind, string Detail = "", bool IsReplacement = false);

/// <summary>Recognizes console BIOS files whatever they are called, and puts them where the engines look.</summary>
public static class BiosFiles
{
    /// <summary>
    /// The name of the free PlayStation 2 BIOS in the BIOS folder. The engine takes the first by name, after any in the folder
    /// "ps2", and ~ comes after letters and digits, so a real one always goes before it.
    /// </summary>
    public const string OpenPs2 = "~OpenPS2BIOS.bin";

    private const string Unused = "not used";
    private const long LargestBios = 8 << 20, LargestZip = 64 << 20;
    private static readonly string[] Endings = [".bin", ".rom", ".rom0", ".bios", ".pup", ".zip", ""];

    public static SystemId System(this BiosKind kind) => kind switch
    {
        BiosKind.Ps2 => SystemId.Ps2, BiosKind.Ps3 => SystemId.Ps3, BiosKind.Vita or BiosKind.VitaFonts => SystemId.Vita, BiosKind.Ps1 => SystemId.Ps1,
        BiosKind.Saturn => SystemId.Saturn, BiosKind.Dreamcast => SystemId.Dreamcast, _ => SystemId.Xbox,
    };

    public static string Label(this BiosKind kind) => kind switch
    {
        BiosKind.Ps2 => "PlayStation 2 BIOS", BiosKind.XboxBoot => "Xbox boot ROM", BiosKind.XboxBios => "Xbox BIOS", BiosKind.Ps3 => "PlayStation 3 system software",
        BiosKind.Vita => "PS Vita system software", BiosKind.VitaFonts => "PS Vita fonts", BiosKind.Ps1 => "PlayStation BIOS", BiosKind.Saturn => "Saturn BIOS", _ => "Dreamcast BIOS",
    };

    /// <param name="wanted">The console the person says it is for. Some files can't be told apart by what is in them.</param>
    public static BiosFile? Recognize(string path, SystemId? wanted = null)
    {
        try
        {
            if (FirmwareFiles.Recognize(path) is { } console) return new(path, console != "PS Vita" ? BiosKind.Ps3 : Path.GetFileName(path).StartsWith("PSP2", StringComparison.OrdinalIgnoreCase) ? BiosKind.VitaFonts : BiosKind.Vita);
            long size = new FileInfo(path).Length;
            if (size != 512 && size is < 256 << 10 or > LargestBios) return null;
            string name = Path.GetFileName(path).ToLowerInvariant();
            bool Named(params string[] words) => words.Any(name.Contains);
            byte[] data = File.ReadAllBytes(path);
            if (size == 512) return data is [0x33, 0xC0, .., 0x02, 0xEE] || wanted == SystemId.Xbox ? new(path, BiosKind.XboxBoot) : null;
            if (size >= 1 << 20 && Ps2Version(data) is { } version) return new(path, BiosKind.Ps2, version, Path.GetFileName(path) == OpenPs2);
            if (size == 512 << 10 && (data.AsSpan(1, 4).SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x08, 0x3C, 0x3F]) || data.AsSpan(0x12C).StartsWith("PS compatible"u8)))
                return new(path, BiosKind.Ps1, Region(data[0x7FF51] == ' ' ? (char)data[0x7FF52] : 'A'));
            if (size == 512 << 10 && (wanted == SystemId.Saturn || wanted is null && Named("saturn", "sega_101", "mpr-17933"))) return new(path, BiosKind.Saturn);
            if (size is 256 << 10 or 512 << 10 or 1 << 20 && (wanted == SystemId.Xbox || wanted is null && Named("xbox", "complex"))) return new(path, BiosKind.XboxBios);
            if (size == 2 << 20 && (wanted == SystemId.Dreamcast || wanted is null && Named("dc_boot", "dreamcast"))) return new(path, BiosKind.Dreamcast);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Region(char letter) => letter switch { 'J' => "Japan", 'E' => "Europe", 'H' => "Asia", 'C' => "China", _ => "America" };

    /// <summary>The console's BIOS holds a table of 16-byte entries, name, extra and size, that starts with RESET. ROMVER is the one with its version, such as 0220EC20060905.</summary>
    private static string? Ps2Version(byte[] data)
    {
        static int SizeAt(byte[] data, int entry) => BitConverter.ToInt32(data, entry + 12);
        for (int start = 0; start + 16 <= data.Length; start += 16)
        {
            if (!data.AsSpan(start).StartsWith("RESET\0"u8)) continue;
            long at = 0;
            for (int entry = start; entry + 16 <= data.Length && data[entry] != 0; entry += 16)
            {
                int size = SizeAt(data, entry);
                if (size < 0) return null;
                if (data.AsSpan(entry).StartsWith("ROMVER\0"u8) && at + 14 <= data.Length)
                {
                    string text = Encoding.ASCII.GetString(data, (int)at, 14);
                    return text[..4].All(char.IsAsciiDigit) ? $"{Region(text[4])}, version {int.Parse(text[..2])}.{text[2..4]}" : null;
                }
                at += (size + 15L) & ~15L;
            }
            return null;
        }
        return null;
    }

    /// <summary>What the engines find in the BIOS folder now, the preferred file of each kind first.</summary>
    public static IReadOnlyList<BiosFile> Installed(string folder)
    {
        List<BiosFile> found = [];
        foreach (var (place, wanted) in new[] { (Path.Combine(folder, "ps2"), SystemId.Ps2), (Path.Combine(folder, "xbox"), SystemId.Xbox), (folder, (SystemId?)null) })
        {
            if (!Directory.Exists(place)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(place).Order(StringComparer.Ordinal))
                    if (Recognize(file, wanted) is { } bios && (wanted is null ? bios.Kind.System() != SystemId.Xbox : bios.Kind.System() == wanted)
                        && (bios.Kind != BiosKind.Dreamcast || Path.GetFileName(file).Equals("dc_boot.bin", StringComparison.OrdinalIgnoreCase))) found.Add(bios);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>Whether games of this console can't start with these files.</summary>
    public static bool IsMissing(SystemId system, IReadOnlyList<BiosFile> installed) => system switch
    {
        SystemId.Xbox => !installed.Any(f => f.Kind == BiosKind.XboxBoot) || !installed.Any(f => f.Kind == BiosKind.XboxBios),
        SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita => !installed.Any(f => f.Kind.System() == system && f.Kind != BiosKind.VitaFonts),
        _ => false,
    };

    /// <summary>Copies a BIOS file, or those inside a .zip, into the BIOS folder. Returns what was recognized; nothing else is kept.</summary>
    public static IReadOnlyList<BiosFile> Add(string path, string folder, SystemId? wanted = null)
    {
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return Recognize(path, wanted) is { } bios ? [Keep(bios, folder)] : [];
        return Unpack(path, unpacked => unpacked.Select(f => Recognize(f, wanted)).OfType<BiosFile>().Select(f => Keep(f, folder)).ToList()) ?? [];
    }

    private static T? Unpack<T>(string path, Func<IReadOnlyList<string>, T> use) where T : class
    {
        string? temporary = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries.Where(e => e.Name != "" && e.Length is 512 or >= 128 << 10 and <= LargestBios).Take(50).ToList();
            if (entries.Count == 0) return null;
            temporary = Directory.CreateTempSubdirectory("richemu-bios-").FullName;
            List<string> files = [];
            foreach (var entry in entries)
            {
                // A folder each, because entries in different folders may share a name; its companions have the same folder in the .zip.
                string place = Directory.CreateDirectory(Path.Combine(temporary, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.FullName[..^entry.Name.Length])))[..16])).FullName;
                string target = Path.Combine(place, Path.GetFileName(entry.Name.Replace('\\', '/')));
                using var from = entry.Open();
                using (var to = File.Create(target))
                {
                    var buffer = new byte[1 << 16];
                    long total = 0;
                    for (int read; (read = from.Read(buffer)) > 0;) { if ((total += read) > LargestBios) return null; to.Write(buffer, 0, read); }
                }
                files.Add(target);
            }
            return use(files);
        }
        catch (InvalidDataException) { return null; }
        finally { if (temporary is not null) try { Directory.Delete(temporary, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static BiosFile Keep(BiosFile bios, string folder)
    {
        if (bios.Kind is BiosKind.Ps3 or BiosKind.Vita or BiosKind.VitaFonts) { FirmwareFiles.Add(bios.Path, folder); return bios; }
        string place = bios.Kind switch { BiosKind.Ps2 => Path.Combine(folder, "ps2"), BiosKind.XboxBoot or BiosKind.XboxBios => Path.Combine(folder, "xbox"), _ => folder };
        string name = Path.GetFileName(bios.Path);
        if (bios.Kind == BiosKind.Dreamcast) name = "dc_boot.bin";
        if (bios.Kind == BiosKind.Saturn && !name.Contains("saturn", StringComparison.OrdinalIgnoreCase)) name = "saturn " + name; // the engine goes by the name
        Directory.CreateDirectory(place);
        string target = Path.Combine(place, name);
        if (Path.GetFullPath(bios.Path).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return bios;
        // Engines use one of these at a time, so what the person added last takes the place of the one before. That one is set aside, not deleted.
        if (bios.Kind is BiosKind.Ps2 or BiosKind.XboxBoot or BiosKind.XboxBios or BiosKind.Dreamcast)
            foreach (var old in Installed(folder).Where(f => f.Kind == bios.Kind && Path.GetDirectoryName(f.Path) == place))
            {
                if (Same(old.Path, bios.Path)) return bios;
                SetAside(old.Path);
            }
        else if (Installed(folder).Any(f => f.Kind == bios.Kind && Same(f.Path, bios.Path))) return bios;
        if (File.Exists(target)) SetAside(target);
        Copy(bios.Path, target);
        // Parts that only some PlayStation 2 games need lie beside the BIOS, under the same name.
        if (bios.Kind == BiosKind.Ps2)
            foreach (string ending in new[] { ".rom1", ".rom2", ".erom" })
                if (File.Exists(Path.ChangeExtension(bios.Path, ending))) Copy(Path.ChangeExtension(bios.Path, ending), Path.ChangeExtension(target, ending));
        return bios with { Path = target };
    }

    private static void SetAside(string file)
    {
        string place = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(file)!, Unused)).FullName, stem = Path.GetFileNameWithoutExtension(file), ending = Path.GetExtension(file);
        string target = Path.Combine(place, stem + ending);
        for (int n = 2; File.Exists(target); n++) target = Path.Combine(place, $"{stem} {n}{ending}");
        File.Move(file, target);
    }

    private static void Copy(string from, string to)
    {
        string part = to + ".part";
        try { File.Copy(from, part, true); File.SetAttributes(part, FileAttributes.Normal); File.Move(part, to, true); }
        catch { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
    }

    private static bool Same(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    /// <summary>
    /// Looks through folders, a few levels deep, for BIOS files of the kinds that the BIOS folder lacks, and adds the first of each.
    /// Only reads what it finds there. Files that are in the cloud and not on this computer are left alone, because opening one would download it.
    /// </summary>
    public static IReadOnlyList<BiosFile> Search(IEnumerable<string> places, string folder, CancellationToken cancel = default)
    {
        const FileAttributes cloud = (FileAttributes)0x400000 | (FileAttributes)0x40000;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Offline | cloud };
        var have = Installed(folder).Where(f => !f.IsReplacement).Select(f => f.Kind).ToHashSet();
        string own = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        List<BiosFile> added = [];
        foreach (string place in places.Where(Directory.Exists).Select(Path.GetFullPath).Distinct())
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(place, "*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (file.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;
                    string ending = Path.GetExtension(file).ToLowerInvariant();
                    if (!Endings.Contains(ending)) continue;
                    try
                    {
                        if (ending == ".zip")
                        {
                            if (new FileInfo(file).Length <= LargestZip && Unpack(file, all => all.Select(f => Recognize(f)).OfType<BiosFile>().Where(f => have.Add(f.Kind)).Select(f => Keep(f, folder)).ToList()) is { } inside) added.AddRange(inside);
                        }
                        else if (Recognize(file) is { IsReplacement: false } bios && have.Add(bios.Kind)) added.Add(Keep(bios, folder));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // one bad file must not stop the search
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return added;
    }
}
