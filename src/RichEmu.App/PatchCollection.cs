using System.IO.Compression;
using RichEmu.Core.Storage;

namespace RichEmu.App;

/// <summary>
/// Fetches the PCSX2 project's collection of widescreen and 60 fps patches from its own releases, about 2 MB, and a newer one now and then.
/// It has no license that would let RichEMU carry a copy, so every computer gets its own from the source, as PCSX2 intends.
/// </summary>
public sealed class PatchCollection(string file, HttpMessageHandler? handler = null) : IDisposable
{
    private const string Address = "https://github.com/PCSX2/pcsx2_patches/releases/download/latest/patches.zip";
    private const int Largest = 64 << 20;
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = Largest };

    public bool Ready => File.Exists(file);
    public bool Old => !Ready || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(14);

    /// <summary>Returns whether there is a collection to use afterwards, be it an older one.</summary>
    public async Task<bool> UpdateAsync(CancellationToken cancel)
    {
        if (!Old) return true;
        try
        {
            byte[] content = await _http.GetByteArrayAsync(Address, cancel);
            using (var zip = new ZipArchive(new MemoryStream(content)))
                if (zip.Entries.Count(e => e.Name.EndsWith(".pnach")) < 100) return Ready;
            AtomicFile.Write(file, content);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException) { }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { } // too slow
        return Ready;
    }

    public void Dispose() => _http.Dispose();
}
