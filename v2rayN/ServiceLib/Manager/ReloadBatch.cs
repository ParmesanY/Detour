namespace ServiceLib.Manager;

/// <summary>Changes that settle together use one core build. Each guarded request keeps its own last-minute check.</summary>
internal sealed class ReloadBatch(TimeSpan delay, Func<Func<bool>?, Task<bool>> reload)
{
    private readonly List<Func<bool>?> _guards = [];
    private TaskCompletionSource<bool>? _next;

    internal Task<bool> RequestAsync(Func<bool>? guard = null)
    {
        lock (_guards)
        {
            _guards.Add(guard);
            var batch = _next ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = FlushAsync(batch, _guards.Count);
            return batch.Task;
        }
    }

    private async Task FlushAsync(TaskCompletionSource<bool> batch, int count)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        Func<bool>?[] guards;
        lock (_guards)
        {
            if (_next != batch || _guards.Count != count) return;
            guards = [.. _guards];
            _guards.Clear();
            _next = null;
        }
        try
        {
            // An explicit, unconditional restart needs no permission from older requests.
            batch.SetResult(await reload(guards.Contains(null) ? null : () => guards.Any(g => g!())));
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"Core reload: {ex.GetType().Name}");
            batch.SetResult(false);
        }
    }
}
