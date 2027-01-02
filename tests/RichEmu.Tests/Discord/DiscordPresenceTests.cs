using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using RichEmu.Core.Discord;

namespace RichEmu.Tests.Discord;

/// <summary>A stand-in for the Discord app, listening where the real one would.</summary>
public sealed class DiscordPresenceTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(50);
    private readonly CancellationTokenSource _limit = new(TimeSpan.FromSeconds(10));
    private readonly string _pipe = (OperatingSystem.IsWindows() ? "" : Path.GetTempPath()) + $"richemu-{Guid.NewGuid():N}-";

    public void Dispose() => _limit.Dispose();

    private NamedPipeServerStream Discord(int number = 0) => new(_pipe + number, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    private DiscordPresence Play(string title = "Super Mario World") => new("123", title, "SNES", null, _pipe, Soon);

    private async Task<(int Kind, string Body)> Read(Stream from)
    {
        var header = new byte[8];
        await from.ReadExactlyAsync(header, _limit.Token);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
        await from.ReadExactlyAsync(body, _limit.Token);
        return (BinaryPrimitives.ReadInt32LittleEndian(header), Encoding.UTF8.GetString(body));
    }

    private async Task Say(Stream to, int kind, string body)
    {
        byte[] text = Encoding.UTF8.GetBytes(body), message = new byte[8 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, kind);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), text.Length);
        text.CopyTo(message, 8);
        await to.WriteAsync(message, _limit.Token);
    }

    private async Task<JsonElement> Welcome(NamedPipeServerStream discord)
    {
        await discord.WaitForConnectionAsync(_limit.Token);
        var (kind, hello) = await Read(discord);
        Assert.Equal((0, """{"v":1,"client_id":"123"}"""), (kind, hello));
        await Say(discord, 1, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1}}""");
        var (type, body) = await Read(discord);
        Assert.Equal(1, type);
        return JsonDocument.Parse(body).RootElement;
    }

    [Fact]
    public async Task Shows_the_game_and_its_system_until_the_game_ends()
    {
        using var discord = Discord();
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var presence = Play("Pokémon \"Stadium\"");
        var sent = await Welcome(discord);
        Assert.Equal("SET_ACTIVITY", sent.GetProperty("cmd").GetString());
        var args = sent.GetProperty("args");
        Assert.Equal(Environment.ProcessId, args.GetProperty("pid").GetInt32());
        var activity = args.GetProperty("activity");
        Assert.Equal("Pokémon \"Stadium\"", activity.GetProperty("name").GetString());
        Assert.Equal("SNES", activity.GetProperty("details").GetString());
        Assert.DoesNotContain("RichEMU", activity.GetRawText());
        Assert.InRange(activity.GetProperty("timestamps").GetProperty("start").GetInt64(), before, before + 10);

        await Say(discord, 3, """{"still":"there"}""");
        Assert.Equal((4, """{"still":"there"}"""), await Read(discord));

        presence.Dispose();
        Assert.Equal(0, await discord.ReadAsync(new byte[1], _limit.Token)); // hung up, which takes the game off the profile
    }

    private async Task<string?> Picture(Stream discord)
    {
        var activity = JsonDocument.Parse((await Read(discord)).Body).RootElement.GetProperty("args").GetProperty("activity");
        Assert.Equal("Super Mario World", activity.GetProperty("name").GetString());
        return activity.TryGetProperty("assets", out var assets) ? assets.GetProperty("large_image").GetString() : null;
    }

    [Fact]
    public async Task Shows_the_name_at_once_and_the_picture_when_it_is_found()
    {
        var found = new TaskCompletionSource<string?>();
        using var presence = new DiscordPresence("123", "Super Mario World", "SNES", _ => found.Task, _pipe, Soon);
        using (var discord = Discord())
        {
            Assert.False((await Welcome(discord)).GetProperty("args").GetProperty("activity").TryGetProperty("assets", out _));
            await Say(discord, 3, "{}"); // still listening while the picture is looked for
            Assert.Equal((4, "{}"), await Read(discord));
            found.SetResult("https://pictures.example/mario.png");
            Assert.Equal("https://pictures.example/mario.png", await Picture(discord));
        }
        using var restarted = Discord();
        Assert.True((await Welcome(restarted)).GetProperty("args").GetProperty("activity").TryGetProperty("assets", out _));
        await Say(restarted, 1, """{"cmd":"SET_ACTIVITY","evt":"ERROR","data":{"code":4000}}""");
        Assert.Null(await Picture(restarted)); // a refused picture doesn't cost the name
    }

    [Fact]
    public async Task A_picture_that_cannot_be_used_leaves_the_name()
    {
        foreach (Func<CancellationToken, Task<string?>> find in new Func<CancellationToken, Task<string?>>[]
            { _ => throw new IOException("offline"), _ => Task.FromResult<string?>("https://pictures.example/" + new string('a', 300)) })
        {
            using var discord = Discord();
            using var presence = new DiscordPresence("123", "Super Mario World", "SNES", find, _pipe, Soon);
            await Welcome(discord);
            await Say(discord, 3, "{}");
            Assert.Equal((4, "{}"), await Read(discord)); // nothing else was sent first
        }
    }

    [Fact]
    public async Task Finds_discord_when_it_starts_later_or_restarts()
    {
        using var presence = Play();
        await Task.Delay(Soon * 2);
        using (var first = Discord(3)) await Welcome(first);
        using var second = Discord(1);
        await Welcome(second);
    }

    [Theory]
    [InlineData(2, """{"code":4000,"message":"Invalid Client ID"}""")]
    [InlineData(1, "this is not JSON")]
    [InlineData(1, "[]")]
    public async Task A_refusal_or_nonsense_only_means_trying_again(int kind, string answer)
    {
        using var presence = Play();
        using (var discord = Discord())
        {
            await discord.WaitForConnectionAsync(_limit.Token);
            await Read(discord);
            await Say(discord, kind, answer);
            Assert.Equal(0, await discord.ReadAsync(new byte[1], _limit.Token));
        }
        using var better = Discord();
        await Welcome(better);
    }

    [Fact]
    public async Task Closing_a_game_never_waits_for_discord()
    {
        var clock = Stopwatch.StartNew();
        Play().Dispose(); // no Discord at all
        using var silent = Discord();
        var presence = Play();
        await silent.WaitForConnectionAsync(_limit.Token);
        presence.Dispose(); // one that never answers
        Assert.InRange(clock.ElapsedMilliseconds, 0, 900);
    }

    [Theory]
    [InlineData("N", "N\u200B")]
    [InlineData("Ys", "Ys")]
    public async Task Very_short_titles_are_made_to_fit(string title, string expected) => Assert.Equal(expected, await Shown(title));

    [Fact]
    public async Task Long_titles_are_cut_without_splitting_a_character() =>
        Assert.Equal(new string('a', 126) + "…", await Shown(new string('a', 126) + "🎮 and more"));

    private async Task<string?> Shown(string title)
    {
        using var discord = Discord();
        using var presence = Play(title);
        return (await Welcome(discord)).GetProperty("args").GetProperty("activity").GetProperty("name").GetString();
    }
}
