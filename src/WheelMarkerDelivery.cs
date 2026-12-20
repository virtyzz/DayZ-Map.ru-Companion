namespace CrosshairMarker;

internal sealed record WheelOverviewTarget(string MapId, string? ProfileId);
internal sealed record WheelDestination(string SessionId, string MapId, string MapName, string? ProfileId, string Description);

internal static class WheelMarkerDelivery
{
    internal static WheelDestination Resolve(RadialSettings settings, TreasureDestinationSession destination,
        TreasureMapOption map, WheelOverviewTarget? overview)
    {
        WheelDestination Missing(string reason) => new(destination.SessionId, map.Id, map.Name, null, reason);
        string? profileId;
        if (settings.UseOverviewProfile)
        {
            if (overview == null) return Missing("Откройте карту в «Обзоре»");
            if (overview.MapId != map.Id) return Missing("Карта в «Обзоре» не совпадает с GPS");
            profileId = overview.ProfileId;
            if (string.IsNullOrWhiteSpace(profileId)) return Missing("Выберите облачный профиль в «Обзоре»");
        }
        else if (!settings.Profiles.TryGetValue(destination.SessionId + ":" + map.Id, out profileId) ||
            string.IsNullOrWhiteSpace(profileId)) return Missing("Выберите профиль в настройках колеса");
        var profile = destination.Profiles.SingleOrDefault(p => p.Id == profileId && p.MapId == map.Id && p.Writable);
        return profile == null ? Missing("Профиль недоступен для записи")
            : new(destination.SessionId, map.Id, map.Name, profile.Id, profile.Name);
    }

    internal static async Task<string> SendAsync(RadialSettings settings, int index,
        TreasureDestinationSession destination, PlayerPositionUpdate? position, PerformanceSnapshot server,
        Func<TreasureMapBatch, Task<List<TreasureDeliveryOutcome>>> send,
        WheelOverviewTarget? overview = null, WheelDestination? displayed = null)
    {
        if (position == null) return "Включите GPS и дождитесь координат";
        if (server.ConnectionId == null || position.ConnectionId != server.ConnectionId ||
            position.Server?.Address != server.Server) return "Жду GPS текущего сервера";
        var age = DateTimeOffset.UtcNow - position.MeasuredAt;
        if (age < TimeSpan.Zero || age > TimeSpan.FromSeconds(5)) return "GPS устарел • метка не отправлена";
        var map = PlayerPositionMapResolver.Resolve(destination, server);
        if (map.Id != position.MapId) return "Жду GPS текущей карты";
        var target = Resolve(settings, destination, map, overview);
        if (target.ProfileId is not { } profileId) return target.Description;
        if (displayed != null && displayed != target) return "Карта или профиль изменились • откройте колесо снова";

        if (position.PreciseUntil <= DateTimeOffset.UtcNow)
            position = position with { X = Math.Truncate(position.X), Y = Math.Truncate(position.Y), Z = Math.Truncate(position.Z) };
        var marker = settings.MarkerAt(index);
        var coordinate = new TreasureCoordinate(Guid.NewGuid().ToString("N"), position.X, position.Z, Height: position.Y);
        var batch = TreasureMapBridge.BuildCoordinateBatch(destination, map.Id, profileId, settings.Labels[index], marker.Id, settings.Colors[index] ?? marker.Color, [coordinate]);
        var outcomes = await send(batch);
        var outcome = outcomes.SingleOrDefault(o => o.CaptureId == coordinate.CaptureId);
        var height = position.Y == 0 ? "рельеф" : $"Y {position.Y} м";
        return outcome?.Result switch
        {
            "imported" => $"Сохранено • X {position.X} • {height} • Z {position.Z} • {target.Description}",
            "duplicate" => "Пропущено • повтор координат",
            _ => "Сайт не подтвердил запись"
        };
    }
}
