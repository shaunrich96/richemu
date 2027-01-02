using System.Runtime.InteropServices;
using System.Diagnostics;
using RichEmu.Achievements;
using RichEmu.Coop;
using RichEmu.Core;
using RichEmu.Core.Discord;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Native;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

public sealed record PlayRequest(Game Game, AppPaths Paths, string Version, bool Windowed = false, string? AchievementsHost = null, CoopStart? Coop = null, (string Title, string Text)? Notice = null);

/// <summary>Runs one game in its own fullscreen window until the player quits.</summary>
public sealed unsafe partial class PlayerHost : IDisposable
{
    private const int AudioTargetMs = 60;
    private static readonly string[] BadgeHosts = ["media.retroachievements.org", "retroachievements.org"];

    private readonly PlayRequest _request;
    private readonly Game _game;
    private readonly NativeCore _core;
    private readonly SaveStore _saves;
    private readonly AutoSaver _autoSaver;
    private readonly DiscTray _tray;
    private readonly MappingStore _mappings;
    private readonly PadManager _pads = new();
    private readonly RawPad[] _lastRaw = [new(), new(), new(), new()];
    private readonly InputMapper _padInput, _keyInput;
    private readonly TouchPointer _touch = new();
    private readonly TouchPad? _touchPad;
    private TouchPadView? _touchPadView;
    private readonly MenuTouch _menuTouch;
    private readonly CombinedInput _input;
    private readonly Menu _menu = new();
    private readonly MenuNavigator _navigator = new();
    private readonly Overlay _overlay = new() { Touch = TouchControls };
    private readonly ControlsMenu _controls;
    private readonly TestScript? _script = TestScript.FromEnvironment();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Toast> _toasts = [];
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private AchievementService? _achievements;
    private string? _achievementsProblem;
    private readonly GameSettingsStore _ownSettings;
    /// <summary>What counts for this game: the general settings, with the game's own choices in place of them.</summary>
    private AppSettings _settings;
    private DiscordPresence? _discord;
    private readonly CoopSession? _coop;
    private readonly ResponseLimit _response = new();
    private readonly string _gamePath; // the game itself, or the unpacked copy of a packed disc

    private SDL_Window* _window;
    private SDL_Renderer* _renderer;
    private SDL_Texture* _picture, _overlayTexture;
    private PictureFilter? _filter;
    private SDL_AudioStream* _audio;
    private (int Width, int Height) _pictureSize, _overlaySize;
    private ulong _shownFrame = ulong.MaxValue;
    private double _nextFrame;
    private readonly LoopContext _context = new();
    private bool _quit;
    private int? _unplugged; // the player whose controller is missing
    private bool _saveWarned;
    private (int Menu, int Toasts, int Pressed, string? Prompt, int Width, int Height) _drawn = (-1, 0, 0, null, 0, 0);

    /// <summary>Whether this device is played with fingers: then the console's buttons are drawn on the screen and menus are made for taps.</summary>
    public static bool TouchControls { get; } = OperatingSystem.IsAndroid() || Environment.GetEnvironmentVariable("RICHEMU_TEST_TOUCH") == "1";
    private double _playedSeconds;

    private PlayerHost(PlayRequest request, IReadOnlyList<Disc> discs, string gamePath)
    {
        (_request, _game) = (request, request.Game);
        _ownSettings = new GameSettingsStore(request.Paths.GameSettings);
        _settings = AppSettings.Load(request.Paths.Settings).For(_game.System, _ownSettings.Load(_game.Id));
        // Consoles that are set up differently would not stay in step.
        var options = request.Coop?.Options ?? new CoopOptions(_settings.N64Scale, _settings.SnesAccurate, _settings.GenesisSixButtons);
        _saves = new SaveStore(request.Paths.Saves);
        _mappings = new MappingStore(request.Paths.Controls);
        _mappings.Changed += () => _profiles.Clear();
        _padInput = new InputMapper(player => Profile(PadGuid(player), player));
        _keyInput = new InputMapper(player => Profile(MappingStore.Keyboard, player));
        _touchPad = TouchControls ? new TouchPad(_game.System) : null;
        _input = new CombinedInput([_padInput, _keyInput, _touch, .. _touchPad is null ? [] : new IInputState[] { _touchPad }]);
        _menuTouch = new MenuTouch(_menu, _overlay);
        _controls = new ControlsMenu(_mappings, _pads, _menu, _navigator, _script, (title, text) => Show(title, text, null)) { System = _game.System, GameId = _game.Id };

        var core = (NativeCore)CoreFactory.Create(_game.System);
        core.SetOption("n64_quality", options.N64Scale switch { 1 => "SD", 2 => "HD", _ => "UHD" });
        core.SetOption("psp_scale", _settings.PspScale.ToString());
        core.SetOption("dreamcast_scale", _settings.DreamcastScale.ToString());
        core.SetOption("gamecube_scale", _settings.GameCubeScale.ToString());
        core.SetOption("xbox_scale", _settings.XboxScale.ToString());
        core.SetOption("vita_scale", _settings.VitaScale.ToString());
        core.SetOption("ps2_scale", _settings.Ps2Scale.ToString());
        core.SetOption("ps3_scale", _settings.Ps3Scale.ToString());
        foreach (var (name, value) in GamePatches.Options(_game, request.Paths, CoreFactory.ResourceFolder, _settings)) core.SetOption(name, value);
        core.SetOption("game", _game.Id); // an Xbox keeps saves on its hard disk, and every game gets its own; a PS Vita and a PlayStation 3 remember what they installed
        core.SetOption("gamecube_dual_core", "1"); // one game at a time, so it may use more of the processor
        core.SetOption("snes_accurate", options.SnesAccurate ? "true" : "false");
        core.SetOption("genesis_pad", options.GenesisSixButtons ? "6" : "3");
        if (Environment.GetEnvironmentVariable("RICHEMU_TEST_BOOT") == "1") core.SetOption("n64_boot_check", "false");
        bool visiting = request.Coop is { IsHost: false }; // in someone else's game, whose progress is theirs
        // All discs of a game share a memory card, as they would in a console.
        string[] discIds = [.. discs.Select(d => d.GameId).Distinct()];
        var apart = discIds.Length > 1 ? _saves.JoinCards(discIds) : [];
        string card = discIds.Length > 0 ? _saves.CardOwner(discIds) : _game.Id;
        byte[] save = visiting ? [] : _saves.Read(card);
        _gamePath = gamePath;
        string file = RomIdentifier.ForEngine(gamePath, _game.System, _game.Id, request.Paths.Cache);
        core.Load(file, new CorePaths(CoreFactory.ResourceFolder, _game.System == SystemId.Psp ? request.Paths.PspMemoryStick : request.Paths.EngineFiles, request.Paths.Bios), save);
        _core = core;
        _tray = new DiscTray(core, discs, _game.Path, ReadyDisc);
        foreach (string id in apart)
            Show($"Saves of disc {discs.First(d => d.GameId == id).Number} were not added", "The memory card that the discs share has no room for them. Delete saves you don't need, and they are added the next time you play.", null);
        _autoSaver = new AutoSaver(visiting ? () => [] : _core.GetSave, data => _saves.Write(card, data), visiting ? [] : save.Length > 0 ? save : _core.GetSave());
        if (request.Coop is null) { ApplyResponse(); return; }
        try { _coop = new CoopSession(request.Coop, new CoopLink(request.Coop), _core); }
        catch { _core.Dispose(); throw; }
        _coop.Notice += (title, text) => Show(title, text, null);
    }

    /// <summary>Returns null when the player quits normally, or a message explaining why the game could not run.</summary>
    public static string? Run(PlayRequest request)
    {
        if (!File.Exists(request.Game.Path)) return $"\"{request.Game.Title}\" is no longer at {request.Game.Path}.";
        var discs = request.Game.System == SystemId.Ps1 ? FindDiscs(request) : [];
        string card = request.Game.Id;
        try { if (discs.Count > 0) card = new SaveStore(request.Paths.Saves).CardOwner([.. discs.Select(d => d.GameId)]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"The saves of {request.Game.Title} could not be read. {e.Message}"; }
        // Two copies of one game would overwrite each other's saves. Someone visiting another player's game saves nothing.
        // Android has no names for these, and its games all run in one place, where a second one can't be opened.
        string? mark = OperatingSystem.IsAndroid() ? null : "RichEMU-" + card + (request.Coop is { IsHost: false } ? "-" + Environment.ProcessId : "");
        using var only = new Mutex(false, mark);
        try { if (!only.WaitOne(0)) return $"{request.Game.Title} is already running."; }
        catch (AbandonedMutexException) { } // the last run ended badly; the game is ours now
        var context = SynchronizationContext.Current;
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_AUDIO | SDL_InitFlags.SDL_INIT_GAMEPAD))
            return "The display could not be opened. " + SDL_GetError();
        try
        {
            using var host = new PlayerHost(request, discs, Unpack(request, request.Game.Path, request.Game.Id));
            host.Loop();
            return null;
        }
        catch (OperationCanceledException) { return null; } // the player didn't want to wait for it to unpack
        catch (EmulationException e) { return e.Message; }
        catch (Exception e) { return $"{request.Game.Title} had to close because of an unexpected problem. {e.Message}"; }
        finally { SynchronizationContext.SetSynchronizationContext(context); SDL_Quit(); only.ReleaseMutex(); }
    }

    private static IReadOnlyList<Disc> FindDiscs(PlayRequest request)
    {
        IReadOnlyList<Game> library = [];
        try { using var db = new LibraryDb(request.Paths.Library); library = db.Games(); }
        catch (Exception) { } // discs beside this one are found without it
        return DiscSet.Find(request.Game.Path, request.Game.Id, library);
    }

    public static void ShowError(string title, string message) => SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, title, message, null);

    private void Loop()
    {
        _clock.Restart(); // loading can take a few seconds the first time graphics are prepared
        SynchronizationContext.SetSynchronizationContext(_context);
        OpenWindow();
        _watching = this;
        _thread = Environment.CurrentManagedThreadId;
        SDL_AddEventWatch(&Watch, 0);
        if (_coop is { IsHost: false }) _achievementsProblem = "Trophies are only earned in games you host yourself.";
        else StartAchievements();
        if (_settings.ShowOnDiscord && DiscordPresence.Available) _discord = new DiscordPresence(DiscordPresence.ApplicationId, _game.Title, ControlNames.Of(_game.System), FindBoxArt);
        if (_request.Notice is { } notice) Show(notice.Title, notice.Text, null);
        while (!_quit)
        {
            var now = _clock.Elapsed;
            SDL_Event e;
            while (SDL_PollEvent(&e))
            {
                if (e.Type is SDL_EventType.SDL_EVENT_QUIT or SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED) RequestQuit();
                // Alt+Tab and the like: don't let a game run on while the player is elsewhere. Android also takes the focus away for a moment as a game opens; leaving it is seen in Watch.
                if (!OperatingSystem.IsAndroid() && e.Type == SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST && !_menu.IsOpen && _script is null) Pause();
                if (e.Type is SDL_EventType.SDL_EVENT_RENDER_TARGETS_RESET or SDL_EventType.SDL_EVENT_RENDER_DEVICE_RESET) _filter?.Dispose();
                if (e.Type == SDL_EventType.SDL_EVENT_RENDER_DEVICE_RESET) ForgetPictures();
                if (e.Type == SDL_EventType.SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_Scancode.SDL_SCANCODE_AC_BACK && !_controls.Waiting) GoBack();
                _pads.Handle(e);
                HandleTouch(e);
                HandleRecordKey(e);
            }
            _context.Run();
            _pads.Read();
            _script?.Update(now);
            if (_script?.Quit == true) _quit = true;
            if (_script?.Expected is { } expected && expected != (_menu.IsOpen ? "menu" : "game"))
                throw new EmulationException($"Check failed: expected the {expected} on screen. {Timing}");

            UpdateCoop(now);
            UpdateRecording();
            if (_menu.IsOpen || _controls.Waiting) UpdateMenu(now); else Play(now);
            if (_toasts.RemoveAll(t => now >= t.Until) > 0) _toastVersion++;
            long drawing = Stopwatch.GetTimestamp();
            Present();
            _spent.Draw += Stopwatch.GetElapsedTime(drawing);
            if (_script?.Shot is { } file) SaveScreen(_renderer, file);
        }
        FinishUp();
        if (_script is not null) TestScript.Report(Timing + CoopReport);
    }

    private void HandleTouch(in SDL_Event e)
    {
        if (_game.System.HasTouchScreen() && HandleMouse(e)) return;
        if (e.Type is not (SDL_EventType.SDL_EVENT_FINGER_DOWN or SDL_EventType.SDL_EVENT_FINGER_MOTION or SDL_EventType.SDL_EVENT_FINGER_UP or SDL_EventType.SDL_EVENT_FINGER_CANCELED)) return;
        if (TouchControls && _menu.IsOpen)
        {
            if (_controls.Waiting) return;
            _menuTouch.Handle(e);
            if (!_menu.IsOpen) Resume();
            return;
        }
        ulong finger = (ulong)e.tfinger.fingerID;
        int width, height;
        SDL_GetWindowSizeInPixels(_window, &width, &height);
        float x = e.tfinger.x * width, y = e.tfinger.y * height; // SDL gives fractions of the window
        if (_touchPad is not null && !_controls.Waiting)
        {
            bool menu = false, used = e.Type switch
            {
                SDL_EventType.SDL_EVENT_FINGER_DOWN => _touchPad.Visible && TouchOpacity > 0 && _touchPad.Down(finger, x, y, out menu),
                SDL_EventType.SDL_EVENT_FINGER_MOTION => _touchPad.Move(finger, x, y),
                _ => _touchPad.Up(finger),
            };
            if (e.Type == SDL_EventType.SDL_EVENT_FINGER_DOWN) _touchPad.Visible = true; // a controller had taken over
            if (menu) Pause();
            if (used) return;
        }
        switch (e.Type)
        {
            case SDL_EventType.SDL_EVENT_FINGER_DOWN: if (!_menu.IsOpen && !_controls.Waiting) _touch.Down(finger, x, y); break;
            case SDL_EventType.SDL_EVENT_FINGER_MOTION: _touch.Move(finger, x, y); break;
            default: _touch.Up(finger); break;
        }
    }

    /// <summary>Android's Back button or gesture.</summary>
    private void GoBack()
    {
        if (!_menu.IsOpen) { Pause(); return; }
        _menu.Handle(MenuCommand.Back);
        if (!_menu.IsOpen) Resume();
    }

    private int TouchOpacity => _settings.TouchButtons;

    /// <summary>The graphics card lost everything it held, so all of it is made again.</summary>
    private void ForgetPictures()
    {
        if (_picture != null) SDL_DestroyTexture(_picture);
        if (_overlayTexture != null) SDL_DestroyTexture(_overlayTexture);
        _picture = _overlayTexture = null;
        (_pictureSize, _overlaySize, _shownFrame) = (default, default, ulong.MaxValue);
        _touchPadView?.Forget();
    }

    /// <summary>A mouse stands in for a finger on consoles with a touchscreen, for computers that have none.</summary>
    private bool HandleMouse(in SDL_Event e)
    {
        const ulong mouse = ulong.MaxValue;
        float density = SDL_GetWindowPixelDensity(_window);
        switch (e.Type)
        {
            // SDL also reports every touch as a mouse, which HandleTouch has already seen.
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN when e.button.which != SDL_TOUCH_MOUSEID && e.button.button == 1:
                if (!_menu.IsOpen && !_controls.Waiting) _touch.Down(mouse, e.button.x * density, e.button.y * density);
                return true;
            case SDL_EventType.SDL_EVENT_MOUSE_MOTION when e.motion.which != SDL_TOUCH_MOUSEID: _touch.Move(mouse, e.motion.x * density, e.motion.y * density); return true;
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP when e.button.which != SDL_TOUCH_MOUSEID && e.button.button == 1: _touch.Up(mouse); return true;
            default: return false;
        }
    }

    private (TimeSpan Game, TimeSpan Sound, TimeSpan Save, TimeSpan Draw, TimeSpan Show) _spent;
    private string Timing => $"{_script!.Updates} screen updates in {_clock.Elapsed.TotalSeconds:0.0} s, longest gap {_script.LongestGap.TotalMilliseconds:0} ms, {_playedSeconds:0.0} s played; game {_spent.Game.TotalMilliseconds:0}, sound {_spent.Sound.TotalMilliseconds:0}, save {_spent.Save.TotalMilliseconds:0}, draw {_spent.Draw.TotalMilliseconds:0} (of it showing {_spent.Show.TotalMilliseconds:0}) ms; {SDL_GetRendererName(_renderer)}, sound device {(_audio != null ? "yes" : "no")}, shown {Early} frames early";

    /// <summary>Quits, unless trophies would be lost; then the player decides.</summary>
    private void RequestQuit()
    {
        if (_achievements is not { Unsent: > 0, Offline: true } waiting) { _quit = true; return; }
        if (!_menu.IsOpen) Pause();
        int count = waiting.Unsent;
        _menu.Open(() => new MenuPage(count == 1 ? "A trophy hasn't been sent" : $"{count} trophies haven't been sent",
        [
            new("Stay, and keep trying") { Select = _menu.Back },
            new("Quit and lose them") { Select = () => { _menu.Close(); _quit = true; } },
        ]) { Hint = "RetroAchievements can't be reached right now" });
    }

    private void FinishUp()
    {
        if (_audio != null) SDL_ClearAudioStream(_audio);
        // Give a trophy earned a moment ago time to arrive.
        for (int i = 0; i < 60 && _achievements is { Unsent: > 0, Offline: false }; i++) { _achievements.Idle(); Thread.Sleep(50); }
        for (int i = 0; i < 10 && !_autoSaver.Flush(); i++) Thread.Sleep(200);
        if (_autoSaver.Problem is { } problem) ShowError("RichEMU", $"Your latest progress in {_game.Title} could not be saved. {problem}");
    }

    private void OpenWindow()
    {
        var flags = SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY | SDL_WindowFlags.SDL_WINDOW_RESIZABLE;
        if (!_request.Windowed) flags |= SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;
        var (width, height) = TestScript.WindowSize ?? (1280, 720);
        _window = SDL_CreateWindow(_game.Title, width, height, flags);
        _renderer = _window == null ? null : SDL_CreateRenderer(_window, (byte*)null);
        if (_renderer == null) throw new EmulationException("The game window could not be opened. " + SDL_GetError());
        _filter = new PictureFilter(_renderer);
        if (_touchPad is not null) _touchPadView = new TouchPadView(_renderer, _touchPad);
        SDL_SetRenderVSync(_renderer, 1);
        if (!_request.Windowed && !_game.System.HasTouchScreen()) SDL_HideCursor();
        SDL_DisableScreenSaver();

        var format = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_S16LE, channels = 2, freq = _core.SampleRate };
        _audio = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &format, null, 0);
        if (_audio != null)
        {
            SDL_SetAudioStreamGain(_audio, _settings.Volume / 100f);
            SDL_ResumeAudioStreamDevice(_audio);
        }

        _pads.Connected += pad =>
        {
            if (_unplugged != pad.Player) return;
            _unplugged = null;
            _menu.Close();
            ResumeTiming();
        };
        _pads.Disconnected += pad =>
        {
            _padInput.Disconnect(pad.Player);
            if (_menu.IsOpen) return;
            _unplugged = pad.Player;
            Pause();
            Show("Controller disconnected", "Plug it back in to carry on.", null);
        };
        ResumeTiming();
    }

    private void Play(TimeSpan now)
    {
        if (_core.Status is not GameStatus.Running and var status)
        {
            if (status == GameStatus.Crashed) throw new EmulationException($"{_game.Title} did something RichEMU can't run, and had to close.");
            _quit = true; // the game closed itself
            return;
        }
        _padInput.BeginFrame();
        _keyInput.BeginFrame();
        foreach (var pad in _pads.Pads) _padInput.Update(pad.Player, pad.Raw, now);
        if (_script is not null) _padInput.Update(0, _script.Pad, now);
        if (_touchPad is not null && _pads.Pads.Any(p => p.Raw.Pressed().Any())) { _touchPad.Visible = false; _touchPad.Release(); }
        _keyInput.Update(0, _pads.Keyboard, now);
        if (_padInput.PauseRequested || _keyInput.PauseRequested) { Pause(); return; }

        double time = now.TotalSeconds, length = 1 / _core.FramesPerSecond;
        if (time - _nextFrame > 0.25) _nextFrame = time; // after a stall, carry on rather than rush to catch up
        for (int ran = 0; _nextFrame <= time && ran < 4; ran++)
        {
            long start = Stopwatch.GetTimestamp();
            if (_coop is null) _core.RunFrame(_input);
            else if (!RunTogether()) { _nextFrame = time; break; }
            _touch.FrameDone();
            _touchPad?.FrameDone();
            var took = Stopwatch.GetElapsedTime(start);
            _spent.Game += took;
            if (Early > 0 && _response.TooSlow(took.TotalSeconds / length, Early))
            {
                ApplyResponse();
                Show("Button response was lowered for this game", "This device isn't fast enough for it here.", null);
            }
            start = Stopwatch.GetTimestamp();
            _achievements?.DoFrame();
            PlaySound(length);
            _spent.Sound += Stopwatch.GetElapsedTime(start);
            _nextFrame += length * (_coop?.Pace ?? 1);
            _playedSeconds += length;
        }
        foreach (var pad in _pads.Pads)
        {
            var (strong, weak) = _coop is null ? _core.Rumble(pad.Player) : pad.Player == 0 ? _core.Rumble(_coop.Player) : default;
            if (strong > 0 || weak > 0 || _rumbling) _pads.Rumble(pad.Player, strong, weak, Profile(pad.Guid, pad.Player).Settings.RumbleStrength);
            _rumbling = strong > 0 || weak > 0;
        }
        long saving = Stopwatch.GetTimestamp();
        _autoSaver.Tick(now);
        _spent.Save += Stopwatch.GetElapsedTime(saving);
        if (_autoSaver.Problem is not null && !_saveWarned) Show("Your progress can't be saved right now", "RichEMU will keep trying.", null);
        _saveWarned = _autoSaver.Problem is not null;
    }
    private bool _rumbling;

    /// <summary>How many frames early the picture is shown. Never when playing together: everyone's computer would have to do the extra work, and the others' buttons arrive late anyway.</summary>
    private int Early => _coop is null && _game.System.CanRespondFaster() ? Math.Clamp(_settings.RunAhead, 0, _response.Allowed) : 0;
    private void ApplyResponse() => _core.SetOption("run_ahead", Early.ToString());

    private readonly short[] _sound = new short[32768];

    private void PlaySound(double length)
    {
        int frames = _core.ReadAudio(_sound);
        RecordSound(_sound.AsSpan(0, frames * 2), length);
        if (_audio == null || frames == 0) return;
        double queuedMs = SDL_GetAudioStreamQueued(_audio) / 4.0 / _core.SampleRate * 1000;
        if (queuedMs > 200) return; // far too much waiting already; drop this bit instead of adding delay
        // The console's clock and the sound card's never match exactly, so play imperceptibly faster or slower to stay in step.
        SDL_SetAudioStreamFrequencyRatio(_audio, (float)(1 + Math.Clamp((queuedMs - AudioTargetMs) / AudioTargetMs, -1, 1) * 0.005));
        fixed (short* data = _sound) SDL_PutAudioStreamData(_audio, (nint)data, frames * 4);
    }

    private void ResumeTiming()
    {
        _nextFrame = _clock.Elapsed.TotalSeconds;
        if (_audio != null) SDL_ClearAudioStream(_audio);
    }

    private void Present()
    {
        int width, height;
        SDL_GetWindowSizeInPixels(_window, &width, &height);
        var video = _core.Video;
        if (video.Width > 0 && video.Number != _shownFrame)
        {
            if (_pictureSize != (video.Width, video.Height))
            {
                if (_picture != null) SDL_DestroyTexture(_picture);
                _picture = SDL_CreateTexture(_renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, video.Width, video.Height);
                _pictureSize = (video.Width, video.Height);
            }
            fixed (uint* pixels = video.Pixels) SDL_UpdateTexture(_picture, null, (nint)pixels, video.Width * 4);
            _shownFrame = video.Number;
        }
        RecordPicture();
        SDL_SetRenderDrawColor(_renderer, 0, 0, 0, 255);
        SDL_RenderClear(_renderer);
        if (_touchPad is not null)
        {
            SDL_Rect safe;
            float scale = SDL_GetWindowPixelDensity(_window);
            if (!SDL_GetWindowSafeArea(_window, &safe)) safe = new SDL_Rect { w = (int)(width / scale), h = (int)(height / scale) };
            _touchPad.Layout(width, height, new Area(safe.x * scale, safe.y * scale, safe.w * scale, safe.h * scale), SDL_GetWindowDisplayScale(_window));
        }
        if (_picture != null)
        {
            var room = _touchPad is { Visible: true } && TouchOpacity > 0 ? _touchPad.Picture : new Area(0, 0, width, height);
            var area = VideoLayout.Place(video.Width, video.Height, video.Aspect, (int)room.Width, (int)room.Height, _settings.Scale);
            area = area with { X = area.X + room.X, Y = area.Y + room.Y };
            _touch.Picture = area;
            _touch.Curved = Filter == ScreenFilter.CurvedCrt;
            DrawPicture(area);
        }
        DrawRecordLight(height);
        if (_touchPad is { Visible: true } && !_menu.IsOpen && !_controls.Waiting) _touchPadView!.Draw(TouchOpacity);
        DrawOverlay(width, height);
        long start = Stopwatch.GetTimestamp();
        SDL_RenderPresent(_renderer);
        _spent.Show += Stopwatch.GetElapsedTime(start);
    }
    private int _toastVersion;

    private ScreenFilter Filter => _game.System.UsedTelevision() ? _settings.Filter : ScreenFilter.Off;

    /// <summary>Draws the game's picture, with its filter, on whatever is being drawn to: the window, or a video.</summary>
    private void DrawPicture(Area area)
    {
        bool smooth = _settings.Smooth || Filter >= ScreenFilter.Crt; // a tube has no hard edges between dots
        SDL_SetTextureScaleMode(_picture, smooth ? SDL_ScaleMode.SDL_SCALEMODE_LINEAR : SDL_ScaleMode.SDL_SCALEMODE_PIXELART);
        SDL_SetTextureBlendMode(_picture, SDL_BlendMode.SDL_BLENDMODE_NONE);
        if (Filter != ScreenFilter.Off && _filter!.Draw(_picture, _pictureSize.Width, _pictureSize.Height, area, Filter)) return;
        var target = new SDL_FRect { x = area.X, y = area.Y, w = area.Width, h = area.Height };
        SDL_RenderTexture(_renderer, _picture, null, &target);
    }

    private void DrawOverlay(int width, int height)
    {
        string? prompt = _controls.Waiting ? _controls.Prompt : _menu.IsOpen ? null : _coop?.WaitingFor;
        if (!_menu.IsOpen && prompt is null && _toasts.Count == 0) { _drawn = (-1, 0, 0, null, 0, 0); return; }
        List<PadInput> pressed = _menu.Page?.ShowInputs == true ? [.. AllPads().SelectMany(p => p.Pressed()).Distinct()] : [];
        var state = (_menu.Version, _toastVersion, pressed.Aggregate(0, HashCode.Combine), prompt, width, height);
        if (state != _drawn || _overlaySize.Width == 0)
        {
            _overlay.Draw(width, height, _game.Title, _menu.Page, prompt, _controls.Waiting ? "Wait five seconds to cancel" : "The game goes on by itself when they are back", _toasts, pressed);
            if (_overlaySize != (_overlay.Width, _overlay.Height))
            {
                if (_overlayTexture != null) SDL_DestroyTexture(_overlayTexture);
                _overlayTexture = SDL_CreateTexture(_renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, _overlay.Width, _overlay.Height);
                SDL_SetTextureBlendMode(_overlayTexture, SDL_BlendMode.SDL_BLENDMODE_BLEND_PREMULTIPLIED);
                _overlaySize = (_overlay.Width, _overlay.Height);
            }
            SDL_UpdateTexture(_overlayTexture, null, _overlay.Pixels, _overlay.RowBytes);
            _drawn = state;
        }
        SDL_RenderTexture(_renderer, _overlayTexture, null, null);
    }

    internal static void SaveScreen(SDL_Renderer* renderer, string file)
    {
        var surface = SDL_RenderReadPixels(renderer, null);
        if (surface == null) return;
        var argb = SDL_ConvertSurface(surface, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888);
        // Rows can be padded, so copy them one at a time.
        var pixels = new uint[argb->w * argb->h];
        for (int y = 0; y < argb->h; y++) new ReadOnlySpan<uint>((byte*)argb->pixels + y * argb->pitch, argb->w).CopyTo(pixels.AsSpan(y * argb->w));
        File.WriteAllBytes(file, Overlay.Png(pixels, argb->w, argb->h, argb->w / (double)argb->h, 1280));
        SDL_DestroySurface(argb);
        SDL_DestroySurface(surface);
    }

    private static PlayerHost? _watching;
    private int _thread;

    /// <summary>SDL tells of some things only here, while it collects events, and never in the loop.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static SDLBool Watch(nint _, SDL_Event* e)
    {
        // Android may end the app at any time after this, so everything is saved now.
        if (e->Type == SDL_EventType.SDL_EVENT_WILL_ENTER_BACKGROUND && _watching is { } host && host._thread == Environment.CurrentManagedThreadId)
        {
            try { if (host._menu.IsOpen) host._autoSaver.Flush(); else host.Pause(); }
            catch (Exception problem) { Console.Error.WriteLine(problem); } // nothing may be thrown through SDL
        }
        return true;
    }

    public void Dispose()
    {
        SDL_RemoveEventWatch(&Watch, 0);
        _watching = null;
        EndRecording();
        _coop?.Dispose();
        _discord?.Dispose();
        _achievements?.Dispose();
        _core.Dispose();
        _pads.Dispose();
        _overlay.Dispose();
        _http.Dispose();
        if (_audio != null) SDL_DestroyAudioStream(_audio);
        _filter?.Dispose();
        _touchPadView?.Dispose();
        if (_picture != null) SDL_DestroyTexture(_picture);
        if (_overlayTexture != null) SDL_DestroyTexture(_overlayTexture);
        if (_renderer != null) SDL_DestroyRenderer(_renderer);
        if (_window != null) SDL_DestroyWindow(_window);
        if (_playedSeconds < 1) return;
        try
        {
            using var db = new LibraryDb(_request.Paths.Library);
            db.AddPlayTime(_game.Id, TimeSpan.FromSeconds(_playedSeconds));
        }
        catch (Exception) { } // only the play time is lost
    }
}
