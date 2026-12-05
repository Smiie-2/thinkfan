using Avalonia.Threading;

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

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public bool HasThreadAccess => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
