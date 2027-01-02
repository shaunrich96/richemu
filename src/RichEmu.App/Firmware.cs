using System.Security.Cryptography;
using System.Text.RegularExpressions;
using RichEmu.Core;

namespace RichEmu.App;

public enum FirmwareResult { Ready, Offline, Failed }

/// <summary>
/// Fetches the system software of the PlayStation 3 and PS Vita from Sony's own server, where Sony offers it to everyone.
/// It is Sony's and can't be part of RichEMU, so each computer gets its own copy from Sony.
/// </summary>
public sealed partial class Firmware(string folder, HttpMessageHandler? handler = null) : IDisposable
{
    private const long Largest = 1L << 30;

    /// <param name="Mark">The eighth byte of the file, which tells the two consoles' files apart.</param>
    /// <param name="Page">Sony's own page, which links to the newest file.</param>
    /// <param name="Known">The link it had when this was written, for when the page can't be read.</param>
    private sealed record Source(string File, byte Mark, string Page, string Known);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    private static Source? For(SystemId system) => system switch
    {
        SystemId.Ps3 => new("PS3UPDAT.PUP", 0, "https://www.playstation.com/en-us/support/hardware/ps3/system-software/",
            "http://dus01.ps3.update.playstation.net/update/ps3/image/us/2026_0318_a2b60b6ac1d2e49e230144345616927c/PS3UPDAT.PUP"),
        SystemId.Vita => new("PSVUPDAT.PUP", 1, "https://www.playstation.com/en-us/support/hardware/psvita/system-software/",
            "http://dus01.psv.update.playstation.net/update/psv/image/2022_0209/rel_f2c7b12fe85496ec88a0391b514d6e3b/PSVUPDAT.PUP"),
        _ => null,
    };

    /// <summary>The fonts of the PS Vita, which only some games use. Sony has them on the same server, without a page of their own.</summary>
    private static readonly Source Fonts = new("PSP2UPDAT.PUP", 1, "", "http://dus01.psp2.update.playstation.net/update/psp2/image/2022_0209/sd_59dcf059d3328fb67be7e51f8aa33418/PSP2UPDAT.PUP");

    /// <summary>Sony's page about the file, for people who want to read it or its terms.</summary>
    public static string? Page(SystemId system) => For(system)?.Page;

    // The link names the file's MD5, and comes from Sony's page over a secure connection. That makes up for the file itself coming over a plain one.
    [GeneratedRegex(@"https?://[a-z0-9.]+\.update\.playstation\.net/[\w/]+[_/]([0-9a-f]{32})/(\w+\.PUP)")]
    private static partial Regex Link();

    /// <summary>Whether a game for this console can't start before the firmware is there.</summary>
    public bool Needed(SystemId system) => For(system) is { } source && !Has(source);

    private bool Has(Source source)
    {
        try
        {
            if (!Directory.Exists(folder)) return false;
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true })
                .Any(f => f.EndsWith(".pup", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).Equals(Fonts.File, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 1 << 20 && IsFor(f, source));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsFor(string path, Source source)
    {
        Span<byte> start = stackalloc byte[8];
        using var file = File.OpenRead(path);
        return file.ReadAtLeast(start, 8, throwOnEndOfStream: false) == 8 && start[..5].SequenceEqual("SCEUF"u8) && start[7] == source.Mark;
    }

    private async Task<(string Address, string Md5)> FindAsync(Source source, CancellationToken cancel)
    {
        if (source.Page != "") try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromSeconds(15));
            string page = await _http.GetStringAsync(source.Page, patience.Token);
            if (Link().Matches(page).FirstOrDefault(m => m.Groups[2].Value == source.File) is { } found) return (found.Value, found.Groups[1].Value);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
        return (source.Known, Link().Match(source.Known).Groups[1].Value);
    }

    /// <summary>Downloads the file into the BIOS folder, where the emulator finds and installs it. Progress runs from 0 to 1.</summary>
    public async Task<FirmwareResult> DownloadAsync(SystemId system, IProgress<double>? progress, CancellationToken cancel)
    {
        if (For(system) is not { } source) return FirmwareResult.Failed;
        var result = await FetchAsync(source, progress, cancel);
        if (result == FirmwareResult.Ready && system == SystemId.Vita) await FetchAsync(Fonts, progress, cancel); // games start without them too
        return result;
    }

    private async Task<FirmwareResult> FetchAsync(Source source, IProgress<double>? progress, CancellationToken cancel)
    {
        string part = Path.Combine(folder, source.File + ".part");
        try
        {
            Directory.CreateDirectory(folder);
            var (address, md5) = await FindAsync(source, cancel);
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, patience.Token);
            response.EnsureSuccessStatusCode();
            long size = response.Content.Headers.ContentLength ?? 0, done = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await using var stream = await response.Content.ReadAsStreamAsync(patience.Token);
                var buffer = new byte[1 << 17];
                while (true)
                {
                    patience.CancelAfter(TimeSpan.FromSeconds(30)); // only a connection that stands still is given up
                    int read = await stream.ReadAsync(buffer, patience.Token);
                    if (read == 0) break;
                    if ((done += read) > Largest) return FirmwareResult.Failed;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                    if (size > 0) progress?.Report(Math.Min(1, (double)done / size));
                }
            }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != md5 || !IsFor(part, source)) return FirmwareResult.Failed;
            File.Move(part, Path.Combine(folder, source.File), true);
            return FirmwareResult.Ready;
        }
        catch (HttpRequestException) { return FirmwareResult.Offline; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return FirmwareResult.Offline; }
        catch (HttpIOException) { return FirmwareResult.Offline; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return FirmwareResult.Failed; }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public void Dispose() => _http.Dispose();
}
