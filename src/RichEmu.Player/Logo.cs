namespace RichEmu.Player;

/// <summary>The RichEMU name in "Delta Corps Priest 1", a text-art typeface by CoSMiC cHiLD, drawn as shapes so it is sharp at any size.</summary>
public static class Logo
{
    /// <summary>Neon green.</summary>
    public const uint Color = 0xFF39FF14;

    private const string Art = """
           ▄████████    ▄█     ▄████████    ▄█    █▄        ▄████████     ▄▄▄▄███▄▄▄▄     ███    █▄
          ███    ███   ███    ███    ███   ███    ███      ███    ███   ▄██▀▀▀███▀▀▀██▄   ███    ███
          ███    ███   ███▌   ███    █▀    ███    ███      ███    █▀    ███   ███   ███   ███    ███
         ▄███▄▄▄▄██▀   ███▌   ███         ▄███▄▄▄▄███▄▄   ▄███▄▄▄       ███   ███   ███   ███    ███
        ▀▀███▀▀▀▀▀     ███▌   ███        ▀▀███▀▀▀▀███▀   ▀▀███▀▀▀       ███   ███   ███   ███    ███
        ▀███████████   ███    ███    █▄    ███    ███      ███    █▄    ███   ███   ███   ███    ███
          ███    ███   ███    ███    ███   ███    ███      ███    ███   ███   ███   ███   ███    ███
          ███    ███   █▀     ████████▀    ███    █▀       ██████████    ▀█   ███   █▀    ████████▀
          ███    ███
        """;

    private static readonly string[] Rows = Art.Split('\n').Select(r => r.TrimEnd('\r')).ToArray();

    /// <summary>A character cell is one unit wide and two high.</summary>
    public static int Width { get; } = Rows.Max(r => r.Length);
    public static int Height { get; } = Rows.Length * 2;

    /// <summary>Every filled bar: left, top, width and height in units.</summary>
    public static IReadOnlyList<(float X, float Y, float Width, float Height)> Bars { get; } = [.. Measure()];

    private static IEnumerable<(float, float, float, float)> Measure()
    {
        for (int row = 0; row < Rows.Length; row++)
        {
            // Each row of text is two thin rows: the upper and lower half of the block characters.
            for (int half = 0; half < 2; half++)
            {
                float start = -1, end = -1;
                for (int i = 0; i <= Rows[row].Length; i++)
                {
                    char c = i < Rows[row].Length ? Rows[row][i] : ' ';
                    float width = c switch { '\u2588' => 1, '\u2580' when half == 0 => 1, '\u2584' when half == 1 => 1, '\u258C' => 0.5f, _ => 0 };
                    if (width > 0) { if (start < 0) start = i; end = i + width; }
                    if (start >= 0 && width < 1) { yield return (start, row * 2 + half, end - start, 1); start = -1; }
                }
            }
        }
    }
}
