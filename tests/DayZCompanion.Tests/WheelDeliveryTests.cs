using CrosshairMarker;
using System.Text.Json;

internal static class WheelDeliveryTests
{
    internal static void ClipboardPosition()
    {
        var clipboard = new LbPositionClipboard();
        var now = DateTimeOffset.UtcNow;
        var map = new TreasureMapOption("cherno", "Chernarus", 15360, 15360);
        var hud = new PlayerPosition(8082, 457, 9362, now);
        const string text = "<8082.56 457.202 9362.29> 50.9872 Degree";
        foreach (var invalid in new[] { "8082 457 9362", text + " extra", "<8082 457 9362>", text.Replace("457.202", "NaN") })
            if (clipboard.Observe(invalid, now, now)) throw new Exception("Invalid clipboard accepted");
        clipboard.Observe(text, now, now);
        var earlier = hud with { MeasuredAt = now.AddSeconds(-1) };
        if (clipboard.Resolve(earlier, map, now) != earlier) throw new Exception("Used a pre-copy frame");
        var precise = clipboard.Resolve(hud, map, now);
        if (precise is not { X: 8082.56, Y: 457.202, Z: 9362.29 } || precise.MeasuredAt != now)
            throw new Exception("Lost fractional coordinates");
        clipboard.Observe("unrelated", now, now.AddSeconds(8));
        if (clipboard.Resolve(hud, map, now.AddSeconds(9)) != precise ||
            clipboard.Resolve(hud, map, now.AddSeconds(10)) != hud) throw new Exception("Wrong clipboard expiry");
        foreach (var moved in new[] { hud with { X = 8083 }, hud with { Y = 458 }, hud with { Z = 9361 } })
        {
            clipboard.Observe(text, now, now);
            if (clipboard.Resolve(moved, map, now) != moved || clipboard.Resolve(hud, map, now) != hud)
                throw new Exception("Reused mismatched copy");
        }
        clipboard.Observe(text.Replace("457.202", "-457.202"), now, now);
        if (clipboard.Resolve(hud with { Y = -457 }, map, now).Y != -457.202)
            throw new Exception("Negative elevation was rounded down");
        clipboard.Observe(text, now, now);
        if (clipboard.Resolve(hud, map with { Width = 8082 }, now) != hud) throw new Exception("Outside map");

        var destination = new TreasureDestinationSession("owner", DateTimeOffset.MaxValue, [map],
            [new("cherno", "cloud", "My map", true, "", "default", "#000000")]);
        var bridge = new PlayerPositionMapBridge(() => destination);
        bridge.SetTrackingEnabled(true);
        var server = new PerformanceSnapshot(true, Server: "127.0.0.1:2302", ConnectionId: Guid.NewGuid(),
            MapName: "chernarusplus", MapMeasuredAt: now);
        var settings = new RadialSettings();
        settings.Profiles["owner:cherno"] = "cloud";
        foreach (var expired in new[] { false, true })
        {
            bridge.Queue(new() { MapId = map.Id }, expired ? precise with { PreciseUntil = now.AddSeconds(-1) } : precise, server);
            var expected = expired ? hud : precise;
            var result = WheelMarkerDelivery.SendAsync(settings, 2, destination, bridge.GetLatestPosition(), server, batch =>
            {
                var point = batch.Coordinates.Single();
                var json = JsonSerializer.SerializeToElement(point, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                if (json.GetProperty("height").GetDouble() != expected.Y || json.GetProperty("x").GetDouble() != expected.X ||
                    json.GetProperty("z").GetDouble() != expected.Z) throw new Exception("Wrong treasure payload");
                return Task.FromResult(new List<TreasureDeliveryOutcome> { new(point.CaptureId, "imported", "") });
            }).GetAwaiter().GetResult();
            if (!result.Contains("Сохранено")) throw new Exception(result);
        }
    }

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
        WheelOverviewTarget? overview = null;
        WheelDestination? displayed = null;
        var expectedProfile = "cloud";
        var result = "imported";
        string Submit(PlayerPositionUpdate? update, string label = "Вода", string? color = null, string? type = null)
        {
            settings.Labels[3] = label;
            settings.Colors[3] = color;
            settings.Types = [];
            settings.Normalize();
            if (type != null) settings.Types[3] = type;
            return WheelMarkerDelivery.SendAsync(settings, 3, destination, update, server, batch =>
            {
                calls++;
                var coordinate = batch.Coordinates.Single();
                var json = JsonSerializer.SerializeToElement(coordinate, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                if (json.GetProperty("height").GetInt32() != update!.Y || json.GetProperty("z").GetInt32() != update.Z)
                    throw new Exception("GPS altitude or horizontal coordinate lost");
                if (batch.Template.Color != (color ?? settings.MarkerAt(3).Color)) throw new Exception("Sector color lost");
                if (type != null && batch.Template.Type != type) throw new Exception("Explicit type lost");
                if (batch.ProfileId != expectedProfile || batch.MapId != "cherno" || coordinate.X != 1200 || coordinate.Z != 4472 ||
                    batch.Template.Name != label || (type == null && label == "Вода" && batch.Template.Type != "water") || batch.Markers.Count > 0)
                    throw new Exception("Wrong wheel request");
                return Task.FromResult(new List<TreasureDeliveryOutcome> { new(coordinate.CaptureId, result, "") });
            },overview,displayed).GetAwaiter().GetResult();
        }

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
        settings.UseOverviewProfile = true;
        settings = settings.Clone();
        Submit(position);
        overview = new("deerisle", "cloud");
        Submit(position);
        overview = new("cherno", null);
        Submit(position);
        destination.Profiles.Add(new("cherno", "second", "Overview", false, "", "default", "#000000"));
        overview = new("cherno", "second");
        Submit(position);
        if (calls != 0) throw new Exception("Invalid overview target fell back to a saved profile");
        destination.Profiles[1] = destination.Profiles[1] with { Writable = true };
        displayed = WheelMarkerDelivery.Resolve(settings, destination, destination.Maps[0], new("cherno", "cloud"));
        if (displayed.MapName != "Chernarus" || displayed.Description != "My map")
            throw new Exception("Wheel destination labels missing");
        Submit(position);
        if (calls != 0) throw new Exception("Sent to a profile different from the displayed one");
        displayed = WheelMarkerDelivery.Resolve(settings, destination, destination.Maps[0], overview);
        expectedProfile = "second";
        if (!Submit(position).Contains("Overview")) throw new Exception("Overview profile ignored");
        settings.UseOverviewProfile = false;
        displayed = null;
        expectedProfile = "cloud";
        if (!Submit(position with { Y = -12 }).Contains("Y -12 м") || !Submit(position with { Y = 0 }).Contains("рельеф"))
            throw new Exception("Unexpected altitude confirmation");
        foreach (var label in RadialSettings.Defaults().Concat(MapMarkerType.All.Select(m => m.Name)))
            if (!Submit(position, label).Contains("My map")) throw new Exception("Missing delivery confirmation");
        if (RadialSettings.LegacyMarker("Новая база").Id != "default" || !Submit(position, "Новая база").Contains("My map"))
            throw new Exception("Custom sector label lost");
        Submit(position, "База", "#1188ff");
        Submit(position, "Вода", "#1188ff", "star");
        Submit(position, "Тайник на втором этаже у лестницы", null, "home");
        result = "duplicate";
        if (!Submit(position).Contains("повтор")) throw new Exception("Duplicate treated as successful import");
        result = "error";
        if (Submit(position).Contains("Сохранено")) throw new Exception("Failure treated as success");
    }
}
