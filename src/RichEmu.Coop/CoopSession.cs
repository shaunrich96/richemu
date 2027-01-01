using System.IO.Compression;
using RichEmu.Core;

namespace RichEmu.Coop;

/// <summary>
/// Keeps the same game running in step on every device. Only button presses travel: each device runs the whole game itself.
///
/// The host decides what happens in each frame. Guests send their input for frames a little ahead; the host runs a frame once it has everyone's,
/// then tells the guests what it used, and they run the same. The game's whole state is sent at the start, after the host loads a state or resets,
/// and if the devices are ever found to differ. Each of those starts a new "round", and frames are counted from 0 again.
/// </summary>
public sealed class CoopSession : IDisposable
{
    private enum Message : byte { Inputs = 1, Frames, Round, Ready, Pause, Check, Differs }

    private const int MostDelay = 12, KeptFrames = 128, CheckEvery = 30, LargestState = 96 << 20;
    private static readonly TimeSpan Resend = TimeSpan.FromMilliseconds(15), JoinTimeout = TimeSpan.FromSeconds(45), Patience = TimeSpan.FromSeconds(0.5), RepairPause = TimeSpan.FromSeconds(3);

    private sealed class Guest
    {
        public bool Joined, Ready;
        public readonly PlayerInput[] Inputs = new PlayerInput[KeptFrames];
        public int Latest = -1; // the last frame we have this guest's input for, with none missing before it
        public int Seen = -1;   // the last frame this guest knows the outcome of
    }

    private readonly CoopStart _start;
    private readonly ICoopLink _link;
    private readonly IEmulatorCore _core;
    private readonly SortedDictionary<int, Guest> _guests = [];
    private readonly PlayerInput[][] _frames = new PlayerInput[KeptFrames][]; // what was decided for each recent frame
    private readonly PlayerInput[] _mine = new PlayerInput[KeptFrames];
    private readonly Dictionary<int, ulong> _checks = [];
    private byte[] _pausedBy = [];
    private bool _paused, _begun;
    private byte _round;
    private int _frame;          // the next frame to run
    private int _decided = -1;   // guest: the last frame the host has decided, with none missing before it
    private int _written = -1;   // guest: the last frame we have given input for
    private int _hostHas = -1;   // guest: the last of those the host has
    private int _leastLead = int.MaxValue, _leadSamples;
    private TimeSpan _now, _lastSent, _waitingSince, _lastRepair = -RepairPause;
    private TimeSpan? _started;
    private bool _waiting;

    public CoopSession(CoopStart start, ICoopLink link, IEmulatorCore core)
    {
        (_start, _link, _core) = (start, link, core);
        foreach (var guest in start.Guests ?? []) _guests[guest.Player] = new Guest();
        link.Joined += OnJoined;
        link.Received += OnReceived;
        link.Left += OnLeft;
    }

    public bool IsHost => _start.IsHost;
    public int Player => _start.Player;
    /// <summary>Frames this device has run together with the others.</summary>
    public long FramesRun { get; private set; }
    /// <summary>How often the devices were found to differ and were put right.</summary>
    public int Repairs { get; private set; }
    /// <summary>Times two devices' games were compared and were the same.</summary>
    public int Matches { get; private set; }
    /// <summary>Guests: how many frames pass between pressing a button and the game seeing it.</summary>
    public int Delay { get; private set; } = 3;
    /// <summary>Set once a guest's game can't go on, with the reason.</summary>
    public string? Ended { get; private set; }

    /// <summary>Something the player should be told.</summary>
    public event Action<string, string>? Notice;

    private string Name(int player) => player < _start.Names.Length ? _start.Names[player] : $"Player {player + 1}";

    /// <summary>Why the game is standing still, once that has lasted long enough to notice.</summary>
    public string? WaitingFor
    {
        get
        {
            if (Ended is not null) return null;
            int? other = _pausedBy.Where(p => p != Player).Select(p => (int?)p).FirstOrDefault();
            if (other is { } who) return $"{Name(who)} paused the game";
            if (!_waiting || _now - _waitingSince < Patience) return null;
            if (!IsHost) return $"Waiting for {Name(0)}";
            var late = _guests.Where(g => !g.Value.Joined || !g.Value.Ready || g.Value.Latest < _frame).Select(g => Name(g.Key)).ToList();
            return late.Count == 0 ? null : $"Waiting for {string.Join(" and ", late)}";
        }
    }

    /// <summary>How long a frame should last compared to normal. A guest hurries a little when it has fallen behind the host.</summary>
    public double Pace => IsHost ? 1 : (_decided - _frame + 1) switch { > 20 => 0.25, > 8 => 0.7, > 2 => 0.97, _ => 1 };

    // ---- called by the player's loop

    /// <summary>Handles what has arrived. Call this on every pass, also while paused.</summary>
    public void Poll(TimeSpan now)
    {
        _now = now;
        if (_started is null) { _started = now; Wait(); }
        _link.Poll();
        if (IsHost && !_begun)
        {
            if (now - _started > JoinTimeout)
                foreach (int player in _guests.Where(g => !g.Value.Joined).Select(g => g.Key).ToList()) OnLeft(player, false);
            if (_guests.Values.All(g => g.Joined)) { _begun = true; StartRound(); }
        }
        if (now - _lastSent >= Resend) SendNews(); // repeats whatever may have been lost
    }

    /// <summary>Runs the next frame if everyone's input for it is known.</summary>
    public bool TryRunFrame(PlayerInput mine)
    {
        if (Ended is not null || _round == 0) { Wait(); return false; }
        PlayerInput[] inputs;
        if (IsHost)
        {
            if (_pausedBy.Length > 0 || _guests.Values.Any(g => !g.Ready || g.Latest < _frame)) { Wait(); return false; }
            inputs = new PlayerInput[CoopGames.Players(_core.System)];
            inputs[0] = mine;
            foreach (var (player, guest) in _guests) inputs[player] = guest.Inputs[_frame % KeptFrames];
            _frames[_frame % KeptFrames] = inputs;
        }
        else
        {
            while (_written < _frame + Delay) _mine[++_written % KeptFrames] = mine;
            if (_decided < _frame) { Wait(); return false; }
            inputs = _frames[_frame % KeptFrames];
        }
        _waiting = false;
        _core.RunFrame(new FrameInput(inputs));
        if (_frame % CheckEvery == CheckEvery - 1) Compare(_frame);
        _frame++;
        FramesRun++;
        SendNews();
        return true;
    }

    /// <summary>This device's pause menu opened or closed. Nobody plays on while someone has paused.</summary>
    public void SetPaused(bool paused)
    {
        if (paused == _paused) return;
        _paused = paused;
        if (IsHost) SetPaused(0, paused);
        else Send(0, Message.Pause, w => w.Write(paused), fast: false);
    }

    /// <summary>The host's game jumped somewhere else, such as a loaded state: bring everyone along.</summary>
    public void Jumped() { if (IsHost && _begun) StartRound(); }

    public void Dispose() => _link.Dispose();

    // ---- rounds

    private void StartRound()
    {
        if (_guests.Count == 0) { _round = 1; return; }
        byte[] state = _core.SaveState();
        // Saving and loading both nudge the engine a little, so the host loads the state too and starts exactly where the guests do.
        Load(state);
        if (++_round == 0) _round = 1;
        ResetRound();
        foreach (var guest in _guests.Values) (guest.Ready, guest.Latest, guest.Seen) = (false, -1, -1);
        using var packed = new MemoryStream();
        using (var squeeze = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) squeeze.Write(state);
        foreach (int player in _guests.Keys) Send(player, Message.Round, w => { w.Write(state.Length); w.Write(packed.GetBuffer(), 0, (int)packed.Length); }, fast: false);
    }

    private void JoinRound(byte round, BinaryReader r)
    {
        int size = r.ReadInt32();
        if (size is <= 0 or > LargestState) throw new InvalidDataException();
        var state = new byte[size];
        using (var unpack = new DeflateStream(r.BaseStream, CompressionMode.Decompress)) unpack.ReadExactly(state);
        try { Load(state); }
        catch (EmulationException) { Ended = $"{Name(0)}'s game can't be continued here. Both devices need the same version of RichEMU."; return; }
        _round = round;
        ResetRound();
        Send(0, Message.Ready, _ => { }, fast: false);
    }

    /// <summary>
    /// States don't say whether an NES player was holding the light gun, so every device puts it down first, which takes a frame with a button
    /// pressed on the second controller. The next tap picks the gun up again.
    /// </summary>
    private void Load(byte[] state)
    {
        if (_core.System == SystemId.Nes) _core.RunFrame(new FrameInput([default, new PlayerInput { Buttons = 1u << (int)EmuButton.A }]));
        _core.LoadState(state);
    }

    private void ResetRound()
    {
        (_frame, _decided, _written, _hostHas) = (0, -1, -1, -1);
        (_leastLead, _leadSamples) = (int.MaxValue, 0);
        _checks.Clear();
    }

    // ---- what the devices tell each other

    private void Send(int player, Message kind, Action<BinaryWriter> write, bool fast)
    {
        using var data = new MemoryStream();
        using var w = new BinaryWriter(data);
        w.Write((byte)kind);
        w.Write(_round);
        write(w);
        _link.Send(player, data.ToArray(), fast);
    }

    private void SendNews()
    {
        _lastSent = _now;
        if (_round == 0) return;
        if (!IsHost) { Send(0, Message.Inputs, WriteInputs, fast: true); return; }
        foreach (var (player, guest) in _guests) if (guest.Ready) Send(player, Message.Frames, w => WriteFrames(w, guest), fast: true);
    }

    // Everything the other side hasn't confirmed is sent every time, so a lost message costs nothing.
    private void WriteInputs(BinaryWriter w)
    {
        w.Write(_decided);
        w.Write(_hostHas + 1);
        for (int frame = _hostHas + 1; frame <= _written && w.BaseStream.Length < CoopLink.LargestFastMessage - 40; frame++) _mine[frame % KeptFrames].Write(w);
    }

    private void WriteFrames(BinaryWriter w, Guest guest)
    {
        w.Write(guest.Latest);
        w.Write(_frame);
        w.Write(guest.Seen + 1);
        for (int frame = guest.Seen + 1; frame < _frame && w.BaseStream.Length < CoopLink.LargestFastMessage - 40 * CoopGames.Players(_core.System); frame++)
            foreach (var input in _frames[frame % KeptFrames]) input.Write(w);
    }

    private void OnReceived(int player, byte[] data)
    {
        // Anything malformed is ignored: it can only come from something that isn't RichEMU.
        try
        {
            using var r = new BinaryReader(new MemoryStream(data));
            var kind = (Message)r.ReadByte();
            byte round = r.ReadByte();
            if (!IsHost && kind == Message.Round) { JoinRound(round, r); return; }
            if (kind == Message.Pause) { if (IsHost) SetPaused(player, r.ReadBoolean()); else _pausedBy = r.ReadBytes(8); return; }
            if (round != _round) return; // left over from before a jump
            if (IsHost && _guests.TryGetValue(player, out var guest))
            {
                if (kind == Message.Ready) guest.Ready = true;
                else if (kind == Message.Inputs) ReadInputs(guest, r);
                else if (kind == Message.Differs && _now - _lastRepair >= RepairPause) { _lastRepair = _now; Repairs++; StartRound(); }
            }
            else if (!IsHost && kind == Message.Frames) ReadFrames(r);
            else if (!IsHost && kind == Message.Check) CheckAgainst(r.ReadInt32(), r.ReadUInt64(), host: true);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { }
    }

    private void ReadInputs(Guest guest, BinaryReader r)
    {
        guest.Seen = Math.Clamp(r.ReadInt32(), guest.Seen, _frame - 1);
        for (int frame = r.ReadInt32(); r.BaseStream.Position < r.BaseStream.Length; frame++)
        {
            var input = PlayerInput.Read(r);
            if (frame != guest.Latest + 1 || frame > _frame + MostDelay * 2) continue;
            guest.Inputs[frame % KeptFrames] = input;
            guest.Latest = frame;
        }
    }

    private void ReadFrames(BinaryReader r)
    {
        int has = r.ReadInt32(), hostFrame = r.ReadInt32();
        if (has > _written) return;
        _hostHas = Math.Max(_hostHas, has);
        AdjustDelay(has - hostFrame);
        int players = CoopGames.Players(_core.System);
        for (int frame = r.ReadInt32(); r.BaseStream.Position < r.BaseStream.Length; frame++)
        {
            var inputs = new PlayerInput[players];
            for (int i = 0; i < players; i++) inputs[i] = PlayerInput.Read(r);
            if (frame != _decided + 1 || frame >= _frame + KeptFrames) continue;
            _frames[frame % KeptFrames] = inputs;
            _decided = frame;
        }
    }

    /// <summary>Uses the shortest delay at which the host never has to wait for our input.</summary>
    /// <param name="lead">How many frames beyond its next one the host already had our input for.</param>
    private void AdjustDelay(int lead)
    {
        if (_pausedBy.Length > 0 || _paused) { (_leastLead, _leadSamples) = (int.MaxValue, 0); return; }
        _leadSamples++;
        if (_leadSamples <= 30) return; // the last change needs time to show
        _leastLead = Math.Min(_leastLead, lead);
        if (_leastLead < 0 && Delay < MostDelay) Delay++;
        else if (_leadSamples < 300) return;
        else if (_leastLead >= 2 && Delay > 1) Delay--;
        (_leastLead, _leadSamples) = (int.MaxValue, 0);
    }

    // ---- pausing and leaving

    private void SetPaused(int player, bool paused)
    {
        _pausedBy = [.. _pausedBy.Where(p => p != player), .. paused ? [(byte)player] : Array.Empty<byte>()];
        foreach (int other in _guests.Keys) Send(other, Message.Pause, w => w.Write(_pausedBy), fast: false);
    }

    private void OnJoined(int player) { if (_guests.TryGetValue(player, out var guest)) guest.Joined = true; }

    private void OnLeft(int player, bool onPurpose)
    {
        if (!IsHost) { Ended ??= onPurpose ? $"{Name(0)} ended the game." : $"The connection to {Name(0)} was lost."; return; }
        if (!_guests.Remove(player)) return;
        if (_pausedBy.Contains((byte)player)) SetPaused(player, false);
        string next = _guests.Count == 0 ? "You can carry on by yourself." : "The game goes on without them.";
        Notice?.Invoke(onPurpose ? $"{Name(player)} left the game" : $"The connection to {Name(player)} was lost", next);
    }

    private void Wait() { if (!_waiting) (_waiting, _waitingSince) = (true, _now); }

    // ---- making sure the games are the same

    private void Compare(int frame)
    {
        ulong mine = Fingerprint(_core, frame / CheckEvery);
        if (!IsHost) { CheckAgainst(frame, mine, host: false); return; }
        foreach (var (player, guest) in _guests) if (guest.Ready) Send(player, Message.Check, w => { w.Write(frame); w.Write(mine); }, fast: false);
    }

    // The host's result can arrive before or after we have run that frame ourselves.
    private void CheckAgainst(int frame, ulong value, bool host)
    {
        int key = host ? frame : ~frame;
        if (!_checks.Remove(~key, out ulong other)) { _checks[key] = value; return; }
        if (other == value) { Matches++; return; }
        Repairs++;
        _checks.Clear();
        Send(0, Message.Differs, _ => { }, fast: false);
    }

    /// <summary>A number made from samples of the console's memory. Which samples changes each time, so all of it is covered in the end.</summary>
    public static ulong Fingerprint(IEmulatorCore core, int turn)
    {
        const int Samples = 16;
        uint size = core.System switch { SystemId.Nes => 0x800, SystemId.Snes => 0x20000, SystemId.N64 => 0x800000, _ => 0x10000 };
        uint spacing = size / Samples, length = Math.Min(512, spacing), offset = (uint)turn * length % spacing;
        ulong hash = 14695981039346656037;
        Span<byte> sample = stackalloc byte[512];
        for (uint i = 0; i < Samples; i++)
        {
            int read = core.ReadMemory(i * spacing + offset, sample[..(int)length]);
            foreach (byte b in sample[..read]) hash = (hash ^ b) * 1099511628211;
        }
        return hash;
    }
}
