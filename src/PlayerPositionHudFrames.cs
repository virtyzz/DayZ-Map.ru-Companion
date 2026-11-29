namespace CrosshairMarker;

// Keep one waiting frame while OCR runs. New HUD values replace it, but
// identical frames leave its original capture time intact.
internal sealed class PlayerPositionHudFrames : IDisposable
{
    private byte[]? lastMask;
    private Size lastSize;
    private DateTimeOffset? lastSubmittedAt;
    private CapturedWindowImage? pending;

    public void Observe(CapturedWindowImage frame, TimeSpan confirmationInterval, DateTimeOffset? confirmAfter)
    {
        var size = frame.Image.Size;
        var mask = PlayerPositionCaptureService.ReadHudMask(frame.Image);
        var changed = lastSize != size || !mask.AsSpan().SequenceEqual(lastMask);
        var forceConfirmation = confirmAfter is { } after && frame.MeasuredAt > after
            && (pending is null || pending.MeasuredAt <= after);
        var due = pending is null && frame.MeasuredAt - lastSubmittedAt >= confirmationInterval;
        if (!changed && !forceConfirmation && !due) return;

        pending?.Dispose();
        pending = frame with { Image = (Bitmap)frame.Image.Clone() };
        lastMask = mask;
        lastSize = size;
    }

    public CapturedWindowImage? TakePending()
    {
        var next = pending;
        pending = null;
        if (next is not null) lastSubmittedAt = next.MeasuredAt;
        return next;
    }

    public void Reset()
    {
        pending?.Dispose();
        pending = null;
        lastMask = null;
        lastSize = default;
        lastSubmittedAt = null;
    }

    public void Dispose() => Reset();
}
