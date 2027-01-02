using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using RichEmu.Core.Storage;

namespace RichEmu.App;

public enum UpdateResult { UpToDate, Ready, NothingPublished, Offline, Failed }

/// <summary>A published version, as GitHub describes it.</summary>
public sealed record Release(Version Version, long AssetId, long Size, string Sha256);

/// <summary>
/// Finds new versions of RichEMU on GitHub, downloads them in the background and starts their installer.
/// A download is only kept, and only run, if it matches the SHA-256 that GitHub reports for RichEMU's own release.
/// </summary>
public sealed class Updates : IDisposable
{
    /// <summary>The repository's number, not its name: a name can be taken over by someone else after a rename.</summary>
    private const string Repository = "https://api.github.com/repositories/1520631409";
    private const long LargestSetup = 2L << 30;

    private sealed record Waiting(string Version, string Sha256, bool Tried);

    private readonly string _folder;
    private readonly Version _current;
    private readonly HttpClient _http;
    private string Note => Path.Combine(_folder, "ready.json");

    public Updates(AppPaths paths, string current, HttpMessageHandler? handler = null)
    {
        _folder = paths.Updates;
        _current = Version.Parse(current);
        _http = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"RichEMU/{current}");
    }

    /// <summary>Only a copy made by RichEMU-Setup can be updated by it. Others are a folder someone unpacked or built.</summary>
    public static bool Available => Device.CanUpdate;

    /// <summary>What the installer for this kind of device is called in a release.</summary>
    private static string SetupName(string version) => Device.IsPhone ? $"RichEMU-{version}.apk" : $"RichEMU-Setup-{version}.exe";

    /// <summary>The version that is downloaded and can be installed now.</summary>
    public string? ReadyVersion => Load()?.Version;

    private string SetupPath(string version) => Path.Combine(_folder, SetupName(version));

    private Waiting? Load()
    {
        try
        {
            if (!File.Exists(Note)) return null;
            var waiting = JsonSerializer.Deserialize<Waiting>(File.ReadAllText(Note));
            if (waiting is not null && IsNewer(waiting.Version) && File.Exists(SetupPath(waiting.Version))) return waiting;
            Directory.Delete(_folder, true); // installed already, or no longer whole
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    // Parsing also keeps anything but a plain version number out of the file name.
    private bool IsNewer(string? version) => Version.TryParse(version, out var v) && v.ToString(v.Revision >= 0 ? 4 : v.Build >= 0 ? 3 : 2) == version && v > _current;

    /// <summary>Reads GitHub's answer. Null if it isn't a finished release with an installer for this kind of device.</summary>
    public static Release? Read(JsonElement release)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) || version.Build < 0 || version.Revision >= 0 || version.ToString() != tag[1..]) return null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != SetupName(version.ToString())) continue;
            string digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            long size = asset.GetProperty("size").GetInt64();
            if (!digest.StartsWith("sha256:") || digest.Length != 7 + 64 || !digest[7..].All(char.IsAsciiHexDigit) || size is <= 0 or > LargestSetup) return null;
            return new Release(version, asset.GetProperty("id").GetInt64(), size, digest[7..].ToUpperInvariant());
        }
        return null;
    }

    /// <summary>Looks for a newer version and downloads it. Never throws for a bad connection or a bad answer.</summary>
    public async Task<UpdateResult> CheckAsync(CancellationToken cancel)
    {
        try
        {
            using var response = await _http.GetAsync($"{Repository}/releases/latest", cancel);
            if (response.StatusCode == HttpStatusCode.NotFound) return UpdateResult.NothingPublished;
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            if (Read(json.RootElement) is not { } release) return Device.IsPhone ? UpdateResult.UpToDate : UpdateResult.Failed; // the phone's file joins a release a little later
            string version = release.Version.ToString();
            if (release.Version <= _current) return UpdateResult.UpToDate;
            if (Load() is { } waiting && waiting.Version == version && waiting.Sha256 == release.Sha256) return UpdateResult.Ready;
            return await DownloadAsync(release, version, cancel) ? UpdateResult.Ready : UpdateResult.Failed;
        }
        catch (HttpRequestException) { return UpdateResult.Offline; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return UpdateResult.Offline; }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException) { return UpdateResult.Failed; }
    }

    private async Task<bool> DownloadAsync(Release release, string version, CancellationToken cancel)
    {
        Directory.CreateDirectory(_folder);
        string part = Path.Combine(_folder, "download.part");
        // Not shared, so two open libraries never write the same file.
        await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Repository}/releases/assets/{release.AssetId}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var buffer = new byte[1 << 17];
            long total = 0;
            while (true)
            {
                stalled.CancelAfter(TimeSpan.FromSeconds(60));
                int read = await body.ReadAsync(buffer, stalled.Token);
                if (read == 0) break;
                if ((total += read) > release.Size) break;
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
            if (total != release.Size || Convert.ToHexString(hash.GetHashAndReset()) != release.Sha256)
            {
                file.Close();
                File.Delete(part);
                return false;
            }
        }
        foreach (string old in Directory.GetFiles(_folder, SetupName("*"))) File.Delete(old);
        File.Move(part, SetupPath(version));
        Save(new Waiting(version, release.Sha256, false));
        return true;
    }

    private void Save(Waiting waiting) => AtomicFile.Write(Note, JsonSerializer.SerializeToUtf8Bytes(waiting));

    /// <summary>
    /// Starts the waiting installer, which opens RichEMU again when it is done. The caller must then close.
    /// On its own, RichEMU tries each version once, so one that can't be installed never keeps the library from opening.
    /// </summary>
    public bool Install(bool asked, Func<ProcessStartInfo, bool>? start = null)
    {
        if (Load() is not { } waiting || waiting.Tried && !asked) return false;
        try
        {
            string setup = SetupPath(waiting.Version);
            // Held open until the installer runs, so the file that was checked is the file that starts.
            using var file = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(SHA256.HashData(file)) != waiting.Sha256) { file.Close(); Directory.Delete(_folder, true); return false; }
            Save(waiting with { Tried = true });
            var info = new ProcessStartInfo(setup) { UseShellExecute = false };
            // It must never close a game by itself, and it must not put back a desktop icon that was deleted.
            foreach (string argument in new[] { "/SP-", "/SILENT", "/NOCANCEL", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/MERGETASKS=!desktopicon", "/REOPEN=1" }) info.ArgumentList.Add(argument);
            if (start is not null) return start(info);
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Shows other copies of RichEMU, and its installer, that this one is open. The installer knows it by the same name.</summary>
public static class RunningMark
{
    private const string Name = "RichEMU-Running";
    private static Mutex? _mark;

    /// <summary>Returns true if no other copy, such as one playing a game, was open.</summary>
    public static bool Set() { if (Device.IsPhone) return true; _mark = new Mutex(false, Name, out bool alone); return alone; }

    /// <summary>Takes the mark away if this is the only copy, so that the installer may run.</summary>
    public static bool Release()
    {
        if (Device.IsPhone) return true; // Android closes the app itself before it installs
        _mark?.Dispose();
        if (Set()) { _mark!.Dispose(); _mark = null; return true; }
        return false;
    }
}
