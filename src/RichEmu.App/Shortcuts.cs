using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Player;
using SkiaSharp;

namespace RichEmu.App;

/// <summary>Makes a Windows icon from a game's artwork.</summary>
public static class IconBuilder
{
    private static readonly int[] Sizes = [16, 32, 48, 256];

    public static byte[] Build(byte[] image)
    {
        using var picture = SKImage.FromEncodedData(image) ?? throw new InvalidDataException("This picture can't be read.");
        var pictures = Sizes.Select(size => size == 256 ? Png(picture, size) : Bitmap(picture, size)).ToList();
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)Sizes.Length);
        int at = 6 + 16 * Sizes.Length;
        for (int i = 0; i < Sizes.Length; i++)
        {
            writer.Write((byte)Sizes[i]); writer.Write((byte)Sizes[i]); // 256 is written as 0
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(pictures[i].Length); writer.Write(at);
            at += pictures[i].Length;
        }
        foreach (var data in pictures) writer.Write(data);
        return file.ToArray();
    }

    private static SKBitmap Draw(SKImage picture, int size)
    {
        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        float scale = Math.Min((float)size / picture.Width, (float)size / picture.Height), w = picture.Width * scale, h = picture.Height * scale;
        canvas.DrawImage(picture, SKRect.Create((size - w) / 2, (size - h) / 2, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return bitmap;
    }

    private static byte[] Png(SKImage picture, int size)
    {
        using var bitmap = Draw(picture, size);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // Small sizes are stored the old way, which every part of Windows understands.
    private static byte[] Bitmap(SKImage picture, int size)
    {
        using var bitmap = Draw(picture, size);
        int maskRow = (size + 31) / 32 * 4;
        var data = new byte[40 + size * size * 4 + maskRow * size];
        BinaryPrimitives.WriteInt32LittleEndian(data, 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), size);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), size * 2);
        data[12] = 1; data[14] = 32;
        var pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < size; y++) pixels.Slice((size - 1 - y) * bitmap.RowBytes, size * 4).CopyTo(data.AsSpan(40 + y * size * 4));
        return data;
    }
}

public sealed class ShortcutService(string desktop, string program, IReadOnlyList<string> programArguments, AppPaths paths)
{
    public static bool Available => OperatingSystem.IsWindows();

    /// <summary>Puts a shortcut on the desktop that opens the game straight into fullscreen. Returns its path.</summary>
    public string Create(Game game, IReadOnlyList<Game> library, byte[] picture)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Desktop shortcuts need Windows.");
        string icon = Path.Combine(paths.Root, "icons", game.Id + ".ico");
        AtomicFile.Write(icon, IconBuilder.Build(picture));
        string file = Path.Combine(desktop, FileName(game, library));
        WindowsShortcut.Save(file, program, Arguments(game), Path.GetDirectoryName(program)!, icon, $"Play {game.Title} in RichEMU");
        return file;
    }

    public string Arguments(Game game) => string.Join(' ', [.. programArguments.Select(a => $"\"{a}\""), "--play", game.Id]);

    /// <summary>The game's title, made safe for Windows and told apart from other games with the same title.</summary>
    public static string FileName(Game game, IReadOnlyList<Game> library)
    {
        string name = Safe(game.Title);
        // Compare the finished names: different titles can become the same file name.
        var same = library.Where(g => g.Id != game.Id && Safe(g.Title).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count > 0) name += $" ({ControlNames.Of(game.System)})";
        if (same.Any(g => g.System == game.System)) name += " " + game.Id[^6..];
        string stem = name.Split('.')[0].ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
        return (name.Length == 0 || reserved ? "Game " + name : name) + ".lnk";
    }

    private static string Safe(string title)
    {
        string name = string.Concat(title.Replace(": ", " - ").Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        return name.Length > 120 ? name[..120].TrimEnd() : name;
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class WindowsShortcut
{
    public static void Save(string file, string program, string arguments, string folder, string icon, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(program);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(folder);
            link.SetIconLocation(icon, 0);
            link.SetDescription(description);
            ((IPersistFile)link).Save(file, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    public static (string Program, string Arguments, string Icon) Read(string file)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(file, 0);
            var text = new char[1024];
            string Text() => new string(text).Split('\0')[0];
            link.GetPath(text, text.Length, 0, 4); string program = Text();
            Array.Clear(text); link.GetArguments(text, text.Length); string arguments = Text();
            Array.Clear(text); link.GetIconLocation(text, text.Length, out _); string icon = Text();
            return (program, arguments, icon);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] file, int size, nint findData, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
