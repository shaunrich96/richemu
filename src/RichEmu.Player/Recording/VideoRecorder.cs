namespace RichEmu.Player.Recording;

/// <summary>A video file being written. Times are in units of 100 nanoseconds.</summary>
public interface IVideoFile : IDisposable
{
    /// <summary>Adds a picture in NV12: a brightness byte for each pixel, then a pair of color bytes for each square of four.</summary>
    void AddPicture(ReadOnlySpan<byte> nv12, long time, long duration);
    /// <summary>Adds interleaved stereo sound at <see cref="VideoRecorder.SampleRate"/>.</summary>
    void AddSound(ReadOnlySpan<short> stereo, long time, long duration);
    /// <summary>Makes the file playable. Without this, disposing leaves it unfinished.</summary>
    void Finish();
}

/// <summary>
/// Writes a game's pictures and sound to a video on a thread of its own, so the game never waits for it.
/// The recording follows the game's own clock: time spent paused isn't in it. If the computer can't keep up, pictures are left out, never sound.
/// </summary>
public sealed class VideoRecorder : IDisposable
{
    public const int SampleRate = 48000;
    private const int MostWaiting = 8; // pictures; at 1080p each takes 8 MB
    private const double Tolerance = 0.1; // seconds that sound and picture may be apart
    private const long LeastSpace = 300_000_000;

    private readonly record struct Piece(uint[]? Picture, short[]? Sound, long Time, long Duration);

    private readonly Func<IVideoFile> _open;
    private readonly string _unfinished;
    private readonly Thread _thread;
    private readonly object _lock = new();
    private readonly Queue<Piece> _waiting = new();
    private readonly Stack<uint[]> _spare = new();
    private int _pictures;
    private bool _stopping;
    private volatile bool _ready, _done;
    private volatile string? _problem;
    private double _clock, _length;
    private long _soundFrames;

    /// <param name="file">Where the finished video goes. Until then it has another name, so nobody opens half a video.</param>
    /// <param name="open">Creates the video file at the path it is given. Called on the recorder's thread.</param>
    public VideoRecorder(string file, int width, int height, Func<string, IVideoFile> open)
    {
        if (width % 2 != 0 || height % 2 != 0) throw new ArgumentException("A video needs an even width and height.");
        (File, Width, Height, _unfinished) = (file, width, height, file + Unfinished);
        _open = () => open(_unfinished);
        _thread = new Thread(Work) { Name = "Video recorder", IsBackground = true, Priority = ThreadPriority.BelowNormal };
        if (OperatingSystem.IsWindows()) _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public const string Unfinished = ".unfinished";
    public string File { get; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>Opening a file takes a moment. Anything before this is true isn't recorded.</summary>
    public bool Ready => _ready;
    /// <summary>The file is closed: finished, or given up on because of <see cref="Problem"/>.</summary>
    public bool Done => _done;
    /// <summary>Why recording ended by itself, written for the player.</summary>
    public string? Problem => _problem;
    /// <summary>Whether there is a playable video.</summary>
    public bool Saved { get; private set; }
    public TimeSpan Length => TimeSpan.FromSeconds(_clock);
    public int PicturesLeftOut { get; private set; }

    /// <summary>Moves the recording on by one of the game's frames, with the sound it made.</summary>
    public void Step(double seconds, ReadOnlySpan<short> sound)
    {
        if (!Recording) return;
        _length = seconds;
        _clock += seconds;
        long now = (long)(_clock * SampleRate), behind = now - _soundFrames - sound.Length / 2, most = (long)(Tolerance * SampleRate);
        // Engines don't always make exactly as much sound as time has passed. Small differences even out; larger ones must not add up.
        if (behind > most) AddSound(new short[behind * 2]);
        else if (behind < -most) sound = sound[..(int)Math.Max(0, sound.Length + (behind + most) * 2)];
        if (sound.Length > 0) AddSound(sound.ToArray());
    }

    /// <summary>A buffer for the next picture, or null if too many are waiting and this one should be left out.</summary>
    public uint[]? TakeBuffer()
    {
        if (!Recording || _length == 0) return null;
        lock (_lock)
        {
            if (_pictures >= MostWaiting) { PicturesLeftOut++; return null; }
            return _spare.TryPop(out var buffer) ? buffer : new uint[Width * Height];
        }
    }

    /// <summary>Adds the picture (0xAARRGGBB) that goes with the last step.</summary>
    public void AddPicture(uint[] pixels) => Add(new Piece(pixels, null, Ticks(_clock - _length), Ticks(_length)));

    /// <summary>Ends the recording. The file is finished a moment later; see <see cref="Done"/>.</summary>
    public void Stop() { lock (_lock) { _stopping = true; Monitor.Pulse(_lock); } }

    /// <summary>Stops, and waits until the file is finished.</summary>
    public void Dispose() { Stop(); _thread.Join(); }

    private bool Recording => _ready && !_done && _problem is null && !_stopping;
    private static long Ticks(double seconds) => (long)(seconds * TimeSpan.TicksPerSecond);

    private void AddSound(short[] sound)
    {
        int frames = sound.Length / 2;
        Add(new Piece(null, sound, Ticks((double)_soundFrames / SampleRate), Ticks((double)frames / SampleRate)));
        _soundFrames += frames;
    }

    private void Add(Piece piece)
    {
        lock (_lock)
        {
            if (piece.Picture is not null) _pictures++;
            _waiting.Enqueue(piece);
            Monitor.Pulse(_lock);
        }
    }

    private bool Next(out Piece piece)
    {
        lock (_lock)
        {
            while (_waiting.Count == 0 && !_stopping) Monitor.Wait(_lock);
            return _waiting.TryDequeue(out piece);
        }
    }

    private void Work()
    {
        IVideoFile? video = null;
        bool any = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_unfinished)!);
            CheckSpace();
            video = _open();
            _ready = true;
            var nv12 = new byte[Width * Height * 3 / 2];
            for (long checkAt = 0; Next(out var piece);)
            {
                if (piece.Sound is { } sound) { video.AddSound(sound, piece.Time, piece.Duration); continue; }
                Nv12.Convert(piece.Picture!, Width, Height, nv12);
                video.AddPicture(nv12, piece.Time, piece.Duration);
                any = true;
                lock (_lock) { _pictures--; _spare.Push(piece.Picture!); }
                if (piece.Time < checkAt) continue;
                checkAt = piece.Time + 5 * TimeSpan.TicksPerSecond;
                CheckSpace(); // while there is still room to finish the file
            }
        }
        catch (Exception e) { _problem = Explain(e); }
        try
        {
            if (any) video!.Finish();
            video?.Dispose();
            video = null;
            if (any) System.IO.File.Move(_unfinished, File);
            else System.IO.File.Delete(_unfinished);
            Saved = any;
        }
        catch (Exception e)
        {
            _problem ??= Explain(e);
            try { video?.Dispose(); System.IO.File.Delete(_unfinished); } catch (Exception) { } // it can't be played anyway
        }
        lock (_lock) { _waiting.Clear(); _spare.Clear(); }
        _done = true;
    }

    private static string Explain(Exception e) => e switch
    {
        RecordingException => e.Message,
        UnauthorizedAccessException => "Windows doesn't let RichEMU write to the recordings folder.",
        _ => "The video could not be written. " + e.Message,
    };

    private void CheckSpace()
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_unfinished))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return; } // a network folder doesn't say
        if (free < LeastSpace) throw new RecordingException("The disk is almost full.");
    }

    /// <summary>Removes what a recording left behind when the computer or a game stopped suddenly.</summary>
    public static void CleanUp(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.EnumerateFiles(folder, "*" + Unfinished))
        {
            // One that another game is recording right now can't be opened like this.
            try { using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } System.IO.File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Recording isn't possible. The message is written for the player.</summary>
public sealed class RecordingException(string message) : Exception(message);
