using System.IO.Compression;

namespace RichEmu.Library;

public sealed record VitaInfo(string Id, string? Title, byte[]? IconPng);

/// <summary>Reads what a PS Vita game file (.vpk, or the same as a .zip) says about itself.</summary>
public static class VitaFiles
{
    private const string Info = "sce_sys/param.sfo";
    private const int LargestPart = 4 << 20;

    public static VitaInfo? Read(string path)
    {
        try { using var zip = ZipFile.OpenRead(path); return Read(zip); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static VitaInfo? Read(ZipArchive zip)
    {
        // Updates and add-ons can sit beside the game; only the game itself has the category "gd".
        foreach (var entry in zip.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith(Info, StringComparison.OrdinalIgnoreCase) && e.Length <= LargestPart))
        {
            try
            {
                var sfo = PspFiles.ParseSfo(Content(entry));
                string id = sfo.GetValueOrDefault("TITLE_ID", "");
                if (id.Length != 9 || !id.All(char.IsAsciiLetterOrDigit) || sfo.GetValueOrDefault("CATEGORY", "gd") is not ("gd" or "gda" or "gdb" or "gdc" or "gdd")) continue;
                string icon = entry.FullName[..^"param.sfo".Length] + "icon0.png";
                var picture = zip.Entries.FirstOrDefault(e => e.FullName.Equals(icon, StringComparison.OrdinalIgnoreCase) && e.Length is > 0 and <= LargestPart);
                return new VitaInfo(id, sfo.GetValueOrDefault("TITLE"), picture is null ? null : Content(picture));
            }
            catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { }
        }
        return null;
    }

    private static byte[] Content(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
