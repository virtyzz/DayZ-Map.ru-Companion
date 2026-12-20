using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CrosshairMarker;

// Owned by one GPS tracking loop. Never import text already present at startup.
internal sealed class LbPositionClipboard
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);
    private const string Number = @"-?[0-9]{1,6}(?:\.[0-9]{1,12})?";
    private static readonly Regex Format = new(
        $@"\A<({Number}) +({Number}) +({Number})> +{Number} +Degree\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private uint sequence = GetClipboardSequenceNumber();
    private DateTimeOffset observed = DateTimeOffset.UtcNow;
    private PlayerPosition? copy;

    public bool Poll()
    {
        var now = DateTimeOffset.UtcNow;
        var current = GetClipboardSequenceNumber();
        var previous = observed;
        if (now < previous || now - previous >= Lifetime)
        {
            sequence = current;
            observed = now;
            return Clear();
        }
        if (current != sequence && current != 0)
        {
            if (!OpenClipboard(0)) return Expire(now);
            string? text;
            try
            {
                text = ReadShortText();
                sequence = GetClipboardSequenceNumber();
                observed = now;
            }
            finally { CloseClipboard(); }
            // The change occurred between polls. Use the earlier bound for expiry.
            return Observe(text, previous, now);
        }
        if (current != 0) observed = now;
        return Expire(now);
    }

    internal bool Observe(string? text, DateTimeOffset previous, DateTimeOffset now)
    {
        if (text is { Length: <= 128 } && Format.Match(text.Trim()) is { Success: true } match)
        {
            double Value(int i) => double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
            copy = new(Value(1), Value(2), Value(3), now, previous + Lifetime);
            return true;
        }
        return Expire(now);
    }

    private bool Clear()
    {
        var changed = copy != null;
        copy = null;
        return changed;
    }

    private bool Expire(DateTimeOffset now) =>
        copy is { } p && (now < p.MeasuredAt || now >= p.PreciseUntil) && Clear();

    internal PlayerPosition Resolve(PlayerPosition hud, TreasureMapOption map, DateTimeOffset now)
    {
        Expire(now);
        if (copy is not { } p || hud.MeasuredAt < p.MeasuredAt) return hud;
        if (Math.Truncate(p.X) != hud.X || Math.Truncate(p.Y) != hud.Y || Math.Truncate(p.Z) != hud.Z
            || p.X < 0 || p.Z < 0 || (map.Width > 0 && p.X > map.Width) || (map.Height > 0 && p.Z > map.Height))
        {
            Clear();
            return hud;
        }
        return p with { MeasuredAt = hud.MeasuredAt };
    }

    // Read only a bounded Unicode text block, without changing clipboard contents.
    private static string? ReadShortText()
    {
        var handle = GetClipboardData(13); // CF_UNICODETEXT
        if (handle == 0 || GlobalSize(handle) is not (>= 2 and <= 260)) return null;
        var ptr = GlobalLock(handle);
        if (ptr == 0) return null;
        try
        {
            var length = (int)GlobalSize(handle) / 2;
            for (int i = 0; i < length; i++)
                if (Marshal.ReadInt16(ptr, i * 2) == 0) return Marshal.PtrToStringUni(ptr, i);
            return null;
        }
        finally { GlobalUnlock(handle); }
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
}
