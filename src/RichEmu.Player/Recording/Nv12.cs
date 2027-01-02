using System.Runtime.Intrinsics;

namespace RichEmu.Player.Recording;

/// <summary>Turns pictures into the form that video encoders take: BT.709 colors in the range that video players expect.</summary>
public static class Nv12
{
    public static void Convert(ReadOnlySpan<uint> argb, int width, int height, Span<byte> nv12)
    {
        for (int y = 0; y < height; y++) Brightness(argb.Slice(y * width, width), nv12.Slice(y * width, width));
        var color = nv12[(width * height)..];
        for (int y = 0; y < height; y += 2) Color(argb.Slice(y * width, width), argb.Slice((y + 1) * width, width), color.Slice(y / 2 * width, width));
    }

    private static void Brightness(ReadOnlySpan<uint> row, Span<byte> target)
    {
        int x = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var (low, half, black) = (Vector256.Create(0xFFu), Vector256.Create(128u), Vector256.Create(16u));
            Vector256<uint> Eight(ReadOnlySpan<uint> from)
            {
                var p = Vector256.Create(from);
                return (((p >>> 16 & low) * 47u + (p >>> 8 & low) * 157u + (p & low) * 16u + half) >>> 8) + black;
            }
            for (; x + 16 <= row.Length; x += 16)
            {
                var wide = Vector256.Narrow(Eight(row[x..]), Eight(row[(x + 8)..]));
                Vector128.Narrow(wide.GetLower(), wide.GetUpper()).CopyTo(target[x..]);
            }
        }
        for (; x < row.Length; x++)
        {
            uint p = row[x];
            target[x] = (byte)(((p >> 16 & 0xFF) * 47 + (p >> 8 & 0xFF) * 157 + (p & 0xFF) * 16 + 128 >> 8) + 16);
        }
    }

    private static void Color(ReadOnlySpan<uint> above, ReadOnlySpan<uint> below, Span<byte> target)
    {
        below = below[..above.Length];
        target = target[..above.Length];
        for (int x = 0; x + 1 < above.Length; x += 2)
        {
            uint a = above[x], b = above[x + 1], c = below[x], d = below[x + 1];
            // Four pixels at once: each sum has room to grow into the gap above it.
            uint g = (a >> 8 & 0xFF) + (b >> 8 & 0xFF) + (c >> 8 & 0xFF) + (d >> 8 & 0xFF);
            uint rb = (a & 0xFF00FF) + (b & 0xFF00FF) + (c & 0xFF00FF) + (d & 0xFF00FF);
            int red = (int)(rb >> 16), green = (int)g, blue = (int)(rb & 0xFFFF);
            target[x] = (byte)((-26 * red - 86 * green + 112 * blue + 512 >> 10) + 128);
            target[x + 1] = (byte)((112 * red - 102 * green - 10 * blue + 512 >> 10) + 128);
        }
    }
}
