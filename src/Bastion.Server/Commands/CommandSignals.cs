namespace Bastion.Server.Commands;

/// <summary>Weckt, wer auf die Ausgabe eines Skripts wartet.</summary>
public sealed class CommandSignals
{
    private readonly Dictionary<Guid, List<TaskCompletionSource>> _waiting = [];

    public sealed class Waiter(Task done, Action leave) : IDisposable
    {
        public Task Done { get; } = done;
        public void Dispose() => leave();
    }

    public Waiter Wait(Guid run)
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting)
        {
            if (!_waiting.TryGetValue(run, out var list)) _waiting[run] = list = [];
            list.Add(mine);
        }
        return new(mine.Task, () =>
        {
            lock (_waiting) if (_waiting.TryGetValue(run, out var list) && list.Remove(mine) && list.Count == 0) _waiting.Remove(run);
        });
    }

    public void Finished(Guid run)
    {
        lock (_waiting) if (_waiting.TryGetValue(run, out var list)) foreach (var one in list) one.TrySetResult();
    }
}
