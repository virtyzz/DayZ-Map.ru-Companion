(() => {
  if (window !== window.top || location.origin !== "https://dayz-map.ru") return;
  if (!/^\/(chernarus|deer-isle|deadfall|nasdara)\/?$/.test(location.pathname)) return;

  // The host cancels this navigation and opens its own account tab.
  // No native messaging or access to the device token is needed here.
  const accountPath = "/companion-account";
  const guestButton = "#accountWidget:not(.is-authenticated) #accountWidgetButton";
  document.addEventListener("DOMContentLoaded", () => {
    const style = document.createElement("style");
    style.textContent = `
      .login-provider-overlay [data-email-login],
      .login-provider-overlay:has([data-login-provider]) .login-email-form,
      .login-provider-overlay:has([data-login-provider]) #loginProviderDescription,
      .login-provider-overlay [data-login-provider] > *,
      ${guestButton} .account-widget__name { display: none !important; }
      .login-provider-overlay [data-login-provider] { font-size: 0 !important; }
      .login-provider-overlay [data-login-provider]::after,
      ${guestButton}::after { content: "Войти через Companion"; font-size: 13px; }
    `;
    document.head.append(style);
  }, { once: true });

  document.addEventListener("click", event => {
    const button = event.target.closest?.(`${guestButton}, [data-login-provider], [data-email-login], .account-widget__logout, .account-widget__discord-notify`);
    if (!button) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    if (button.matches(".account-widget__logout")) {
      window.open("/companion-logout", "_blank");
      return;
    }
    if (button.matches(".account-widget__discord-notify")) {
      window.open("/companion-discord-notify", "_blank");
      const manager = window.dayzMap?.profilesManager;
      if (manager?.waitForDiscordNotificationOptIn) {
        manager.discordNotificationInstallPending = true;
        manager.renderAccountWidget();
        manager.waitForDiscordNotificationOptIn();
      }
      return;
    }
    location.assign(accountPath);
  }, true);

  const mapId = { chernarus: "cherno", "deer-isle": "deerisle", deadfall: "deadfall", nasdara: "nasdara" }[location.pathname.split("/")[1]];
  let overviewMap;
  let overviewPosition;
  let overlayCamera;
  let savedView;
  let waitingForOverlay = false;

  window.DayZCompanionWheelTarget = () => {
    const manager = window.dayzMap?.profilesManager;
    const id = manager?.currentProfile;
    const profile = manager?.profilesData?.profiles?.[id];
    return { MapId: mapId, ProfileId: profile?.storage === "server" ? (profile.serverId || id) : null };
  };

  function updateOverviewPosition(centerOnce = false) {
    if (!overviewMap || waitingForOverlay) return;
    const update = overviewPosition;
    if (!update || update.MapId !== mapId || ![update.X, update.Y, update.Z].every(Number.isFinite)) {
      if (overviewMap.playerPositionMarker) overviewMap.clearPlayerPositionMarker();
      return;
    }

    const position = overviewMap.gameToLeafletCoords(update.X, update.Z);
    // The map refreshes its own indicator and the shared players on pointer
    // movement and layout changes. The embedded site skips our own cloud row.
    const { Name, Color, Type } = update.Template;
    const camera = overlayCamera ?? update;
    overviewMap.showPlayerPositionMarker(position, update.X, update.Z, update.Y, Name, Color, Type, {
      visibility: update.Visibility,
      markerSize: update.MarkerSize, serverInfo: update.Server, centerOnPlayer: centerOnce || camera.CenterOnPlayer,
      keepZoom: camera.KeepZoom, centeringZoom: camera.CenteringZoom,
      intervalSeconds: update.IntervalSeconds, measuredAt: update.MeasuredAt
    });
  }

  window.DayZCompanionOverviewPosition = (position, inGame = false, centerOnce = false) => {
    overviewPosition = position;
    // On first navigation the GPS sample can arrive before the overlay has its layout.
    waitingForOverlay = inGame && !overlayCamera;
    updateOverviewPosition(centerOnce && !inGame);
  };

  window.DayZCompanionAdjustFollowZoom = step => {
    if (!overlayCamera?.CenterOnPlayer || !overlayStyle || Math.abs(step) !== 1) return null;
    const map = overviewMap.map;
    const current = overlayCamera.KeepZoom ? map.getZoom() : overlayCamera.CenteringZoom;
    const zoom = Math.max(2, map.getMinZoom(), Math.min(12, map.getMaxZoom(), current + step));
    overlayCamera = { ...overlayCamera, KeepZoom: false, CenteringZoom: zoom };
    updateOverviewPosition();
    return zoom;
  };

  // The narrow game window switches the site to its mobile bottom sheet.
  // ResizeObserver measures its height, but misses the end of the slide back up.
  function alignOverviewTools() {
    if (overlayStyle || !window.matchMedia("(min-width: 769px)").matches) return;
    const sidebar = document.querySelector(".sidebar");
    const container = overviewMap?.map.getContainer();
    if (!sidebar || !container || !sidebar.getClientRects().length) return;
    const top = sidebar.getBoundingClientRect().top - container.getBoundingClientRect().top;
    container.style.setProperty("--map-tools-top", Math.max(0, top) + "px");
  }
  document.addEventListener("transitionend", event => {
    if (event.propertyName === "transform" && event.target.matches?.(".sidebar")) alignOverviewTools();
  });

  // Keep the live Leaflet instance, its layers and its current viewport.
  // Limit the layout override to the interval when DayZ owns the foreground.
  let overlayStyle;
  window.DayZCompanionMapOverlay = (enabled, camera = {}) => {
    const map = overviewMap?.map;
    if (!map?.getContainer) return false;
    const container = map.getContainer();
    const switching = enabled !== Boolean(overlayStyle);
    if (switching) {
      overviewMap.stopPlayerPositionPan?.();
      overviewMap.stopPlayerPositionAnimation?.();
      overviewMap.playerPositionPlayback = null;
    }
    if (enabled && !overlayStyle) {
      savedView = { center: map.getCenter(), zoom: map.getZoom() };
      container.classList.add("companion-game-map");
      overlayStyle = document.createElement("style");
      overlayStyle.textContent = `
        html, body, body :has(.companion-game-map), body .companion-game-map {
          position: fixed !important; inset: 0 !important;
          display: block !important; width: 100% !important; height: 100% !important;
          max-width: none !important; max-height: none !important;
          min-width: 0 !important; min-height: 0 !important;
          margin: 0 !important; padding: 0 !important; border: 0 !important;
          border-radius: 0 !important; overflow: hidden !important; transform: none !important;
        }
        body :has(.companion-game-map) > :not(.companion-game-map):not(:has(.companion-game-map)),
        body > :not(.companion-game-map):not(:has(.companion-game-map)),
        .companion-game-map > :not(.leaflet-pane):not(.leaflet-control-container),
        .companion-game-map .leaflet-control:not(.leaflet-control-attribution) {
          display: none !important;
        }`;
      document.head.append(overlayStyle);
    } else if (!enabled) {
      overlayStyle?.remove();
      overlayStyle = null;
      container.classList.remove("companion-game-map");
      if (switching) requestAnimationFrame(alignOverviewTools);
    }
    overlayCamera = enabled ? camera : null;
    waitingForOverlay = false;
    map.invalidateSize({ animate: false });
    if (!enabled && savedView) {
      map.setView(savedView.center, savedView.zoom, { animate: false });
      savedView = null;
    }
    if (switching) updateOverviewPosition();
    return true;
  };

  function prepareOverviewMap(attempts = 100) {
    const controller = window.dayzMap;
    const map = controller?.map;
    if (!map || !Number.isFinite(map.getZoom())) {
      if (attempts > 0) setTimeout(() => prepareOverviewMap(attempts - 1), 100);
      return;
    }
    overviewMap = controller;
    updateOverviewPosition();
  }

  document.addEventListener("DOMContentLoaded", () => prepareOverviewMap(), { once: true });
})();
