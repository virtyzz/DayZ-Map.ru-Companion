namespace CrosshairMarker;

internal static class WheelMarkerDelivery
{
    internal static MapMarkerType MarkerFor(string label)
    {
        var type = label switch
        {
            "Опасность" => "triangle", "Клад" => "star", "Сбор" => "flag", "Метка" => "default",
            "Смерть" => "skull", "Тайник" => "camp", "База" => "home", _ => null
        };
        return MapMarkerType.All.FirstOrDefault(m => type == null ? m.Name == label : m.Id == type)
            ?? MapMarkerType.All.Single(m => m.Id == "default");
    }

    internal static async Task<string> SendAsync(RadialSettings settings, string label,
        TreasureDestinationSession destination, PlayerPositionUpdate? position, PerformanceSnapshot server,
        Func<TreasureMapBatch, Task<List<TreasureDeliveryOutcome>>> send, string? color = null)
    {
        if (position == null) return "Включите GPS и дождитесь координат";
        if (server.ConnectionId == null || position.ConnectionId != server.ConnectionId ||
            position.Server?.Address != server.Server) return "Жду GPS текущего сервера";
        var age = DateTimeOffset.UtcNow - position.MeasuredAt;
        if (age < TimeSpan.Zero || age > TimeSpan.FromSeconds(5)) return "GPS устарел • метка не отправлена";
        var map = PlayerPositionMapResolver.Resolve(destination, server);
        if (map.Id != position.MapId) return "Жду GPS текущей карты";
        if (!settings.Profiles.TryGetValue(destination.SessionId + ":" + map.Id, out var profileId) ||
            string.IsNullOrWhiteSpace(profileId)) return "Выберите профиль в настройках колеса";
        var profile = destination.Profiles.SingleOrDefault(p => p.Id == profileId && p.MapId == map.Id && p.Writable);
        if (profile == null) return "Профиль недоступен для записи";

        var marker = MarkerFor(label);
        var coordinate = new TreasureCoordinate(Guid.NewGuid().ToString("N"), position.X, position.Z, Height: position.Y);
        var batch = TreasureMapBridge.BuildCoordinateBatch(destination, map.Id, profileId, label, marker.Id, color ?? marker.Color, [coordinate]);
        var outcomes = await send(batch);
        var outcome = outcomes.SingleOrDefault(o => o.CaptureId == coordinate.CaptureId);
        var height = position.Y == 0 ? "рельеф" : $"Y {position.Y} м";
        return outcome?.Result switch
        {
            "imported" => $"Сохранено • X {position.X} • {height} • Z {position.Z} • {profile.Name}",
            "duplicate" => "Пропущено • повтор координат",
            _ => "Сайт не подтвердил запись"
        };
    }
}
