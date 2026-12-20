using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace CrosshairMarker;

internal static class WheelRenderer
{
    private static readonly Color Gold = Color.FromArgb(238, 177, 91);
    private static readonly Bitmap Icons = LoadIcons();
    private static Bitmap LoadIcons()
    {
        using var stream = typeof(WheelRenderer).Assembly.GetManifestResourceStream("WheelIcons.png")!;
        using var image = new Bitmap(stream);
        if (image.Width != MapMarkerType.All.Length * 64) throw new InvalidDataException("Rebuild wheel icons");
        return new Bitmap(image);
    }

    private static void DrawIcon(Graphics graphics, RadialSettings settings, int index, float x, float y)
    {
        var marker = settings.MarkerAt(index);
        int column = Array.IndexOf(MapMarkerType.All, marker);
        var color = ColorTranslator.FromHtml(settings.Colors[index] ?? marker.Color);
        using var tint = new ImageAttributes();
        tint.SetColorMatrix(new ColorMatrix { Matrix00 = color.R / 255f, Matrix11 = color.G / 255f, Matrix22 = color.B / 255f });
        graphics.DrawImage(Icons, new Rectangle((int)x - 15, (int)y - 15, 30, 30), column * 64, 0, 64, 64, GraphicsUnit.Pixel, tint);
    }

    internal static Bitmap Render(int size, RadialSettings settings, int selected, bool notice, string message = "", bool preview = false, bool layout = false,
        WheelDestination? destination = null)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(size / 440f, size / 440f);
        using var gold = new SolidBrush(Gold);
        using var dark = new SolidBrush(Color.FromArgb(232, 17, 22, 30));
        using var sector = new SolidBrush(Color.FromArgb(220, 29, 35, 44));
        using var line = new Pen(Color.FromArgb(100, 160, 173, 190), 1);
        using var accent = new Pen(Gold, 3);
        using var text = new Font("Segoe UI", 14, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var highlight = new SolidBrush(Color.FromArgb(245, 40, 61, 70));
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        void Label(string str, Font font, Brush ink, float x, float y, float width, float height = 22)
            => g.DrawString(str, font, ink, new RectangleF(x-width/2, y-height/2, width, height), format);

        if (notice)
        {
            g.FillRectangle(dark, 32, 302, 376, 82);
            g.FillRectangle(gold, 32, 302, 3, 82);
            Label(settings.Labels[selected], text, gold, 220, 321, 302);
            format.FormatFlags = 0;
            Label(message, small, Brushes.White, 220, 355, 352, 46);
            return bitmap;
        }

        for (int i = 0; i < 8; i++)
        {
            bool active = selected == i;
            float angle = i * 45 - 90;
            using var wedge = new GraphicsPath();
            wedge.AddArc(8, 8, 424, 424, angle - 21.8f, 43.6f);
            wedge.AddArc(122, 122, 196, 196, angle + 21.8f, -43.6f);
            wedge.CloseFigure();
            g.FillPath(active ? highlight : sector, wedge);
            g.DrawPath(active ? accent : line, wedge);
            float x = 220 + 155 * MathF.Cos(angle * MathF.PI / 180);
            float y = 220 + 155 * MathF.Sin(angle * MathF.PI / 180);
            var ink = Brushes.White;
            Label((i+1).ToString(), small, active ? ink : gold, x, y-31, 32);
            DrawIcon(g, settings, i, x, y-2);
            Label(settings.Labels[i], text, ink, x, y+28, 94);
        }
        if (layout) return bitmap;
        g.FillEllipse(dark, 128, 128, 184, 184);
        g.DrawEllipse(line, 128, 128, 184, 184);
        Label((preview ? "ПРОСМОТР · " : "") + settings.Binding.DisplayText, small, gold, 220, destination == null ? 182 : 159, destination == null ? 152 : 122);
        format.FormatFlags = 0;
        Label(selected < 0 ? settings.Mode switch
        {
            "keys" => "Цифры 1–8", "scroll" => "Прокрутите колесо",
            "focus" => "Наведите курсор", _ => "Сдвиньте мышь"
        } : settings.Labels[selected], text, Brushes.White, 220, destination == null ? 220 : 189, 154, 40);
        if (destination != null)
        {
            using var divider = new Pen(Color.FromArgb(95, 160, 173, 190));
            g.DrawLine(divider, 172, 212, 268, 212);
            format.FormatFlags = StringFormatFlags.NoWrap;
            Label(destination.MapName, small, Brushes.LightGray, 220, 226, 164);
            format.FormatFlags = StringFormatFlags.LineLimit;
            Label(destination.Description, destination.ProfileId == null ? small : text,
                destination.ProfileId == null ? gold : Brushes.Turquoise, 220, 251, 144, 38);
        }
        Label("Esc • отмена", small, Brushes.LightGray, 220, destination == null ? 258 : 282, 116);
        return bitmap;
    }
}
