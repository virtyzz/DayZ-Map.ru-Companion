namespace CrosshairMarker;

// Keep one waiting frame while OCR runs. New HUD values replace it, but
// identical frames leave its original capture time intact.
internal sealed class PlayerPositionHudFrames : IDisposable
{
    private byte[] lastMask = [], scratch = [], row = [];
    private Size lastSize;
    private DateTimeOffset? lastSubmittedAt;
    private CapturedWindowImage? pending;

    public void Observe(CapturedWindowImage frame, TimeSpan confirmationInterval, DateTimeOffset? confirmAfter, bool takeOwnership = false)
    {
        var size = frame.Image.Size;
        PlayerPositionCaptureService.ReadHudMask(frame.Image, ref scratch, ref row);
        var changed = lastSize != size || Changed(scratch, lastMask, size.Width);
        var forceConfirmation = confirmAfter is { } after && frame.MeasuredAt > after
            && (pending is null || pending.MeasuredAt <= after);
        var due = pending is null && frame.MeasuredAt - lastSubmittedAt >= confirmationInterval;
        if (!changed && !forceConfirmation && !due) return;

        pending?.Dispose();
        pending = takeOwnership ? frame.Transfer() :
            new CapturedWindowImage((Bitmap)frame.Image.Clone(), frame.ClientBounds, frame.MeasuredAt);
        (lastMask, scratch) = (scratch, lastMask);
        lastSize = size;
    }

    // A single isolated bright terrain pixel is not a glyph. Compare against the last
    // submitted mask so ignored changes cannot accumulate into a missed digit.
    internal static bool Changed(byte[] current, byte[] previous, int width)
    {
        if (current.AsSpan().SequenceEqual(previous)) return false;
        if (current.Length != previous.Length || width < 32 || current.Length / width < 8) return true;
        int differences = 0;
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == previous[i]) continue;
            if (++differences > 2) return true;
            int x = i % width;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int j = i + dy * width + dx;
                    if (i == j || (uint)(x + dx) >= width || (uint)j >= current.Length) continue;
                    if (current[j] != 0 || previous[j] != 0) return true;
                }
        }
        return false;
    }

    // The tracker waits for recognition to finish before observing another frame.
    public byte[] SubmittedMask => lastMask;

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
        lastMask = scratch = row = [];
        lastSize = default;
        lastSubmittedAt = null;
    }

    public void Dispose() => Reset();
}
