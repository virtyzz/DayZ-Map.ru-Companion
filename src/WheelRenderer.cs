using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace CrosshairMarker;

internal static class WheelRenderer
{
    private static readonly Color Gold = Color.FromArgb(238, 177, 91);
    private static string Icon(string label) => label switch
    {
        "Авто" => "🚗", "Опасность" => "⚠", "Клад" => "💎", "Сбор" or "Флаг" => "⚑",
        "Метка" or "Обычный маркер" => "⌖", "Смерть" or "Череп" => "☠", "Тайник" => "📦",
        "База" or "Дом" => "🏠", "Вода" => "💧", "Больница" or "Госпиталь" => "✚",
        "Лагерь" => "⛺", "Вертолёт" => "🚁", "Звезда" => "★", "Парковка" => "P",
        "X" => "×", "Безопасная зона" => "🛡", "Чёрный рынок" => "💰", "Снайпер" => "⊙",
        "Игрок" => "👤", "Железная дорога" => "🚂", "Корабль" => "⚓", "Скутер" => "🛵",
        "Банк" => "🏦", "Ресторан" => "🍴", "Почта" => "✉", "Замок" => "🏰",
        "Станция рейнджера" => "🌲", "Треугольник" => "▲", "Корова" => "🐄", "Медведь" => "🐻",
        "Ремонт авто" => "🔧", "Коммуникации" => "📡", "Блокпост" => "🚧", "Стадион" => "🏟",
        "Ракета" => "🚀", "BBQ" => "♨", "Пинг" => "📍", "Круг" => "●",
        _ => "◆"
    };

    internal static Bitmap Render(int size, RadialSettings settings, int selected, bool notice, string message = "", bool preview = false)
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
        using var symbol = new Font("Segoe UI Emoji", 29, GraphicsUnit.Pixel);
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
            g.FillPath(active ? gold : sector, wedge);
            g.DrawPath(active ? accent : line, wedge);
            float x = 220 + 155 * MathF.Cos(angle * MathF.PI / 180);
            float y = 220 + 155 * MathF.Sin(angle * MathF.PI / 180);
            var ink = active ? Brushes.Black : Brushes.White;
            Label((i+1).ToString(), small, active ? ink : gold, x, y-31, 32);
            Label(Icon(settings.Labels[i]), symbol, ink, x, y-2, 60, 46);
            Label(settings.Labels[i], text, ink, x, y+28, 94);
        }
        g.FillEllipse(dark, 128, 128, 184, 184);
        g.DrawEllipse(line, 128, 128, 184, 184);
        Label((preview ? "ПРОСМОТР  /  F" : "DAYZ-MAP  /  F") + settings.Key, small, gold, 220, 182, 136);
        format.FormatFlags = 0;
        Label(selected < 0 ? settings.Mode switch
        {
            "keys" => "Цифры 1–8", "scroll" => "Прокрутите колесо",
            "focus" => "Наведите курсор", _ => "Сдвиньте мышь"
        } : settings.Labels[selected], text, Brushes.White, 220, 220, 158, 54);
        Label("Esc • отмена", small, Brushes.LightGray, 220, 258, 135);
        return bitmap;
    }
}
