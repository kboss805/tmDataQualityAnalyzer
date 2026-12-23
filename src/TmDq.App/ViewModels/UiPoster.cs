using System;
using System.Threading;

namespace TmDq.App.ViewModels;

/// <summary>
/// Carries what the core reports on its own threads to the thread this was made on (the UI's), in order. Made where
/// there is no such thread to post to (a test), it runs each action where it is, one at a time.
/// </summary>
internal sealed class UiPoster
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly Lock _oneAtATime = new();

    public void Post(Action action)
    {
        if (_ui is not null)
        {
            _ui.Post(_ => action(), null);
            return;
        }
        lock (_oneAtATime) action();
    }
}
