namespace CrosshairMarker;

internal sealed class PlayerPositionTrackingController : IDisposable
{
    private readonly PlayerPositionCaptureService capture;
    private readonly PlayerPositionMapBridge bridge;
    private readonly Func<PlayerPositionTrackingSettings> getSettings;
    private readonly Action<PlayerPositionTrackingSettings> save;
    private readonly Func<PerformanceSnapshot>? getServer;
    private CancellationTokenSource? cancellation;
    private readonly object lifecycle = new();
    private DateTimeOffset lastErrorLoggedAt;
    private string lastLoggedError = "";

    public PlayerPositionTrackingController(PlayerPositionCaptureService capture, PlayerPositionMapBridge bridge, Func<PlayerPositionTrackingSettings> getSettings, Action<PlayerPositionTrackingSettings> save, Func<PerformanceSnapshot>? getServer = null)
    { this.capture = capture; this.bridge = bridge; this.getSettings = getSettings; this.save = save; this.getServer = getServer; }

    public void Refresh()
    {
        var settings = getSettings(); settings.Normalize();
        if (settings.Enabled && !settings.Paused && cancellation is null) Start();
        if ((!settings.Enabled || settings.Paused) && cancellation is not null) Stop();
    }
    private void Start()
    {
        lock (lifecycle)
        {
            if (cancellation is not null) return;
            var owner = cancellation = new CancellationTokenSource();
            var token = owner.Token;
            capture.SetTrackingEnabled(true);
            _ = Task.Run(() => RunAsync(owner, token));
        }
    }
    private void Stop()
    {
        lock (lifecycle)
        {
            cancellation?.Cancel();
            cancellation = null;
            capture.SetTrackingEnabled(false);
        }
    }
    private async Task RunAsync(CancellationTokenSource owner, CancellationToken token)
    {
        var samplePeriod = TimeSpan.FromMilliseconds(250);
        using var timer = new PeriodicTimer(samplePeriod);
        using var frames = new PlayerPositionHudFrames();
        (string Server, Guid? ConnectionId, TreasureMapOption Map, GameWindowState Window, Rectangle Region)? lastSource = null;
        PlayerPosition? lastPosition = null;
        var clipboard = new LbPositionClipboard();
        PlayerPosition? unconfirmed = null;
        Task<PlayerPositionOcrResult>? recognition = null;
        var generation = 0;
        var recognitionGeneration = 0;
        var lastFailureSavedAt = DateTimeOffset.MinValue;
        try
        {
            do
            {
                var settings = getSettings();
                settings.Normalize();
                if (!settings.Enabled || settings.Paused) break;
                // A fresh sample will be taken before consuming the OCR result.
                if (recognition is { IsCompleted: false }) continue;
                var originalRegion = settings.Clone();
                try
                {
                    var session = bridge.GetSession()
                        ?? throw new DayZCompanionException("Откройте DayZ-Map в браузере — карта будет определена по текущему серверу DayZ.");
                    var server = getServer?.Invoke() ?? new PerformanceSnapshot();
                    var map = PlayerPositionMapResolver.Resolve(session, server);
                    settings.SelectMap(map.Id);
                    var clipboardChanged = clipboard.Poll();
                    var (window, captured) = await capture.CaptureCoordinatesAsync(settings, token);
                    using var frame = captured;
                    var source = (server.Server, server.ConnectionId, map, window,
                        settings.GetScreenRectangle(new Rectangle(Point.Empty, window.ClientBounds.Size)));
                    if (source != lastSource)
                    {
                        if (lastSource != null) clipboard = new LbPositionClipboard();
                        lastSource = source;
                        lastPosition = unconfirmed = null;
                        frames.Reset();
                        generation++;
                    }

                    if (recognition is { IsCompleted: true })
                    {
                        var completed = recognition;
                        recognition = null;
                        try
                        {
                            var result = await completed;
                            if (recognitionGeneration == generation)
                            {
                                var position = result.Position;
                                if (position is null)
                                {
                                    unconfirmed = null;
                                    throw new DayZCompanionException(result.Message);
                                }

                                if (lastPosition is { } previous && unconfirmed is { } candidate)
                                {
                                    unconfirmed = null;
                                    position = ResolveConfirmation(previous, candidate, position)
                                        ?? throw new DayZCompanionException("Скачок координат не подтвердился при повторном считывании.");
                                }
                                else if (lastPosition is { } last && RequiresConfirmation(last, position))
                                {
                                    unconfirmed = position;
                                    position = null;
                                }

                                if (position is not null) position = clipboard.Resolve(position, map, DateTimeOffset.UtcNow);
                                if (position is not null && (lastPosition is null || !SameCoordinates(lastPosition, position)
                                    || position.PreciseUntil != lastPosition.PreciseUntil
                                    || position.MeasuredAt - lastPosition.MeasuredAt >= TimeSpan.FromSeconds(settings.IntervalSeconds)
                                    || settings.ConsecutiveErrors > 0))
                                {
                                    token.ThrowIfCancellationRequested();
                                    var current = getSettings();
                                    var currentServer = getServer?.Invoke() ?? new PerformanceSnapshot();
                                    if (current.Enabled && !current.Paused && current.HasSameRegion(originalRegion)
                                        && currentServer.Server == server.Server && currentServer.ConnectionId == server.ConnectionId
                                        && PlayerPositionMapResolver.Resolve(session, currentServer) == map)
                                    {
                                        if (!current.RegionRelativeToWindow) current.CopyRegionFrom(settings);
                                        current.SelectMap(map.Id);
                                        bridge.Queue(current, position, currentServer);
                                        lastPosition = position;
                                        current.LastX = position.X; current.LastY = position.Y; current.LastZ = position.Z;
                                        current.LastError = ""; current.ConsecutiveErrors = 0;
                                        lastLoggedError = "";
                                        lastFailureSavedAt = DateTimeOffset.MinValue;
                                        SaveRuntimeState(current);
                                        settings = current;
                                    }
                                }
                            }
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            if (recognitionGeneration == generation) RecordFailure(settings, ex, ref lastFailureSavedAt);
                        }
                    }

                    var interval = settings.ConsecutiveErrors > 0 ? Math.Min(settings.IntervalSeconds, 1) : settings.IntervalSeconds;
                    var period = settings.ConsecutiveErrors > 0 && unconfirmed is null
                        ? TimeSpan.FromSeconds(interval) : samplePeriod;
                    if (timer.Period != period) timer.Period = period;
                    if (clipboardChanged) frames.Reset();
                    frames.Observe(frame, TimeSpan.FromSeconds(interval), unconfirmed?.MeasuredAt, takeOwnership: true);
                    if (recognition is null && frames.TakePending() is { } pending)
                    {
                        recognitionGeneration = generation;
                        // Preprocessing and OCR can take time.
                        var confirm = unconfirmed is not null;
                        var mask = frames.SubmittedMask;
                        recognition = Task.Run(() => capture.RecognizeFrameAsync(pending, map, token,
                            confirm: confirm, submittedMask: mask));
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    capture.ReleaseSession();
                    timer.Period = TimeSpan.FromSeconds(1);
                    frames.Reset();
                    unconfirmed = null;
                    generation++;
                    RecordFailure(settings, ex, ref lastFailureSavedAt);
                }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (recognition is not null)
            {
                try { await recognition; }
                catch (Exception) when (token.IsCancellationRequested || recognitionGeneration != generation) { }
                catch (Exception ex) { AppRuntimeLog.Error("Player position OCR failed", ex); }
            }

            // A stopped worker may finish after tracking has already restarted.
            lock (lifecycle)
            {
                if (ReferenceEquals(cancellation, owner))
                {
                    cancellation = null;
                    capture.SetTrackingEnabled(false);
                }
                owner.Dispose();
            }
        }
    }

    private void RecordFailure(PlayerPositionTrackingSettings settings, Exception ex, ref DateTimeOffset lastSavedAt)
    {
        var now = DateTimeOffset.UtcNow;
        var changed = settings.LastError != ex.Message;
        if (lastLoggedError != ex.Message || now - lastErrorLoggedAt >= TimeSpan.FromSeconds(30))
        {
            AppRuntimeLog.Error("Player position tracking failed", ex);
            lastLoggedError = ex.Message;
            lastErrorLoggedAt = now;
        }
        if (!changed && now - lastSavedAt < TimeSpan.FromSeconds(1)) return;
        settings.ConsecutiveErrors++;
        settings.LastError = ex.Message;
        SaveRuntimeState(settings);
        lastSavedAt = now;
    }

    private void SaveRuntimeState(PlayerPositionTrackingSettings settings)
    {
        try { save(settings); }
        catch (Exception ex) { AppRuntimeLog.Error("Could not persist player position tracking state", ex); }
    }

    private static bool SameCoordinates(PlayerPosition first, PlayerPosition second) =>
        first.X == second.X && first.Y == second.Y && first.Z == second.Z;

    internal static bool RequiresConfirmation(PlayerPosition previous, PlayerPosition candidate)
    {
        var seconds = Math.Clamp((candidate.MeasuredAt - previous.MeasuredAt).TotalSeconds, 0, 10);
        // Allow HUD rounding and vehicle movement. Cap the allowance so a long
        // interval cannot make a single bad OCR reading look credible.
        return HorizontalDistance(previous, candidate) > 50 + 45 * seconds;
    }

    internal static PlayerPosition? ResolveConfirmation(PlayerPosition previous, PlayerPosition candidate, PlayerPosition? retry)
    {
        if (retry is null || retry.MeasuredAt <= candidate.MeasuredAt) return null;
        if (!RequiresConfirmation(previous, retry)) return retry;

        var seconds = (retry.MeasuredAt - candidate.MeasuredAt).TotalSeconds;
        // Allow movement between reads while requiring both reads to place the
        // player in the same area.
        if (seconds > 5 || HorizontalDistance(candidate, retry) > 15 + 45 * seconds) return null;
        return SameCoordinates(candidate, retry) ? candidate : retry;
    }

    private static double HorizontalDistance(PlayerPosition first, PlayerPosition second)
    {
        var dx = (double)first.X - second.X;
        var dz = (double)first.Z - second.Z;
        return Math.Sqrt(dx * dx + dz * dz);
    }

    public void Dispose() => Stop();
}
