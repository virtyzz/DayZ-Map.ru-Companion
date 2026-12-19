using CrosshairMarker;
using System.Text.Json;

internal static class WheelDeliveryTests
{
    internal static void Run()
    {
        var settings = new RadialSettings();
        var now = DateTimeOffset.UtcNow;
        var server = new PerformanceSnapshot(true, Server: "127.0.0.1:2302", ConnectionId: Guid.NewGuid(),
            MapName: "chernarusplus", MapMeasuredAt: now);
        var position = new PlayerPositionUpdate("local", "cherno", "", "gps", "uid",
            new("Player", "triangle", "#FFFFFF"), 1200, 83, 4472, now,
            Server: new("", server.Server, server.MapName), ConnectionId: server.ConnectionId);
        var destination = new TreasureDestinationSession("owner", DateTimeOffset.MaxValue,
            [new("cherno", "Chernarus", 15360, 15360)],
            [new("cherno", "cloud", "My map", true, "", "default", "#000000")]);
        int calls = 0;
        var result = "imported";
        string Submit(PlayerPositionUpdate? update, string label = "Вода", string? color = null) =>
            WheelMarkerDelivery.SendAsync(settings, label, destination, update, server, batch =>
            {
                calls++;
                var coordinate = batch.Coordinates.Single();
                var json = JsonSerializer.SerializeToElement(coordinate, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                if (json.GetProperty("height").GetInt32() != update!.Y || json.GetProperty("z").GetInt32() != update.Z)
                    throw new Exception("GPS altitude or horizontal coordinate lost");
                if (color!=null && batch.Template.Color!=color) throw new Exception("Sector color lost");
                if (batch.ProfileId != "cloud" || batch.MapId != "cherno" || coordinate.X != 1200 || coordinate.Z != 4472 ||
                    batch.Template.Name != label || (label == "Вода" && batch.Template.Type != "water") || batch.Markers.Count > 0)
                    throw new Exception("Wrong wheel request");
                return Task.FromResult(new List<TreasureDeliveryOutcome> { new(coordinate.CaptureId, result, "") });
            },color).GetAwaiter().GetResult();

        settings.Profiles["other:cherno"] = "cloud";
        settings.Profiles["owner:deerisle"] = "cloud";
        Submit(position);
        settings.Profiles["owner:cherno"] = "cloud";
        Submit(null);
        Submit(position with { MeasuredAt = now.AddSeconds(-10) });
        Submit(position with { MapId = "deerisle" });
        Submit(position with { ConnectionId = Guid.NewGuid() });
        destination.Profiles[0] = destination.Profiles[0] with { Writable = false };
        Submit(position);
        if (calls != 0) throw new Exception("Untrusted position or destination accepted");
        destination.Profiles[0] = destination.Profiles[0] with { Writable = true };
        if (!Submit(position with { Y = -12 }).Contains("Y -12 м") || !Submit(position with { Y = 0 }).Contains("рельеф"))
            throw new Exception("Unexpected altitude confirmation");
        foreach (var label in RadialSettings.Defaults().Concat(MapMarkerType.All.Select(m => m.Name)))
            if (!Submit(position, label).Contains("My map")) throw new Exception("Missing delivery confirmation");
        if (WheelMarkerDelivery.MarkerFor("Новая база").Id != "default" || !Submit(position, "Новая база").Contains("My map"))
            throw new Exception("Custom sector label lost");
        Submit(position, "База", "#1188ff");
        result = "duplicate";
        if (!Submit(position).Contains("повтор")) throw new Exception("Duplicate treated as successful import");
        result = "error";
        if (Submit(position).Contains("Сохранено")) throw new Exception("Failure treated as success");
    }
}
