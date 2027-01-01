using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace RichEmu.Core.Discord;

/// <summary>
/// Shows the running game on the player's Discord profile for as long as this object lives.
/// It talks to the Discord app on the same computer, in the background, and no problem there ever reaches the game.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    /// <summary>RichEMU's Application ID from discord.com/developers/applications. It is public, not a password. While it is empty, nothing is shown.</summary>
    private const string RegisteredId = "";

    public static string ApplicationId => Environment.GetEnvironmentVariable("RICHEMU_DISCORD_APP") is { Length: > 0 } test ? test : RegisteredId;
    public static bool Available => ApplicationId.Length > 0;

    private const int Hello = 0, Message = 1, Close = 2, Ping = 3, Pong = 4;
    private const int LongestText = 128, LongestMessage = 1 << 20;

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _work;

    /// <param name="pipe">Where Discord listens, without the number at the end. Tests use their own.</param>
    /// <param name="retry">How long to wait before looking for Discord again. It may be started, or restarted, during a game.</param>
    public DiscordPresence(string applicationId, string title, string system, string? pipe = null, TimeSpan? retry = null)
    {
        byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, client_id = applicationId });
        byte[] activity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            cmd = "SET_ACTIVITY",
            nonce = Guid.NewGuid().ToString(),
            args = new
            {
                pid = Environment.ProcessId,
                activity = new
                {
                    type = 0, // playing
                    status_display_type = 2, // the friends list says "Playing" and the game's title, not "Playing RichEMU"
                    details = Fit(title),
                    state = Fit(system),
                    timestamps = new { start = DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
                },
            },
        });
        _work = Task.Run(() => KeepShowing(hello, activity, pipe ?? DefaultPipe, retry ?? TimeSpan.FromSeconds(15), _stop.Token));
    }

    /// <summary>On Windows a pipe name; elsewhere the path of a socket, which .NET opens the same way.</summary>
    private static string DefaultPipe => OperatingSystem.IsWindows() ? "discord-ipc-"
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath(), "discord-ipc-");

    /// <summary>Discord refuses texts shorter than 2 or longer than 128 characters.</summary>
    internal static string Fit(string text)
    {
        if (text.Length < 2) return text.PadRight(2, '\u200B'); // an invisible character; plain spaces are trimmed away
        if (text.Length <= LongestText) return text;
        int length = LongestText - 1;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length] + "…";
    }

    private static async Task KeepShowing(byte[] hello, byte[] activity, string pipe, TimeSpan retry, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var discord = await Connect(pipe, stop);
                if (discord is not null) await Show(discord, hello, activity, stop);
            }
            catch (Exception) { } // Discord closed, or said something unexpected: try again later
            try { await Task.Delay(retry, stop); } catch (OperationCanceledException) { }
        }
    }

    private static async Task<Stream?> Connect(string pipe, CancellationToken stop)
    {
        // Each running Discord (normal, beta, test) takes the next free number.
        for (int i = 0; i < 10; i++)
        {
            var stream = new NamedPipeClientStream(".", pipe + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await stream.ConnectAsync(0, stop); return stream; }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { await stream.DisposeAsync(); }
        }
        return null;
    }

    /// <summary>Returns when Discord hangs up. Discord removes the game by itself once the connection is gone.</summary>
    private static async Task Show(Stream discord, byte[] hello, byte[] activity, CancellationToken stop)
    {
        await Send(discord, Hello, hello, stop);
        var header = new byte[8];
        while (true)
        {
            await discord.ReadExactlyAsync(header, stop);
            int kind = BinaryPrimitives.ReadInt32LittleEndian(header), length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > LongestMessage) return;
            var body = new byte[length];
            await discord.ReadExactlyAsync(body, stop);
            if (kind == Close) return;
            if (kind == Ping) await Send(discord, Pong, body, stop);
            if (kind == Message && IsReady(body)) await Send(discord, Message, activity, stop);
        }
    }

    private static bool IsReady(byte[] body)
    {
        using var message = JsonDocument.Parse(body);
        return message.RootElement.TryGetProperty("evt", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals("READY");
    }

    private static async Task Send(Stream discord, int kind, byte[] body, CancellationToken stop)
    {
        // Header and body go out together, because Discord reads them as one message.
        var message = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, kind);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), body.Length);
        body.CopyTo(message, 8);
        await discord.WriteAsync(message, stop);
        await discord.FlushAsync(stop);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _work.Wait(TimeSpan.FromSeconds(1));
    }
}
