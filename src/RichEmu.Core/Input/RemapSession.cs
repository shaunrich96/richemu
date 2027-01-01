namespace RichEmu.Core.Input;

public enum CaptureStatus { Bound, Conflict }
public enum ConflictChoice { Swap, Both, Cancel }
public sealed record CaptureResult(CaptureStatus Status, PadInput Input, IReadOnlyList<EmuControl> UsedBy);

/// <summary>"Press the new button": waits for one input and stores it, asking first if it is already used.</summary>
public sealed class RemapSession
{
    private readonly MappingStore _store;
    private readonly MappingKey _key;
    private readonly SystemId _system;
    private readonly string? _gameId;
    private readonly EmuControl _control;
    private readonly bool _add;
    private readonly HashSet<PadInput> _heldAtStart;
    private CaptureResult? _conflict;

    /// <param name="add">Keep the existing bindings and add another one.</param>
    /// <param name="current">What is pressed as the screen opens; ignored until released.</param>
    public RemapSession(MappingStore store, MappingKey key, SystemId system, string? gameId, EmuControl control, bool add, RawPad current)
    {
        (_store, _key, _system, _gameId, _control, _add) = (store, key, system, gameId, control, add);
        _heldAtStart = [.. current.Pressed()];
    }

    /// <summary>Call every frame. Returns null until something new is pressed.</summary>
    public CaptureResult? Poll(RawPad pad)
    {
        if (_conflict is not null) return null;
        var pressed = pad.Pressed().ToHashSet();
        _heldAtStart.IntersectWith(pressed);
        foreach (var input in pressed) if (!_heldAtStart.Contains(input)) return Capture(input);
        return null;
    }

    public CaptureResult Capture(PadInput input)
    {
        var profile = Profile();
        EmuControl[] usedBy = [.. profile.Controls.Where(c => c != _control && profile[c].Contains(input))];
        var result = new CaptureResult(usedBy.Length == 0 ? CaptureStatus.Bound : CaptureStatus.Conflict, input, usedBy);
        if (usedBy.Length == 0) Bind(profile, input); else _conflict = result;
        return result;
    }

    public void Resolve(ConflictChoice choice)
    {
        var conflict = _conflict ?? throw new InvalidOperationException("There is no conflict to resolve.");
        var (input, usedBy) = (conflict.Input, conflict.UsedBy);
        _conflict = null;
        if (choice == ConflictChoice.Cancel) return;
        var profile = Profile();
        if (choice == ConflictChoice.Swap)
        {
            // What this control gives up goes to whoever loses the new button.
            var givenUp = _add ? [] : profile[_control].Where(i => i != input);
            foreach (var other in usedBy) _store.SetBinding(_key, other, [.. profile[other].Where(i => i != input), .. givenUp]);
        }
        Bind(profile, input);
    }

    private MappingProfile Profile() => _store.Resolve(_key.PadGuid, _key.Player, _system, _gameId);

    private void Bind(MappingProfile profile, PadInput input) =>
        _store.SetBinding(_key, _control, _add ? [.. profile[_control], input] : [input]);
}

/// <summary>Takes every button held at the same moment as one shortcut, once the first is let go.</summary>
public sealed class ChordCapture(RawPad current)
{
    private readonly HashSet<PadInput> _heldAtStart = [.. current.Pressed()];
    private readonly List<PadInput> _chord = [];

    public IReadOnlyList<PadInput>? Poll(RawPad pad)
    {
        var pressed = pad.Pressed().ToHashSet();
        _heldAtStart.IntersectWith(pressed);
        pressed.ExceptWith(_heldAtStart);
        if (_chord.Any(i => !pressed.Contains(i))) return _chord;
        _chord.AddRange(pressed.Except(_chord));
        return null;
    }
}
