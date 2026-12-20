namespace CrosshairMarker;

// GPS runs off the UI thread. Keep one UI callback and read the newest sample
// when it runs, even if WebView2 was busy for several measurements.
internal sealed class SessionMapPositionFeed : IDisposable
{
    private readonly PlayerPositionMapBridge bridge;
    private readonly Action<Action> post;
    private readonly Func<Task> refresh;
    private readonly object sync = new();
    private bool scheduled, dirty, disposed;

    public SessionMapPositionFeed(PlayerPositionMapBridge bridge, Action<Action> post, Func<Task> refresh)
    {
        this.bridge = bridge;
        this.post = post;
        this.refresh = refresh;
        bridge.PositionQueued += Request;
        bridge.StateChanged += Request;
    }

    public void Request()
    {
        lock (sync)
        {
            if (disposed) return;
            if (scheduled) { dirty = true; return; }
            scheduled = true;
        }
        try { post(Flush); }
        catch (InvalidOperationException) // Window handle closed or being recreated.
        {
            lock (sync) scheduled = false;
        }
    }

    private async void Flush()
    {
        lock (sync)
        {
            if (disposed) return;
            dirty = false;
        }
        try { await refresh(); }
        catch (Exception ex) { AppRuntimeLog.Error("Map position refresh", ex); }
        finally
        {
            bool again;
            lock (sync)
            {
                scheduled = false;
                again = dirty && !disposed;
            }
            if (again) Request();
        }
    }

    public void Dispose()
    {
        lock (sync) disposed = true;
        bridge.PositionQueued -= Request;
        bridge.StateChanged -= Request;
    }
}
