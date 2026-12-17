namespace CrosshairMarker;

internal sealed record MapMarkerType(string Id, string Icon, string Name, string Color)
{
    internal static readonly MapMarkerType[] All =
    [
        new("default", "⌖", "Обычный маркер", "#3498db"),
        new("cross", "×", "X", "#3498db"),
        new("home", "⌂", "Дом", "#e74c3c"),
        new("camp", "△", "Лагерь", "#27ae60"),
        new("safezone", "♢", "Безопасная зона", "#2ecc71"),
        new("blackmarket", "▣", "Чёрный рынок", "#34495e"),
        new("hospital", "+", "Госпиталь", "#e74c8c"),
        new("sniper", "⊙", "Снайпер", "#c0392b"),
        new("player", "♙", "Игрок", "#9b59b6"),
        new("flag", "⚑", "Флаг", "#d35400"),
        new("star", "☆", "Звезда", "#f1c40f"),
        new("car", "▰", "Авто", "#16a085"),
        new("parking", "P", "Парковка", "#7f8c8d"),
        new("heli", "✈", "Вертолёт", "#2980b9"),
        new("rail", "▤", "Железная дорога", "#8e44ad"),
        new("ship", "⚓", "Корабль", "#3498db"),
        new("scooter", "◉", "Скутер", "#1abc9c"),
        new("bank", "¤", "Банк", "#f39c12"),
        new("restaurant", "●", "Ресторан", "#e67e22"),
        new("post", "✉", "Почта", "#95a5a6"),
        new("castle", "♜", "Замок", "#7d3c98"),
        new("ranger-station", "♲", "Станция рейнджера", "#27ae60"),
        new("water", "♒", "Вода", "#3498db"),
        new("triangle", "▲", "Треугольник", "#e74c3c"),
        new("cow", "♧", "Корова", "#8b4513"),
        new("bear", "♛", "Медведь", "#2c3e50"),
        new("car-repair", "⚒", "Ремонт авто", "#d35400"),
        new("communications", "⌁", "Коммуникации", "#9b59b6"),
        new("roadblock", "▰", "Блокпост", "#c0392b"),
        new("stadium", "▭", "Стадион", "#f1c40f"),
        new("skull", "☠", "Череп", "#2c3e50"),
        new("rocket", "▲", "Ракета", "#e74c3c"),
        new("bbq", "♨", "BBQ", "#d35400"),
        new("ping", "●", "Пинг", "#2ecc71"),
        new("circle", "●", "Круг", "#3498db")
    ];
}
