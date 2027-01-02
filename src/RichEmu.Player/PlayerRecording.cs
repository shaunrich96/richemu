using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using RichEmu.Player.Recording;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

/// <summary>Recording the game, without menus and pop-ups, to a video file.</summary>
public sealed unsafe partial class PlayerHost
{
    private const SDL_Scancode RecordKey = SDL_Scancode.SDL_SCANCODE_F9;
    private const long FileLimit = 3_500_000_000; // some disks and programs can't handle files over 4 GB

    private VideoRecorder? _recorder, _next;
    private readonly List<VideoRecorder> _finishing = [];
    private SDL_Texture* _recorded;
    private SDL_AudioStream* _recordedSound;
    private readonly short[] _resampled = new short[32768];
    private double _sizeCheckAt;
    private bool _pictureDue;

    private static bool CanRecord => OperatingSystem.IsWindows();
    private string RecordKeyName => KeyIsFree ? "F9" : "";
    /// <summary>A key that the player uses in the game belongs to the game.</summary>
    private bool KeyIsFree => !Enum.GetValues<EmuControl>().Any(c => Profile(MappingStore.Keyboard, 0)[c].Contains(PadInput.Key("F9")));

    private IEnumerable<MenuItem> RecordItems() => !CanRecord ? [] :
    [
        new(_recorder is null ? "Record video" : "Stop recording") { Value = () => RecordKeyName, Select = () => { ToggleRecording(); Resume(); } },
    ];

    private void HandleRecordKey(in SDL_Event e)
    {
        if (e.Type != SDL_EventType.SDL_EVENT_KEY_DOWN || e.key.repeat || e.key.scancode != RecordKey) return;
        if (CanRecord && !_menu.IsOpen && !_controls.Waiting && KeyIsFree) ToggleRecording();
    }

    private void ToggleRecording()
    {
        if (_recorder is not null) { StopRecording(); return; }
        VideoRecorder.CleanUp(_request.Paths.Recordings);
        _recorder = NewRecorder();
    }

    private VideoRecorder NewRecorder()
    {
        string name = string.Concat(_game.Title.Split(Path.GetInvalidFileNameChars().Union("<>:\"/\\|?*").ToArray())).Trim(' ', '.');
        if (name.Length > 100) name = name[..100].Trim();
        string file = Path.Combine(_request.Paths.Recordings, $"{name} {DateTime.Now:yyyy-MM-dd HH.mm.ss}".Trim());
        string free = file + ".mp4";
        for (int i = 2; File.Exists(free) || File.Exists(free + VideoRecorder.Unfinished); i++) free = $"{file} ({i}).mp4";
        var (width, height) = VideoLayout.RecordingSize(_core.Video.Aspect, _settings.RecordingHeight);
        double rate = _core.FramesPerSecond;
        return new VideoRecorder(free, width, height, path => OperatingSystem.IsWindows() ? new WindowsVideoFile(path, width, height, rate) : throw new PlatformNotSupportedException());
    }

    private void StopRecording()
    {
        foreach (var recorder in new[] { _recorder, _next }) if (recorder is not null) { recorder.Stop(); _finishing.Add(recorder); }
        _recorder = _next = null;
        if (_recorded != null) { SDL_DestroyTexture(_recorded); _recorded = null; }
        if (_recordedSound != null) { SDL_DestroyAudioStream(_recordedSound); _recordedSound = null; }
    }

    private void UpdateRecording()
    {
        if (_recorder is { Problem: not null }) StopRecording();
        foreach (var recorder in _finishing.Where(r => r.Done).ToList())
        {
            _finishing.Remove(recorder);
            if (recorder.Problem is { } problem) Show(recorder.Saved ? "Recording stopped early, and was saved" : "The game could not be recorded", problem, null);
            else if (recorder.Saved && _recorder is null) Show("Recording saved", Path.GetFileName(recorder.File), null);
        }
        if (_recorder is null || _clock.Elapsed.TotalSeconds < _sizeCheckAt) return;
        _sizeCheckAt = _clock.Elapsed.TotalSeconds + 1;
        // Carry on in a new file, which is opened first so that nothing is missed in between.
        if (_next is null)
        {
            try { if (new FileInfo(_recorder.File + VideoRecorder.Unfinished) is { Exists: true, Length: > FileLimit }) _next = NewRecorder(); }
            catch (IOException) { } // look again in a second
        }
        else if (_next.Ready && _next.Problem is null)
        {
            _recorder.Stop();
            _finishing.Add(_recorder);
            (_recorder, _next) = (_next, null);
            if (_recorded != null) { SDL_DestroyTexture(_recorded); _recorded = null; }
        }
    }

    /// <summary>Called for each of the game's frames, with its sound at the console's own rate.</summary>
    private void RecordSound(ReadOnlySpan<short> sound, double length)
    {
        if (_recorder is not { Ready: true }) return;
        if (_recordedSound == null)
        {
            var console = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_S16LE, channels = 2, freq = _core.SampleRate };
            var video = console with { freq = VideoRecorder.SampleRate };
            _recordedSound = SDL_CreateAudioStream(&console, &video);
        }
        int bytes = 0;
        if (_recordedSound != null)
        {
            fixed (short* data = sound) if (sound.Length > 0) SDL_PutAudioStreamData(_recordedSound, (nint)data, sound.Length * 2);
            fixed (short* data = _resampled) bytes = Math.Max(0, SDL_GetAudioStreamData(_recordedSound, (nint)data, _resampled.Length * 2));
        }
        _recorder.Step(length, _resampled.AsSpan(0, bytes / 2));
        _pictureDue = true;
    }

    /// <summary>Draws the game's picture once more, at the video's size, and hands it to the recorder.</summary>
    private void RecordPicture()
    {
        if (!_pictureDue) return;
        _pictureDue = false;
        if (_picture == null || _recorder?.TakeBuffer() is not { } buffer) return;
        int width = _recorder.Width, height = _recorder.Height;
        if (_recorded == null)
            _recorded = SDL_CreateTexture(_renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_TARGET, width, height);
        if (_recorded == null || !SDL_SetRenderTarget(_renderer, _recorded)) return;
        SDL_SetRenderDrawColor(_renderer, 0, 0, 0, 255);
        SDL_RenderClear(_renderer);
        var video = _core.Video;
        DrawPicture(VideoLayout.Place(video.Width, video.Height, video.Aspect, width, height, ScaleMode.Fit));
        var surface = SDL_RenderReadPixels(_renderer, null);
        SDL_SetRenderTarget(_renderer, null);
        if (surface == null) return;
        fixed (uint* target = buffer) SDL_ConvertPixels(width, height, surface->format, surface->pixels, surface->pitch, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, (nint)target, width * 4);
        SDL_DestroySurface(surface);
        _recorder.AddPicture(buffer);
    }

    /// <summary>A small red light in the corner of the screen, which isn't in the video.</summary>
    private void DrawRecordLight(int height)
    {
        if (_recorder is not { Ready: true }) return;
        float unit = Math.Max(1, MathF.Round(height / 360f));
        SDL_SetRenderDrawColor(_renderer, 0xE0, 0x20, 0x20, 255);
        // Round, out of whole pixels.
        for (int row = 0; row < 6; row++)
        {
            float inset = row is 0 or 5 ? 2 : row is 1 or 4 ? 1 : 0;
            var line = new SDL_FRect { x = (8 + inset) * unit, y = height - (14 - row) * unit, w = (6 - 2 * inset) * unit, h = unit };
            SDL_RenderFillRect(_renderer, &line);
        }
    }

    /// <summary>As the game closes: waits for the files to be finished.</summary>
    private void EndRecording()
    {
        StopRecording();
        foreach (var recorder in _finishing)
        {
            recorder.Dispose();
            if (_script is not null) TestScript.Report($"recorded {recorder.Length.TotalSeconds:0.00} s, {recorder.PicturesLeftOut} pictures left out, {recorder.Problem ?? "saved"}: {recorder.File}");
        }
        _finishing.Clear();
    }
}
