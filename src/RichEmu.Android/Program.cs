namespace RichEmu.App;

public static class Program
{
    public static string Version { get; } = typeof(Program).Assembly.GetName().Version!.ToString(3);
}
