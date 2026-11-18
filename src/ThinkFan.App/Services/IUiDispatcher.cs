using Microsoft.UI.Dispatching;

namespace ThinkFan.App.Services;

/// <summary>
/// Minimal UI-thread marshaller. Backends raise telemetry on their own timer thread; every
/// view model funnels those callbacks through here before touching observable state.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>True when the caller is already on the UI thread.</summary>
    bool HasThreadAccess { get; }

    /// <summary>Run <paramref name="action"/> on the UI thread.</summary>
    void Post(Action action);
}

public sealed class DispatcherQueueUiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public bool HasThreadAccess => queue.HasThreadAccess;

    public void Post(Action action)
    {
        if (queue.HasThreadAccess)
        {
            action();
        }
        else
        {
            queue.TryEnqueue(() => action());
        }
    }
}
