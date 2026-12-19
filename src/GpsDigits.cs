namespace CrosshairMarker;

// Only unambiguous three-field HUDs with separated glyphs qualify. Unknown shapes,
// labels, merged digits and noisy backgrounds always go through full OCR.
internal sealed class GpsDigits
{
    private readonly Dictionary<string, (char Digit, DateTimeOffset Seen, bool Confirmed)> templates = new();
    private DateTimeOffset verified;
    internal void Reset() { templates.Clear(); verified = default; }

    internal static string[]? Segment(byte[] mask, int width, int height)
    {
        if (height > 512 || width > 2048) return null;
        Span<(int Left, int Right)> runs = stackalloc (int, int)[19];
        int top = height, bottom = -1, count = 0, left = -1;
        for (int x = 0; x <= width; x++)
        {
            bool ink = false;
            if (x < width)
                for (int y = 0; y < height; y++)
                    if (mask[y * width + x] != 0)
                    {
                        ink = true;
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
            if (ink && left < 0) left = x;
            if (!ink && left >= 0)
            {
                if (count == runs.Length) return null;
                runs[count++] = (left, x);
                left = -1;
            }
        }
        var h = bottom - top + 1;
        if (count < 3 || h is < 5 or > 48) return null;
        var gap = Math.Max(3, (h + 3) / 4);
        var keys = new string[count + 2];
        int spaces = 0;
        Span<char> columns = stackalloc char[145];
        columns[0] = (char)h;
        for (int i = 0; i < count; i++)
        {
            var (start, end) = runs[i];
            if (end - start > h) return null;
            if (i > 0 && start - runs[i-1].Right >= gap)
            {
                if (spaces == 2) return null;
                keys[i + spaces++] = " ";
            }
            int n = 1;
            for (int x = start; x < end; x++)
                for (int y = top; y <= bottom; y += 16)
                {
                    int bits = 0;
                    for (int dy = 0; dy < 16 && y + dy <= bottom; dy++)
                        bits |= mask[(y + dy) * width + x] << dy;
                    columns[n++] = (char)bits;
                }
            keys[i + spaces] = new string(columns[..n]);
        }
        return spaces == 2 ? keys : null;
    }

    internal void Learn(string[]? keys, string reading, DateTimeOffset now)
    {
        if (keys is null || reading.Length != keys.Length) return;
        for (int i = 0; i < keys.Length; i++)
            if (keys[i] == " " ? reading[i] != ' ' : !char.IsAsciiDigit(reading[i]) && reading[i] != '-') return;
        if (templates.Count > 256) Reset();
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (key == " ") continue;
            if (!templates.TryGetValue(key, out var item)) templates[key] = (reading[i], now, false);
            else if (item.Digit != reading[i]) templates[key] = ('?', now, false);
            else if (now > item.Seen) templates[key] = (reading[i], now, true);
        }
        verified = now;
    }

    internal bool TryRead(string[]? keys, DateTimeOffset now, out string text)
    {
        text = "";
        if (keys is null || now < verified || now - verified >= TimeSpan.FromSeconds(5)) return false;
        Span<char> chars = stackalloc char[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i] == " ") chars[i] = ' ';
            else if (templates.TryGetValue(keys[i], out var match) && match.Confirmed) chars[i] = match.Digit;
            else return false;
        }
        text = new string(chars);
        return true;
    }
}
