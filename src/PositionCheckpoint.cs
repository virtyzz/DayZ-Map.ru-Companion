namespace CrosshairMarker;

internal sealed class PositionCheckpoint : IDisposable
{
    private readonly object sync;
    private readonly Action save;
    private readonly System.Threading.Timer timer;
    private bool dirty, disposed;

    public PositionCheckpoint(object sync, Action save)
    {
        this.sync = sync;
        this.save = save;
        timer = new(_ => Flush(), null, 30000, 30000);
    }

    public void MarkDirty() { lock (sync) if (!disposed) dirty = true; }

    internal void Flush()
    {
        lock (sync)
        {
            if (!dirty) return;
            try { save(); dirty = false; }
            catch (Exception ex) { AppRuntimeLog.Error("Position checkpoint failed", ex); }
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        lock (sync) { disposed = true; Flush(); }
    }
}
