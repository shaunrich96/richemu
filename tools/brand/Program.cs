using System.Buffers.Binary;
using RichEmu.Player;
using SkiaSharp;

string root = args.Length > 0 ? args[0] : Path.GetFullPath("../..");
var neon = new SKColor(Logo.Color);

// The RichEMU name on a plain black square.
SKBitmap Icon(int size)
{
    var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
    using var canvas = new SKCanvas(bitmap);
    canvas.Clear(SKColors.Black);
    // 0.72 of the width gives whole pixels at 128 and 256. Small icons need all the width they can get.
    float unit = size >= 128 ? size / 128 : size * (size >= 64 ? 0.8f : 0.94f) / Logo.Width;
    float x = (size - Logo.Width * unit) / 2, y = (size - Logo.Height * unit) / 2;
    using var shape = new SKPath();
    // Slight overlap, so neighboring bars join without hairlines.
    foreach (var bar in Logo.Bars) shape.AddRect(SKRect.Create(x + bar.X * unit, y + bar.Y * unit, bar.Width * unit, (bar.Height + 0.02f) * unit));
    if (size >= 64)
    {
        using var light = new SKPaint { Color = neon.WithAlpha(0xB0), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, unit * 3) };
        canvas.DrawPath(shape, light);
    }
    using var paint = new SKPaint { Color = neon, IsAntialias = true };
    canvas.DrawPath(shape, paint);
    return bitmap;
}

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var pictures = new List<byte[]>();
foreach (int size in sizes)
{
    using var bitmap = Icon(size);
    using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
    if (args.Length > 1) File.WriteAllBytes(Path.Combine(args[1], $"icon{size}.png"), png.ToArray());
    if (size == 256) { pictures.Add(png.ToArray()); continue; }
    int mask = (size + 31) / 32 * 4;
    var data = new byte[40 + size * size * 4 + mask * size];
    BinaryPrimitives.WriteInt32LittleEndian(data, 40);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), size);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), size * 2);
    data[12] = 1; data[14] = 32;
    for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var c = bitmap.GetPixel(x, size - 1 - y);
            (data[40 + (y * size + x) * 4], data[41 + (y * size + x) * 4], data[42 + (y * size + x) * 4], data[43 + (y * size + x) * 4]) = (c.Blue, c.Green, c.Red, c.Alpha);
        }
    pictures.Add(data);
}
using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "src/RichEmu.App/Assets/RichEMU.ico"))))
{
    writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
    int at = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        writer.Write((byte)sizes[i]); writer.Write((byte)sizes[i]); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(pictures[i].Length); writer.Write(at);
        at += pictures[i].Length;
    }
    foreach (byte[] picture in pictures) writer.Write(picture);
}
