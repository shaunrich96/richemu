using System.Collections.Concurrent;

namespace RichEmu.Player;

/// <summary>Brings the second half of every await back to the game loop's own thread.</summary>
public sealed class LoopContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Work, object? State)> _work = new();
    public override void Post(SendOrPostCallback work, object? state) => _work.Enqueue((work, state));
    public void Run() { while (_work.TryDequeue(out var item)) item.Work(item.State); }
}
