using System.Reflection;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;
using CrosshairMarker;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class EditorRenderingTests
{
    public static void MaximizedWindowFitsWorkingArea()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            const string profileVariable = "WEBVIEW2_USER_DATA_FOLDER";
            var previousProfile = Environment.GetEnvironmentVariable(profileVariable);
            var folder = Path.Combine(Path.GetTempPath(), "companion-maximize-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable(profileVariable, Path.Combine(folder, "browser"));
            try
            {
                var store = new TreasureCaptureStore(folder);
                using var capture = new PlayerPositionCaptureService();
                using var form = new EditorForm(new AppConfig(), new UpdateService(), new DayZCompanionSettings(),
                    new DayZCompanionStatus("Fixture", null, null, false, null, [], "", false, "", []),
                    new BattlePassSettings(), new BattlePassSnapshot(), store, new TreasureCaptureService(store),
                    new TreasureMapBridge(), new PlayerPositionMapBridge(), capture, "general");
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        var web = form.Controls.OfType<WebView2>().Single();
                        while (web.CoreWebView2 is not { } core
                               || await core.ExecuteScriptAsync("document.querySelector('.integrated-frame #editor')?.dataset.page") != "\"general\"")
                            await Task.Delay(100, timeout.Token);

                        foreach (var (page, selector) in new[] { ("performance-settings", "#overlay img"), ("profiles", "[data-profile-select] img") })
                        {
                            await web.CoreWebView2.ExecuteScriptAsync($"window.DayZMapCompanion.openTab('{page}')");
                            while (await web.CoreWebView2.ExecuteScriptAsync($"document.querySelector('{selector}')?.naturalWidth > 0") != "true")
                                await Task.Delay(50, timeout.Token);
                        }
                        foreach (var screen in Screen.AllScreens)
                        {
                            var work = screen.WorkingArea;
                            form.Bounds = new Rectangle(work.Location, new Size(Math.Min(1280, work.Width), Math.Min(800, work.Height)));
                            var restoredBounds = form.Bounds;
                            form.WindowState = FormWindowState.Maximized;
                            var client = form.RectangleToScreen(form.ClientRectangle);
                            if (form.Bounds != work || client != work)
                                throw new InvalidOperationException($"{screen.DeviceName}: window {form.Bounds}, client {client}, expected working area {work}.");
                            form.WindowState = FormWindowState.Normal;
                            if (form.Bounds != restoredBounds)
                                throw new InvalidOperationException($"Restored window bounds changed: {restoredBounds} → {form.Bounds}.");
                            Console.WriteLine($"  {screen.DeviceName}: maximized within {work}, restored to {restoredBounds}");
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            finally { Environment.SetEnvironmentVariable(profileVariable, previousProfile); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) throw new Exception("Editor maximization fixture timed out");
        if (failure is not null) throw new Exception("Editor maximization failed: " + failure.Message, failure);
    }

    private static async Task CheckMapSessionAsync(Form form, CoreWebView2Environment environment)
    {
        var owner = new CompanionSession("fake", new("first", "Player", null));
        var profile = EditorForm.MapProfileName(owner);
        if (profile == EditorForm.MapProfileName(null) ||
            profile == EditorForm.MapProfileName(owner with { User = new("second", "Player", null) }))
            throw new Exception("Map profiles must be isolated by account.");
        using var map = new WebView2 { Visible = false };
        form.Controls.Add(map);
        _ = map.Handle;
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.ProfileName = profile;
        await map.EnsureCoreWebView2Async(environment, options);
        var core = map.CoreWebView2;
        EditorForm.InstallMapCookies(core.CookieManager, new("fixture", "csrf"));
        const string url = "https://dayz-map.ru/chernarus/";
        var cookies = await core.CookieManager.GetCookiesAsync(url);
        if (!cookies.Any(c => c.Name == "dayz_profiles_session" && c.IsSecure && c.IsHttpOnly))
            throw new Exception("Missing private map cookie.");
        using var script = typeof(EditorForm).Assembly.GetManifestResourceStream("DayZMapCompanion.SessionMapView")!;
        using var reader = new StreamReader(script);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(await reader.ReadToEndAsync());
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            const string page = """
                <div class="container"><header>Bar</header><aside class="sidebar" style="position:fixed;top:99px">Panel</aside>
                  <div class="map-container"><div id="map"><div class="leaflet-pane">Tiles</div></div></div>
                </div>
                <script>window.dayzMap = { map: { getZoom: () => 4, getCenter: () => [1,2], setView() {}, invalidateSize() {},
                  getContainer: () => document.querySelector("#map") } };</script>
                <div id="accountWidget"><button id="accountWidgetButton">Sign in</button>
                <button class="account-widget__logout">Sign out</button>
                <button class="account-widget__discord-notify">Discord</button>
                <button class="account-widget__email-link">Link email</button>
                <button class="account-widget__email-notify">Notify</button></div>
                <div class="login-provider-overlay"><button data-login-provider>Login</button><button data-email-login>Email</button></div>
                <div class="login-provider-overlay"><form class="login-email-form"><input name="email"></form></div>
                """;
            e.Response = environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page)),
                200, "OK", "Content-Type: text/html; charset=utf-8");
        };
        var loaded = new TaskCompletionSource<bool>();
        var redirected = new TaskCompletionSource<bool>();
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri == url) return;
            e.Cancel = true;
            redirected.TrySetResult(e.Uri == "https://dayz-map.ru/companion-account");
        };
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.Navigate(url);
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)) || await core.ExecuteScriptAsync("""
            document.cookie === 'dayz_profiles_csrf=csrf' &&
            [...document.querySelectorAll('#accountWidget button,.login-email-form')].every(b => b.getClientRects().length > 0) &&
            getComputedStyle(document.querySelector('[data-email-login]')).display === 'none'
            """) != "true") throw new Exception("Embedded map cookie or account controls failed.");
        if (await core.ExecuteScriptAsync("""
            (() => {
              const manager = window.dayzMap.profilesManager = { currentProfile: "alias", profilesData: { profiles: {
                alias: {storage:"server",serverId:"cloud"}, second: {storage:"server"}, local: {storage:"local"}
              }}};
              const read = window.DayZCompanionWheelTarget;
              if (read().MapId !== "cherno" || read().ProfileId !== "cloud") return false;
              manager.currentProfile = "second";
              if (read().ProfileId !== "second") return false;
              manager.currentProfile = "local";
              return read().ProfileId === null;
            })()
            """) != "true") throw new Exception("Wheel did not follow the current cloud profile");
        using (var overlay = new MapOverlayForm { Opacity = 0.5 })
        {
            overlay.Controls.Add(map);
            map.Bounds = overlay.ClientRectangle;
            map.Visible = true;
            overlay.Show();
            if (await core.ExecuteScriptAsync("""
                window.DayZCompanionMapOverlay(true) &&
                ["header","aside"].every(s => !document.querySelector(s).getClientRects().length) &&
                document.querySelector(".leaflet-pane").getClientRects().length > 0 &&
                document.querySelector("#map").clientWidth === innerWidth &&
                document.querySelector("#map").clientHeight === innerHeight
                """) != "true") throw new Exception("Map overlay panels or viewport");
            map.Visible = false;
            form.Controls.Add(map);
            map.Width = 1100;
            map.Visible = true;
            if (await core.ExecuteScriptAsync("""
                window.DayZCompanionMapOverlay(false) &&
                ["header","aside"].every(s => document.querySelector(s).getClientRects().length)
                """) != "true") throw new Exception("Map controls did not return");
            if (await core.ExecuteScriptAsync("""
                (() => {
                    const container = document.querySelector("#map");
                    container.style.setProperty("--map-tools-top", "432px");
                    const sidebar = document.querySelector(".sidebar");
                    sidebar.dispatchEvent(new TransitionEvent("transitionend", { bubbles:true, propertyName:"transform" }));
                    return parseFloat(container.style.getPropertyValue("--map-tools-top")) ===
                        Math.max(0, sidebar.getBoundingClientRect().top - container.getBoundingClientRect().top);
                })()
                """) != "true") throw new Exception("Map tools stuck at the mobile sidebar offset");
        }
        if (EditorForm.DiscordNotificationUrl("123") != "https://discord.com/oauth2/authorize?client_id=123&integration_type=1&scope=applications.commands" ||
            EditorForm.DiscordNotificationUrl("123&scope=other") != null)
            throw new Exception("Invalid Discord notification URL");
        var opened = new List<string>();
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated) opened.Add(e.Uri);
        };
        foreach (var action in new[] { "discord-notify", "logout" })
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            {
                expression = $"document.querySelector('.account-widget__{action}').click()", userGesture = true
            }));
        if (!opened.SequenceEqual(new[] { "https://dayz-map.ru/companion-discord-notify", "https://dayz-map.ru/companion-logout" }))
            throw new Exception("Unexpected map account actions: " + string.Join(", ", opened));
        await core.ExecuteScriptAsync("document.getElementById('accountWidgetButton').click()");
        if (!await redirected.Task.WaitAsync(TimeSpan.FromSeconds(5))) throw new Exception("Unexpected sign-in URL.");
    }

    public static void AllTabsRender()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var form = new Form { Text = "Companion editor rendering fixture", Width = 1200, Height = 900 };
            using var web = new WebView2 { Dock = DockStyle.Fill };
            form.Controls.Add(web);
            form.Shown += async (_, _) =>
            {
                try
                {
                    var data = Path.Combine(Path.GetTempPath(), "companion-editor-test-" + Guid.NewGuid().ToString("N"));
                    var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
                    await web.EnsureCoreWebView2Async(environment);
                    await CheckMapSessionAsync(form, environment);
                    if ((await web.CoreWebView2.CookieManager.GetCookiesAsync("https://dayz-map.ru/")).Count != 0)
                        throw new Exception("Map cookies leaked to the editor.");
                    var loaded = new TaskCompletionSource<bool>();
                    web.CoreWebView2.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                    var html = (string)typeof(EditorForm).GetMethod("GetEditorHtml", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!;
                    web.CoreWebView2.NavigateToString(html.Replace("<body>", "<body class=\"integrated-frame\">"));
                    if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20))) throw new Exception("Editor navigation failed");
                    var jsonOptions = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
                    var config = new AppConfig(); config.Normalize();
                    config.CurrentProfile.CrosshairShape = CrosshairShape.Arcs;
                    config.CurrentProfile.DotShape = DotShape.Diamond;
                    var settings = new DayZCompanionSettings(); settings.Normalize();
                    var battlePassSettings = new BattlePassSettings { SharedPageCount = 3 };
                    battlePassSettings.WeeklyScan.PageCount = 4;
                    battlePassSettings.SeasonalScan.Pages[1] = new() { UseSection = false };
                    battlePassSettings.SeasonalScan.Pages[2] = new() { UseSection = false };
                    battlePassSettings.Normalize();
                    battlePassSettings.OwnPageLayout(new(BattlePassSection.Seasonal, 1))!.Tasks!.RemoveAt(4);
                    battlePassSettings.OwnPageLayout(new(BattlePassSection.Seasonal, 2))!.Tasks!.RemoveRange(2, 3);
                    var destination = new TreasureDestinationSession(new string('a', 32), DateTimeOffset.UtcNow.AddMinutes(5),
                        [new("cherno", "Chernarus", 15360, 15360)], [new("cherno", "profile", "Fixture profile", true, "", "default", "#3498db")]);
                    const string testPreview = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
                    var coordinateSaved = new TaskCompletionSource<(string? Id, int X, int Z)>();
                    var copyRequests = new List<(string? Action, string? Name, int X, int Z)>();
                    var copyRequestsReceived = new TaskCompletionSource<bool>();
                    web.CoreWebView2.WebMessageReceived += (_, args) =>
                    {
                        using var message = JsonDocument.Parse(args.WebMessageAsJson);
                        var root = message.RootElement;
                        if (root.GetProperty("type").GetString() == "treasure" && root.GetProperty("action").GetString() == "edit")
                            coordinateSaved.TrySetResult((root.GetProperty("id").GetString(), root.GetProperty("x").GetInt32(), root.GetProperty("z").GetInt32()));
                        if (root.GetProperty("type").GetString() == "copySessionMarker")
                        {
                            var marker = root.GetProperty("marker");
                            copyRequests.Add((root.GetProperty("action").GetString(), marker.GetProperty("Name").GetString(),
                                marker.GetProperty("X").GetInt32(), marker.GetProperty("Z").GetInt32()));
                            if (copyRequests.Count == 2) copyRequestsReceived.TrySetResult(true);
                        }
                    };
                    foreach (var connected in new[] { false, true })
                    {
                        settings.PlayerPositionTracking.MapId = connected ? "cherno" : "";
                        var payload = new
                        {
                            config, version = "0.11.1", defaults = CrosshairProfile.Default(), wheelDefaults = RadialSettings.Defaults(), openTab = connected ? "player-position" : null,
                            dayZ = new { settings, status = new DayZCompanionStatus("Fixture", null, null, false, null, [], "", false, "", []) },
                            performance = new PerformanceSnapshot(), performanceDefaults = new PerformanceSettings(),
                            battlePass = new { settings = battlePassSettings, snapshot = new BattlePassSnapshot(), manualTasks = Array.Empty<object>() },
                            treasures = new { captures = connected ? new[]
                            {
                                new { Id = "first", X = 1100, Z = 2200, Status = "Recognized", CapturedAt = DateTimeOffset.UtcNow, RawText = "Первый снимок", preview = testPreview },
                                new { Id = "second", X = 3150, Z = 4700, Status = "Recognized", CapturedAt = DateTimeOffset.UtcNow, RawText = "Второй снимок", preview = testPreview }
                            } : [], destination = connected ? destination : null },
                            playerPosition = new { settings = settings.PlayerPositionTracking, destination = connected ? destination : null },
                            monitors = new[] { new { DeviceName = "fixture", DisplayName = "Fixture monitor", Primary = true, Bounds = new { Width=1920, Height=1080 } } },
                            preview = ""
                        };
                        var script = "(() => { try { window.DayZMapCompanion.receiveState(" + JsonSerializer.Serialize(payload, jsonOptions) + ");" + """
                            if (document.getElementById("editor").dataset.page !== (state.openTab || "overview"))
                                throw new Error("Incorrect initial editor tab");
                            if (document.querySelector("#nav-toggle").getAttribute("aria-expanded") === "false")
                                document.querySelector("#nav-toggle").click();
                            expandedSettings.clear();
                            const navTabs = navigation.flatMap(item => item.tab ? [item.tab[0]] : item.tabs.map(tab => tab[0]));
                            if(navTabs.includes("image") || navigation.find(item=>item.id==="application").tabs.length!==4)
                                throw new Error("Redundant settings navigation");
                            const tabs = Object.keys(pageNames);
                            window.DayZMapCompanion.openTab("image");
                            if(activeTab!=="crosshair" || !document.querySelector('[data-settings-disclosure="crosshair-image"][open] #drop'))
                                throw new Error("Image deep link lost");
                            for(const [tab,piece] of Object.entries({crosshair:"aim",wheel:"wheel",performance:"fps",tasks:"tasks"})){
                                window.DayZMapCompanion.openTab(tab);
                                if(!document.querySelector('.section-tools [data-ui="arrange:'+piece+'"] svg'))
                                    throw new Error("Missing layout action on "+tab);
                            }
                            for(const [main,settings] of sectionLinks){
                                window.DayZMapCompanion.openTab(main);
                                document.querySelector('.section-tools [data-tab="'+settings+'"]').click();
                                if(activeTab!==settings||document.querySelector('#nav [aria-current]')?.dataset.tab!==main)
                                    throw new Error("Settings lost parent "+settings);
                                document.querySelector('.section-tools [data-tab="'+main+'"]').click();
                                if(activeTab!==main)throw new Error("Settings back failed "+main);
                            }
                            const result = [];
                            const search = document.querySelector('.footnote [data-ui="search"]');
                            if (!search.querySelector("span").getBoundingClientRect().width) throw new Error("Missing expanded search label");
                            document.querySelector("#nav-toggle").click();
                            if (!search.querySelector("svg").getBoundingClientRect().width || search.getBoundingClientRect().bottom > innerHeight)
                                throw new Error("Missing collapsed menu search icon");
                            search.click();
                            const input = document.querySelector("dialog input");
                            input.value = 'прозрачность точки';
                            input.dispatchEvent(new Event('input'));
                            document.querySelector("dialog section button").click();
                            if (activeTab !== "crosshair" || !document.querySelector('[data-settings-disclosure="crosshair-dot"]').open)
                                throw new Error("Search did not reveal the slider");
                            document.querySelector("#nav-toggle").click();
                            if (prefs().SidebarCollapsed !== false) throw new Error("Expanded sidebar preference missing");
                            const oldLength = profile().Length;
                            updateProfile(p=>p.Length=57);
                            actions.undo();
                            if (profile().Length!==oldLength) throw new Error("Undo failed");
                            actions.redo();
                            if (profile().Length!==57) throw new Error("Redo failed");
                            actions.undo();
                            expandedSettings.clear();
                            for (const tab of tabs) {
                                window.DayZMapCompanion.openTab(tab);
                                const editor = document.getElementById('editor');
                                const heading = editor.querySelector('h1, h2')?.textContent;
                                if (!heading || editor.dataset.page !== tab) throw new Error('Empty editor tab: ' + tab);
                                if (editor.querySelector('[data-command="installOcr"], [data-command="refreshOcr"]'))
                                    throw new Error('Bundled OCR displayed manual setup controls on ' + tab);
                                result.push({ tab, heading });
                            }
                            window.DayZMapCompanion.openTab('treasures');
                            document.querySelector('[data-keys="treasures"]').click();
                            if (activeTab !== 'hotkeys' || !document.querySelector('[data-settings-disclosure="keys-treasures"]').open
                                || document.querySelectorAll('[data-hotkey]').length !== 16
                                || document.querySelector('[data-hotkey="MapZoomIn"]')?.textContent !== 'Num +'
                                || document.querySelector('[data-hotkey="MapZoomOut"]')?.textContent !== 'Num −'
                                || document.querySelector('[data-hotkey="ToggleCompanionFocus"]')?.textContent !== 'Ctrl+Alt+Space'
                                || !document.querySelector('[data-hotkey="ToggleMapOverlay"]')
                                || !document.querySelector('[data-hotkey="Wheel"]'))
                                throw new Error('Hotkey navigation or action inventory failed');
                            document.querySelector('[data-hotkey="Wheel"]').click();
                            document.dispatchEvent(new KeyboardEvent('keydown',{key:'ч',code:'KeyX',shiftKey:true}));
                            if(displayHotkey(state.config.Wheel.Binding)!=="Shift+X")throw new Error("Wheel chord");
                            document.querySelector('[data-hotkey-default="Wheel"]').click();
                            const capture = () => document.querySelector('[data-hotkey="CaptureTreasure"]');
                            capture().click();
                            document.dispatchEvent(new KeyboardEvent('keydown', { key: state.config.Wheel.Binding.Key }));
                            if (!capture().closest('.key-row').querySelector('.hotkey-warning'))
                                throw new Error('Wheel conflict missing');
                            document.querySelector('[data-hotkey-clear="CaptureTreasure"]').click();
                            if (state.config.Hotkeys.CaptureTreasure.Enabled) throw new Error('Hotkey clear failed');
                            document.querySelector('[data-hotkey-default="CaptureTreasure"]').click();
                            if (capture().textContent !== 'Ctrl+Alt+F7') throw new Error('Hotkey reset failed');
                            document.querySelector('.section-tools [data-tab="treasures"]').click();
                            if (activeTab !== 'treasures') throw new Error('Hotkey return failed');
                            window.DayZMapCompanion.openTab('dayz');
                            const markerGroup = document.querySelector('#nav [data-tab="dayz"]').closest('.nav-group');
                            markerGroup.querySelector('[data-tab="wheel"]').click();
                            if (document.querySelector('[data-wheel-slot]') || !document.querySelector('.wheel-grid [data-wheel-reset]') ||
                                Array.from(document.querySelector('[data-wheel-mode]').options, o => o.value).join(',') !== 'mouse,scroll,keys')
                                throw new Error('Missing wheel controls');
                            if (document.querySelectorAll('[data-slice]').length !== 8) throw new Error('Missing interactive dial');
                            for (const slice of document.querySelectorAll('[data-slice]')) {
                                const current = document.querySelector('[data-slice="'+slice.dataset.slice+'"]');
                                current.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
                                const border = document.querySelector('.dial .sector-border');
                                const selected = document.querySelector('.dial .selected');
                                if (selected.dataset.slice !== slice.dataset.slice || selected.getAttribute("d") !== border.getAttribute("d")
                                    || getComputedStyle(selected).outlineStyle !== 'none' || getComputedStyle(border).pointerEvents !== 'none'
                                    || !(document.querySelector('[data-slice="7"]').compareDocumentPosition(border) & Node.DOCUMENT_POSITION_FOLLOWING))
                                    throw new Error("Invalid wheel highlight for sector "+slice.dataset.slice);
                            }
                            document.querySelector('[data-slice="3"]').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
                            const typeField = document.querySelector('#wheel-type');
                            typeField.click();
                            const menu = document.getElementById("wheel-labels");
                            const r = menu.getBoundingClientRect(), field = typeField.getBoundingClientRect();
                            if (!r.width || Math.abs(r.left-field.left)>1 || Math.abs(r.width-field.width)>1)
                                throw new Error("Sector menu alignment");
                            const option = menu.querySelector('[data-type="triangle"]');
                            if (menu.querySelectorAll("use").length !== menu.children.length ||
                                option.querySelector("use").getAttribute("href") !== "#triangle" ||
                                [...menu.querySelectorAll("use")].some(use=>!document.getElementById(use.getAttribute("href").slice(1))))
                                throw new Error("Missing wheel icons");
                            option.querySelector("svg").dispatchEvent(new MouseEvent("click",{bubbles:true}));
                            if (!menu.hidden || state.config.Wheel.Types[3] !== "triangle" || state.config.Wheel.Labels[3] !== "Сбор")
                                throw new Error("Type selection changed label");
                            const slot = document.querySelector('#wheel-name');
                            slot.value = 'Новая база';
                            slot.dispatchEvent(new Event('change'));
                            if (state.config.Wheel.Labels[3] !== slot.value || state.config.Wheel.Types[3] !== "triangle")
                                throw new Error('Wheel editor failed');
                            const changeWheel = (query, value) => {
                                const control = document.querySelector(query);
                                control.value = value;
                                control.dispatchEvent(new Event('change'));
                            };
                            changeWheel('#wheel-color','#3355ff');
                            const picker = document.querySelector('#wheel-type');
                            picker.value = 'Вода';
                            picker.dispatchEvent(new Event('input'));
                            document.querySelector('#wheel-labels [data-type="water"]').click();
                            if (state.config.Wheel.Types[3] !== "water" || state.config.Wheel.Labels[3] !== "Новая база" ||
                                document.querySelectorAll('.dial-icon')[3].getAttribute('href') !== '#water')
                                throw new Error('Incorrect wheel symbol after type change');
                            if(state.config.Wheel.Colors[3] !== '#3355ff'||document.querySelectorAll('.dial-icon').length!==8)
                                throw new Error('Wheel color');
                            changeWheel('[data-wheel-mode]', 'keys');
                            if (state.treasures.destination) {
                                changeWheel('[data-wheel-profile]', 'profile');
                                changeWheel('[data-wheel-target]', 'overview');
                                if (!state.config.Wheel.UseOverviewProfile || document.querySelector('[data-wheel-profile]'))
                                    throw new Error('Overview wheel mode failed');
                                changeWheel('[data-wheel-target]', 'maps');
                                if (state.config.Wheel.UseOverviewProfile || document.querySelector('[data-wheel-profile]').value !== 'profile')
                                    throw new Error('Wheel profile selection not restored');
                                if (state.config.Wheel.Profiles[state.treasures.destination.SessionId + ':cherno'] !== 'profile')
                                    throw new Error('Wheel destination lost');
                            }
                            document.querySelector('[data-slice="2"]').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
                            changeWheel('#wheel-name', 'Вода');
                            if (state.config.Wheel.Labels[2] !== 'Вода') throw new Error('Sector edit lost');
                            document.querySelector('[data-wheel-reset]').click();
                            if (state.config.Wheel.Mode !== 'keys' || state.config.Wheel.Labels.join() !== state.wheelDefaults.join() ||
                                state.config.Wheel.Types[3] !== "flag" || state.config.Wheel.Colors[3] !== null)
                                throw new Error('Wheel reset failed');
                            document.querySelector('[data-ui="undo"] svg').dispatchEvent(new MouseEvent("click",{bubbles:true}));
                            if (state.config.Wheel.Labels[2] !== 'Вода' || state.config.Wheel.Types[3] !== "water" ||
                                state.config.Wheel.Colors[3] !== '#3355ff') throw new Error('Wheel undo failed');
                            document.querySelector('[data-ui="redo"]').click();
                            if (state.config.Wheel.Labels.join() !== state.wheelDefaults.join()) throw new Error('Wheel redo failed');
                            window.DayZMapCompanion.openTab('task-settings');
                            if (document.querySelector('[data-bp-check="OverlayEditingEnabled"],[data-bp-number="Width"],[data-bp-number="Height"],[data-command="resetBattlePassOverlayBounds"]')
                                || !document.querySelector('[data-settings-disclosure="tasks-scan-layout"] #zones') || !document.querySelector('#bpPreview')?.style.width)
                                throw new Error('Task layout should use the shared editor');
                            const accentPicker = () => document.getElementById('bp-accent');
                            const accentHex = () => document.getElementById('bp-hex');
                            accentPicker().value = '#bd72ff';
                            accentPicker().dispatchEvent(new Event('input'));
                            if (accentHex().value !== '#BD72FF') throw new Error('Accent preview failed');
                            accentPicker().dispatchEvent(new Event('change'));
                            if (state.battlePass.settings.AccentColor !== '#BD72FF') throw new Error('Palette change lost');
                            accentHex().value = 'badhex';
                            if (accentHex().validity.valid) throw new Error('Invalid accent accepted');
                            accentHex().value = '42bb70';
                            accentHex().dispatchEvent(new Event('change'));
                            if (accentPicker().value !== '#42bb70' || state.battlePass.settings.AccentColor !== '#42BB70')
                                throw new Error('HEX input did not update the palette');
                            document.querySelector('[data-bp-classic-accent]').click();
                            if (accentPicker().value !== '#ffa500' || accentHex().value !== '#FFA500' ||
                                state.battlePass.settings.AccentColor !== '#FFA500')
                                throw new Error('Classic orange accent not restored');
                            document.querySelector('[data-bp-reset-accent]').click();
                            if (accentHex().value !== '#00E2ED') throw new Error('Default accent not restored');
                            const battlePassPageCount = section => {
                                window.DayZMapCompanion.openTab('tasks');
                                const count = document.querySelector(`[data-bp-scan-row="${section}"] select`)?.options.length ?? 1;
                                window.DayZMapCompanion.openTab('task-settings');
                                return count;
                            };
                            if (battlePassPageCount('Daily') !== 3 || battlePassPageCount('Weekly') !== 4 || battlePassPageCount('Seasonal') !== 3)
                                throw new Error('Configured page counts did not reach the scan controls');
                            const seasonalMode = document.querySelector('[data-bp-sharing="SeasonalScan"]');
                            seasonalMode.value = 'own';
                            seasonalMode.dispatchEvent(new Event('change'));
                            const seasonalCount = document.querySelector('[data-bp-page-count="SeasonalScan.PageCount"]');
                            seasonalCount.value = '2';
                            seasonalCount.dispatchEvent(new Event('change'));
                            if (battlePassPageCount('Seasonal') !== 2 || battlePassPageCount('Daily') !== 3
                                || !document.querySelector('[data-command="calibrateBattlePassZones:Seasonal"]'))
                                throw new Error('Separate seasonal settings were not independent');
                            const seasonalPagePanel = () => document.querySelector('[data-bp-page-settings="Seasonal"]');
                            let seasonalPage = seasonalPagePanel().querySelector('[data-bp-settings-page]');
                            seasonalPage.value = '1';
                            seasonalPage.dispatchEvent(new Event('change'));
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 4') ||
                                !seasonalPagePanel().querySelector('[data-command="calibrateBattlePassZones:Seasonal:1"]'))
                                throw new Error('The first seasonal page did not offer its four-task layout');
                            seasonalPage = seasonalPagePanel().querySelector('[data-bp-settings-page]');
                            seasonalPage.value = '2';
                            seasonalPage.dispatchEvent(new Event('change'));
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 2') ||
                                !seasonalPagePanel().querySelector('[data-command="calibrateBattlePassZones:Seasonal:2"]'))
                                throw new Error('The second seasonal page did not offer its two-task layout');
                            const originalConfirm = window.confirm;
                            window.confirm = () => false;
                            let blocked = seasonalPagePanel().querySelector('[data-bp-page-sharing]');
                            blocked.value = 'section';
                            blocked.dispatchEvent(new Event('change'));
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 2'))
                                throw new Error('Cancel did not preserve the page override');
                            window.confirm = () => true;
                            let pageMode = seasonalPagePanel().querySelector('[data-bp-page-sharing]');
                            pageMode.value = 'section';
                            pageMode.dispatchEvent(new Event('change'));
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 5') ||
                                seasonalPagePanel().querySelector('[data-command]'))
                                throw new Error('The second seasonal page did not inherit the tab layout');
                            pageMode = seasonalPagePanel().querySelector('[data-bp-page-sharing]');
                            pageMode.value = 'own';
                            pageMode.dispatchEvent(new Event('change'));
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 2'))
                                throw new Error('Switching back lost the separate page layout');
                            document.querySelector('[data-bp-share-all]').click();
                            window.confirm = originalConfirm;
                            if (battlePassPageCount('Daily') !== 3 || battlePassPageCount('Weekly') !== 3 || battlePassPageCount('Seasonal') !== 3)
                                throw new Error('Shared settings were not applied to all three tabs');
                            if (!seasonalPagePanel().textContent.includes('Заданий на странице · 5'))
                                throw new Error('Applying shared settings left a page override active');
                            window.DayZMapCompanion.openTab('account');
                            if (!document.querySelector('form[data-account-email] input[type="email"]')
                                || !document.querySelector('[data-account-action="discord"]'))
                                throw new Error('Both sign-in methods must be available on the account tab');
                            window.DayZMapCompanion.openTab('overview');
                            if (!document.querySelector('.session-bar [data-ui="arrange:map"]'))
                                throw new Error('Overview layout button missing');
                            if (!document.querySelector('[data-map-overlay]')) throw new Error('Missing map toggle');
                            document.querySelector('.session-bar [data-ui="mapSettings"] svg').dispatchEvent(new MouseEvent("click",{bubbles:true}));
                            if (activeTab !== "general" || !document.querySelector('[data-map-settings].flash [data-map-overlay]'))
                                throw new Error('Map settings shortcut did not reveal the correct block');
                            if (document.querySelector('[data-map-opacity]')?.value !== '50' ||
                                !document.querySelector('[data-ui="arrange:map"]')) throw new Error('Missing map settings');
                            window.DayZMapCompanion.openTab('overview');
                            const map = document.querySelector('[data-session-map]');
                            if (map?.dataset.map !== 'cherno' || map.getBoundingClientRect().width < 250)
                                throw new Error('The overview did not reserve space for the embedded map');
                            if (document.querySelector('#services,#health,#saved,.outdated,.session .pill')
                                || /ожидани|запустите|загрузка карты|после подключения/i.test(document.querySelector(".session").innerText))
                                throw new Error("Overview should show values without state summaries");
                            const visibility = document.querySelector('.session-visibility');
                            if (!visibility.lastElementChild.matches('svg.icon') || visibility.lastElementChild.textContent.trim())
                                throw new Error('The position visibility chevron must be an icon');
                            window.DayZMapCompanion.receivePerformance({ Server: '127.0.0.1:2302', ServerName: 'Fixture server', MapName: 'Deer Isle', Fps: 72, Ping: 58 });
                            if (map.dataset.map !== 'deerisle' || document.querySelector('[data-session-server]').textContent !== 'Fixture server'
                                || document.querySelector('[data-performance-value="Fps"]').textContent !== '72'
                                || document.querySelector('[data-performance-value="Ping"]').parentElement.textContent.trim() !== 'Пинг 58 мс')
                                throw new Error('Live session data did not update the overview');
                            const fileStatus = state.dayZ.status;
                            state.dayZ.status = { ...fileStatus, FileWritable: true, PrivateMarkersPath: "PrivateMarkers.json" };
                            if (document.querySelector('[data-command="exportSessionMarkers"], [data-command="importSessionMarkers"], [data-session-markers]'))
                                throw new Error("Overview should leave file actions to marker sync");
                            {
                                const tab = "dayz";
                                window.DayZMapCompanion.openTab(tab);
                                const exportButton = document.querySelector('[data-command="exportSessionMarkers"]');
                                const importButton = document.querySelector('[data-command="importSessionMarkers"]');
                                window.DayZMapCompanion.receivePerformance({ Server: "127.0.0.1:2302" }, "Выйдите с сервера DayZ.");
                                if (exportButton.disabled || !importButton.disabled)
                                    throw new Error('Incorrect marker actions on a connected server in ' + tab);
                                window.DayZMapCompanion.receivePerformance({ Server: "" }, null);
                                if (exportButton.disabled || importButton.disabled)
                                    throw new Error('Offline marker actions should be enabled in ' + tab);
                            }
                            state.dayZ.status = fileStatus;
                            window.DayZMapCompanion.openTab('overview');
                            document.querySelector('[data-tab="performance"]').click();
                            if (activeTab !== 'performance' || document.querySelector('[data-performance-port-mode]'))
                                throw new Error('Overview did not open monitoring');
                            for (const key of ['Fps', 'Ping', 'Server', 'Adapter', 'Query'])
                                if (!document.querySelector(`[data-performance-value="${key}"]`)) throw new Error('Missing metric ' + key);
                            for (const key of ['Enabled', 'ShowOverlay'])
                                if (!document.querySelector(`[data-performance-check="${key}"]`)) throw new Error('Missing switch ' + key);
                            document.querySelector('.section-tools [data-tab="performance-settings"]').click();
                            if (activeTab !== 'performance-settings' || document.querySelector('[data-performance-check="ShowOverlay"]'))
                                throw new Error('Monitoring settings navigation failed');
                            if (document.querySelector('[data-settings-disclosure="performance-overlay"]') || document.querySelector('[data-settings-disclosure="overlay-metrics"]').open
                                || document.querySelector('[data-settings-disclosure="performance-connection"]').open)
                                throw new Error('Advanced performance settings should start collapsed');
                            if (document.querySelector('[data-performance-check="EditingEnabled"],[data-settings-disclosure="overlay-placement"]')
                                || !document.querySelector('[data-command="fitPerformanceOverlay"]') || !document.querySelector('[data-settings-disclosure="overlay-style"] [data-threshold-controls]'))
                                throw new Error('Monitoring layout should use the shared editor');
                            const thresholds=()=>document.querySelector('[data-performance-check="ColorByThresholds"]');
                            for(let toggle=0;toggle<2;toggle++){
                                thresholds().click();
                                if(document.querySelector('[data-threshold-controls]').hidden===thresholds().checked ||
                                   document.querySelector('#thresholds').hidden===thresholds().checked)
                                    throw new Error('Threshold visibility failed');
                            }
                            const placement = {Left:75,Top:45,Width:403,Height:76,MonitorDeviceName:"fixture"};
                            Object.assign(state.dayZ.settings.Performance,placement);
                            document.querySelector('[data-performance-reset]').click();
                            if (Object.entries(placement).some(([k,v])=>state.dayZ.settings.Performance[k]!==v))
                                throw new Error('Resetting monitoring style changed layout');
                            const connectionSettings = document.querySelector('[data-settings-disclosure="performance-connection"]');
                            connectionSettings.open = true;
                            connectionSettings.dispatchEvent(new Event('toggle'));
                            const portMode = document.querySelector('[data-performance-port-mode]');
                            if (portMode.value !== 'auto' || !document.querySelector('[data-performance-port-form]').hidden)
                                throw new Error('Automatic query port should hide the manual port field');
                            portMode.value = 'manual';
                            portMode.dispatchEvent(new Event('change'));
                            document.querySelector('[data-performance-port]').value = '27016';
                            document.querySelector('[data-performance-port-form]').requestSubmit();
                            if (state.dayZ.settings.Performance.QueryPort !== 27016 || document.querySelector('[data-performance-port-form]').hidden)
                                throw new Error('Manual query port was not saved');
                            if (!document.querySelector('[data-settings-disclosure="performance-connection"]').open)
                                throw new Error('Saving the query port collapsed its settings');
                            const manualPortMode = document.querySelector('[data-performance-port-mode]');
                            manualPortMode.value = 'auto';
                            manualPortMode.dispatchEvent(new Event('change'));
                            if (state.dayZ.settings.Performance.QueryPort !== 0 || !document.querySelector('[data-performance-port-form]').hidden)
                                throw new Error('Automatic query port was not restored');
                            document.querySelector('.section-tools [data-tab="performance"]').click();
                            if (activeTab !== 'performance') throw new Error('Monitoring return failed');
                            window.DayZMapCompanion.openTab('crosshair');
                            if (document.querySelector('[data-select="CrosshairShape"]').value !== '6'
                                || document.querySelector('[data-select="DotShape"]').value !== '2')
                                throw new Error('Saved shape names do not match their settings controls');
                            for (const tab of ['monitor','task-settings','performance-settings']) {
                                window.DayZMapCompanion.openTab(tab);
                                if (document.querySelector('[data-general-check="ShowOnlyInGame"], [data-bp-check="ShowOnlyInGame"], [data-performance-check="ShowOnlyInGame"]'))
                                    throw new Error('Duplicate DayZ visibility setting: ' + tab);
                            }
                            for (const [tab, selector, readValue] of [
                                ['crosshair', '[data-general-check="ShowOnlyInGame"]', () => state.config.ShowOnlyInGame],
                                ['tasks', '[data-bp-check="ShowOnlyInGame"]', () => state.battlePass.settings.ShowOnlyInGame],
                                ['performance', '[data-performance-check="ShowOnlyInGame"]', () => state.dayZ.settings.Performance.ShowOnlyInGame]
                            ]) {
                                window.DayZMapCompanion.openTab(tab);
                                const checkbox = document.querySelector(selector);
                                if (checkbox?.closest('label')?.textContent.trim() !== 'Показывать только в DayZ')
                                    throw new Error('Missing DayZ visibility setting: ' + tab);
                                if (!checkbox.closest('label').previousElementSibling?.querySelector('[data-crosshair-overlay],[data-performance-check="ShowOverlay"],[data-bp-check="OverlayVisible"]'))
                                    throw new Error('DayZ control must follow its overlay switch: ' + tab);
                                const expected = !checkbox.checked;
                                checkbox.click();
                                if (readValue() !== expected || document.querySelector(selector).checked !== expected)
                                    throw new Error('DayZ visibility setting did not update: ' + tab);
                            }
                            window.DayZMapCompanion.openTab('position-settings');
                            if (document.querySelector('[data-settings-disclosure="position-display"]').open
                                || document.querySelector('[data-settings-disclosure="position-diagnostics"]').open
                                || !document.querySelector('[data-settings-disclosure="position-diagnostics"] [data-command="selectPlayerPositionRegion"]'))
                                throw new Error('GPS controls outside advanced settings');
                            if (document.querySelector('[data-position-map], [data-position-auto-map], [data-position-label], [data-position-label-content]'))
                                throw new Error('Removed position settings are still present');
                            window.DayZMapCompanion.openTab('player-position');
                            state.openTab = null;
                            const lastPosition = document.querySelector('[data-player-position-last]');
                            if (document.querySelector('#health,#saved') || document.querySelectorAll('[data-age]').length !== 1)
                                throw new Error("Redundant tracking status");
                            const lastTracking = { ...state.playerPosition.settings, LastX: 4150, LastY: 12, LastZ: 6110 };
                            window.DayZMapCompanion.receiveState({ ...state, dayZ: {
                                ...state.dayZ, settings: { ...state.dayZ.settings, PlayerPositionTracking: lastTracking }
                            }, playerPosition: { ...state.playerPosition, settings: lastTracking } });
                            if (document.querySelector('[data-player-position-last]') !== lastPosition || lastPosition.textContent !== 'X 4150 · Y 12 · Z 6110')
                                throw new Error('Live position should update without rebuilding the position form');
                            if (state.playerPosition.destination) {
                                const visibility = document.querySelector('[data-position-visibility]');
                                visibility.value = 'public';
                                visibility.dispatchEvent(new Event('change'));
                                document.querySelector('dialog[open] [data-cancel]').click();
                                if (state.playerPosition.settings.Visibility !== 'private' || visibility.value !== 'private')
                                    throw new Error('Cancel enabled public sharing');
                                visibility.value = 'profiles';
                                visibility.dispatchEvent(new Event('change'));
                                const nick = document.querySelector('dialog[open] [data-nickname]');
                                if (!nick || nick.value || state.playerPosition.settings.Visibility !== 'private')
                                    throw new Error('Nickname must start empty and sharing must wait');
                                const saveNick = nick.closest('dialog').querySelector('[data-save]');
                                nick.value = 'user@mail.ru';
                                nick.dispatchEvent(new Event('input'));
                                if (!saveNick.disabled) throw new Error('Email accepted as nickname');
                                nick.value = ' [DZ] Иван ';
                                nick.dispatchEvent(new Event('input'));
                                saveNick.click();
                                if (state.playerPosition.settings.MarkerName !== '[DZ] Иван') throw new Error('Nickname was not saved');
                                const checkbox = document.querySelector('[data-position-profile][value="profile"]');
                                if (!checkbox) throw new Error('The loaded map profile was not displayed');
                                const box = checkbox.getBoundingClientRect();
                                const label = checkbox.nextElementSibling.getBoundingClientRect();
                                if (label.left <= box.right || Math.abs(label.top + label.height / 2 - box.top - box.height / 2) > 1)
                                    throw new Error('The loaded profile name is not aligned with its checkbox');
                            }
                            window.DayZMapCompanion.openTab('position-settings');
                            const nickname = document.querySelector('span[data-position-name]');
                            if (!nickname || nickname.tabIndex >= 0 || nickname.textContent !== state.playerPosition.settings.MarkerName ||
                                document.querySelector('#pin b').textContent !== nickname.textContent)
                                throw new Error('Nickname label or preview is incorrect');
                            nickname.closest('details').open = true;
                            const editNick = nickname.nextElementSibling;
                            if (!editNick.matches('[data-edit-nickname]') ||
                                Math.abs(nickname.getBoundingClientRect().top + nickname.offsetHeight/2 -
                                    editNick.getBoundingClientRect().top - editNick.offsetHeight/2) > 2)
                                throw new Error('Nickname and edit button must share a row');
                            editNick.click();
                            if (!document.querySelector('dialog[open] [data-nickname]'))
                                throw new Error('Nickname editor did not open');
                            document.querySelector('dialog[open] [data-cancel]').click();
                            return { ok: true, tabs: result };
                            } catch (error) { return { ok: false, error: error.stack || String(error) }; } })()
                            """;
                        var result = await web.CoreWebView2.ExecuteScriptAsync(script);
                        using var report = JsonDocument.Parse(result);
                        if (!report.RootElement.GetProperty("ok").GetBoolean()) throw new Exception(result);
                        var tabs = report.RootElement.GetProperty("tabs").GetArrayLength();
                        if (tabs != 20) throw new Exception($"Expected 20 tabs, rendered {tabs}");
                        Console.WriteLine($"  Rendered {tabs} editor tabs, map connected: {connected}");
                    }
                    await web.CoreWebView2.ExecuteScriptAsync("window.DayZMapCompanion.openTab('wheel')");
                    // Regenerate the native alpha strip from the map SVG when the sprite changes.
                    if (Environment.GetEnvironmentVariable("COMPANION_BUILD_ICONS") == "1")
                    {
                        await web.CoreWebView2.ExecuteScriptAsync("""
                            (async()=>{
                                const canvas=document.createElement("canvas");
                                canvas.width=64*treasureMarkerTypes.length;canvas.height=64;
                                const ctx=canvas.getContext("2d");
                                for(const [i,m] of treasureMarkerTypes.entries()){
                                    const svg=`<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 24 24" fill="none" stroke="white" color="white" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${document.getElementById(m.id).innerHTML}</svg>`;
                                    const img=new Image();
                                    img.src="data:image/svg+xml;charset=utf-8,"+encodeURIComponent(svg);
                                    await img.decode();ctx.drawImage(img,i*64,0);
                                }
                                window.iconPng=canvas.toDataURL().split(",")[1];
                            })();
                            """);
                        for (var n=0;n<100 && await web.CoreWebView2.ExecuteScriptAsync("!!window.iconPng")!="true";n++) await Task.Delay(30);
                        var png = await web.CoreWebView2.ExecuteScriptAsync("window.iconPng");
                        File.WriteAllBytes("assets/wheel-icons.png", Convert.FromBase64String(JsonSerializer.Deserialize<string>(png)!));
                    }
                    var point = await web.CoreWebView2.ExecuteScriptAsync("""
                        (() => {
                            const top = document.querySelector('[data-slice="0"]');
                            top.scrollIntoView({block:'center'});
                            const r = top.getBoundingClientRect();
                            return {x:r.left+r.width/2,y:r.top+r.height/2};
                        })()
                        """);
                    using var coords = JsonDocument.Parse(point);
                    Task DispatchMouse(string type) => web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        JsonSerializer.Serialize(new { type, x=coords.RootElement.GetProperty("x"), y=coords.RootElement.GetProperty("y"),
                            button="left", buttons=type=="mousePressed" ? 1 : 0, clickCount=1 }));
                    await DispatchMouse("mousePressed");
                    var held = await web.CoreWebView2.ExecuteScriptAsync("""
                        (() => {
                            const top = document.querySelector('[data-slice="0"]');
                            return top.matches(':active') && getComputedStyle(top).outlineStyle === 'none';
                        })()
                        """);
                    await DispatchMouse("mouseReleased");
                    if (held != "true" || await web.CoreWebView2.ExecuteScriptAsync("sector") != "0")
                        throw new Exception("Mouse press outline or sector selection failed");
                    var layoutOk = await web.CoreWebView2.ExecuteScriptAsync("""
                        (()=>{
                          window.DayZMapCompanion.openTab('general');
                          document.querySelector('[data-ui="layout"]').click();
                          const modal=document.querySelector('.hud-layout');
                          if(!modal.open||modal.querySelectorAll('[data-piece]').length!==5)return false;
                          const board=modal.querySelector(".hud-board");
                          board.dispatchEvent(new KeyboardEvent("keydown",{key:"ArrowRight",bubbles:true}));
                          if(modal.querySelector('[data-prop=x]').value!=="1")return false;
                          modal.querySelector('[data-show=wheel]').click();
                          if(!modal.querySelector('[data-piece=wheel]').hidden)return false;
                          for(const id of ["aim","wheel","map","fps","tasks"]){
                            modal.querySelector('[data-part="'+id+'"]').click();
                            const input=modal.querySelector('[data-prop=x]');
                            input.value=75;input.dispatchEvent(new Event('change',{bubbles:true}));
                          }
                          modal.querySelector('[data-apply]').click();
                          return state.config.AimOffsetX===75&&state.config.Wheel.OffsetX===75&&
                            state.dayZ.settings.MapOverlay.Left===75&&state.dayZ.settings.Performance.Left===75&&state.battlePass.settings.Left===75;
                        })()
                        """);
                    if(layoutOk!="true") throw new Exception("Unified overlay layout failed");
                    await web.CoreWebView2.ExecuteScriptAsync("actions.layout()");
                    await Task.Delay(100);
                    async Task DragLayout(string selector, double dx, double dy)
                    {
                        var rect = await web.CoreWebView2.ExecuteScriptAsync($"document.querySelector('{selector}').getBoundingClientRect().toJSON()");
                        using var data = JsonDocument.Parse(rect);
                        var box = data.RootElement;
                        var x = box.GetProperty("left").GetDouble() + box.GetProperty("width").GetDouble()/2;
                        var y = box.GetProperty("top").GetDouble() + box.GetProperty("height").GetDouble()/2;
                        Task Mouse(string type) => web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                            JsonSerializer.Serialize(new {type,x,y,button="left",buttons=type=="mouseReleased"?0:1,clickCount=1}));
                        await Mouse("mousePressed");
                        x+=dx; y+=dy;
                        await Mouse("mouseMoved");
                        await Mouse("mouseReleased");
                    }
                    await DragLayout("[data-piece=tasks]",80,15);
                    await DragLayout("[data-piece=tasks] i",30,20);
                    var dragged = await web.CoreWebView2.ExecuteScriptAsync("""
                        (()=>{
                            const modal=document.querySelector(".hud-layout[open]");
                            const moved=Number(modal.querySelector("[data-prop=x]").value)>120 &&
                              Number(modal.querySelector("[data-prop=w]").value)>state.battlePass.settings.Width;
                            modal.querySelector("[data-cancel]").click();
                            return moved && state.battlePass.settings.Left===75;
                        })()
                        """);
                    if(dragged!="true") throw new Exception("Overlay drag, resize or cancellation failed");
                    await web.CoreWebView2.ExecuteScriptAsync("""
                        actions.layout();
                        document.querySelector('.hud-layout[open] [data-part=tasks]').click();
                        for (const [k,v] of [['x',1920-state.battlePass.settings.Width],['y',0]]){
                            const control=document.querySelector('.hud-layout[open] [data-prop='+k+']');
                            control.value=v;control.dispatchEvent(new Event('change',{bubbles:true}));
                        }
                        """);
                    await Task.Delay(100);
                    await DragLayout(".hud-layout[open] [data-piece=tasks] [data-edge=se]",55,25);
                    var anchored=await web.CoreWebView2.ExecuteScriptAsync("""
                        (()=>{
                          const modal=document.querySelector('.hud-layout[open]');
                          const input=k=>Number(modal.querySelector('[data-prop='+k+']').value);
                          const before=state.battlePass.settings;
                          const ok=input('x')===1920-before.Width && input('w')===before.Width && input('h')>before.Height;
                          modal.querySelector('[data-cancel]').click();
                          return ok;
                        })()
                        """);
                    if(anchored!="true") throw new Exception("Preview resized leftwards from right edge");
                    var profilesFit = await web.CoreWebView2.ExecuteScriptAsync("""
                        (() => {
                            window.originalSession = [state.account, state.treasures.destination];
                            state.account = {user:{DisplayName:"Survivor"}};
                            state.treasures.destination = {
                                Maps:[{Id:1,Name:"Chernarus"},{Id:2,Name:"Deer Isle"},{Id:3,Name:"Nasdara"}],
                                Profiles:[{MapId:1,Name:"НГ",Writable:true},{MapId:1,Name:"Метки YourWorld PVE"},
                                    {MapId:1,Name:"ДлинноеНазвание".repeat(5),Writable:true},{MapId:2,Name:"Тайники"}]
                            };
                            window.DayZMapCompanion.openTab("account");
                            const form=document.querySelector("#new-cloud");
                            if(!form.hidden)return false;
                            document.querySelector(".cloud-add").click();
                            if(form.hidden)return false;
                            document.querySelector(".cloud-add").click();
                            const rows = [...document.querySelectorAll(".cloud-profile")];
                            return rows.length===4 && rows.every(row=>row.scrollWidth<=row.clientWidth &&
                                Math.abs(row.lastElementChild.getBoundingClientRect().right-row.getBoundingClientRect().right)<1 &&
                                row.lastElementChild.getBoundingClientRect().left>row.firstElementChild.getBoundingClientRect().right);
                        })()
                        """);
                    if (profilesFit != "true") throw new Exception("Profile access layout failed");
                    await web.CoreWebView2.ExecuteScriptAsync("window.mockSession=[state.account,state.treasures.destination]; [state.account,state.treasures.destination]=window.originalSession");
                    if (Environment.GetEnvironmentVariable("COMPANION_UI_PREVIEW") is { } output)
                    {
                        Directory.CreateDirectory(output);
                        using (var wheel = WheelRenderer.Render(440, config.Wheel, 1, false,
                            destination: new("owner", "cherno", "Черноруссия", "squad", "Основной отряд")))
                        using (var aim = CrosshairRenderer.RenderBitmap(new System.Drawing.Size(160,160), config.CurrentProfile))
                        using (var fps = PerformanceOverlayRenderer.Render(new System.Drawing.Size(265,42), settings.Performance, new PerformanceSnapshot(Fps:124,Ping:42)))
                        {
                            static string Png(System.Drawing.Bitmap image)
                            {
                                using var buffer = new MemoryStream();
                                image.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
                                return "data:image/png;base64,"+Convert.ToBase64String(buffer.ToArray());
                            }
                            wheel.Save(Path.Combine(output,"game-wheel.png"), System.Drawing.Imaging.ImageFormat.Png);
                            using var layoutWheel = WheelRenderer.Render(440,config.Wheel,-1,false,layout:true);
                            await web.CoreWebView2.ExecuteScriptAsync("window.DayZMapCompanion.openTab('general');actions.layout();showLayoutPreview("+
                                JsonSerializer.Serialize(new {wheel=Png(layoutWheel),aim=Png(aim),fps=Png(fps)})+");");
                            await Task.Delay(150);
                            using var picture = File.Create(Path.Combine(output, "layout.png"));
                            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,picture);
                            await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.hud-layout').close()");
                        }
                        foreach (var page in new[] { "overview", "wheel", "performance", "crosshair", "tasks", "treasures", "player-position", "general", "hotkeys", "wheel-menu", "position-settings", "marker-settings", "task-settings", "performance-settings", "account", "diagnostics" })
                        {
                            if (page == "account")
                                await web.CoreWebView2.ExecuteScriptAsync("[state.account,state.treasures.destination]=window.mockSession");
                            await web.CoreWebView2.ExecuteScriptAsync(page == "wheel-menu"
                                ? "window.DayZMapCompanion.openTab('wheel'); document.querySelector('#wheel-type').click()"
                                : $"window.DayZMapCompanion.openTab('{page}')");
                            if (page == "task-settings" || page == "position-settings")
                                await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('#editor details').open=true");
                            if (page == "performance-settings")
                            {
                                using var metricsPreview = PerformanceOverlayRenderer.Render(new System.Drawing.Size(265,42),settings.Performance,new PerformanceSnapshot(Fps:124,Ping:42));
                                using var png = new MemoryStream();
                                metricsPreview.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                                await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-settings-disclosure=performance-connection]').open=false;showOverlay('data:image/png;base64,"+Convert.ToBase64String(png.ToArray())+"')");
                            }
                            await Task.Delay(130);
                            using var screenshot = File.Create(Path.Combine(output, page + ".png"));
                            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, screenshot);
                        }
                    }
                    await web.CoreWebView2.ExecuteScriptAsync("[state.account,state.treasures.destination]=window.originalSession");
                    form.ClientSize = new System.Drawing.Size(1060, 900);
                    await Task.Delay(100);
                    var treasureResult = await web.CoreWebView2.ExecuteScriptAsync("""
                        (() => {
                            window.DayZMapCompanion.openTab("treasures");
                            const x = document.querySelector('[data-treasure-x="first"]');
                            x.value = '1250';
                            x.dispatchEvent(new Event('input'));
                            const selectSecond = () => document.querySelector('[data-treasure-select="second"]');
                            selectSecond().click();
                            document.querySelector('[data-treasure-select="first"]').click();
                            const draftRestored = document.querySelector('[data-treasure-x="first"]').value === "1250";
                            selectSecond().click();
                            const toggle = selectSecond();
                            const detail = document.getElementById("treasure-capture-detail");
                            const preview = detail.querySelector(".treasure-preview");
                            const inline = toggle.nextElementSibling?.contains(detail) && !x.isConnected;
                            toggle.click();
                            const collapsed = detail.hidden && toggle.getAttribute("aria-expanded") === "false";
                            toggle.click();
                            return draftRestored && inline && collapsed && !detail.hidden
                                && document.querySelectorAll('[data-treasure-select][aria-expanded="true"]').length === 1
                                && !!document.querySelector('[data-treasure-x="second"]')
                                && !document.querySelector('[data-treasure-x="first"]')
                                && !!(detail.querySelector(".treasure-coordinates").compareDocumentPosition(preview) & Node.DOCUMENT_POSITION_FOLLOWING);
                        })()
                        """);
                    if (treasureResult != "true" || await coordinateSaved.Task.WaitAsync(TimeSpan.FromSeconds(3)) != ("first", 1250, 2200))
                        throw new Exception("Switching captures lost the edited coordinates or the selected preview.");
                    foreach (var (width, height) in new[] { (1060, 700), (1586, 900), (1920, 1032), (2500, 900), (1060, 900) })
                    {
                        form.ClientSize = new System.Drawing.Size(width, height);
                        // Wait for WebView2 to apply both the native resize and the media query.
                        for (var attempt = 0; attempt < 30; attempt++)
                        {
                            await Task.Delay(60);
                            if (await web.CoreWebView2.ExecuteScriptAsync($"Math.abs(window.innerWidth * devicePixelRatio - {width}) <= 1 && !!document.querySelector(innerWidth > 1160 ? '.treasure-capture-side #treasure-capture-detail' : '.treasure-inline #treasure-capture-detail')") == "true") break;
                        }
                        var captureLayout = await web.CoreWebView2.ExecuteScriptAsync("""
                            (() => {
                                const wide = window.innerWidth > 1160;
                                const host = document.querySelector(wide ? ".treasure-capture-side" : ".treasure-inline");
                                const capture = document.querySelector('[data-treasure-select="second"]');
                                return (!!host?.querySelector('[data-treasure-x="second"]')
                                    && capture?.getAttribute(wide ? "aria-pressed" : "aria-expanded") === "true") ||
                                    {width:innerWidth, editorWidth:one("#editor").clientWidth, side:getComputedStyle(one(".treasure-workspace")).getPropertyValue("--treasure-side"), tab:activeTab,id:selectedTreasureId,wide,layout:document.querySelector("#treasure-capture-detail")?.parentNode.className,pressed:capture?.getAttribute("aria-pressed")};
                            })()
                            """);
                        if (captureLayout != "true") throw new Exception($"Capture selection or placement at {width}px: {captureLayout}");
                        var layoutResult = await web.CoreWebView2.ExecuteScriptAsync("""
                            (() => {
                                window.DayZMapCompanion.openTab("overview");
                                const get = selector => document.querySelector(selector).getBoundingClientRect();
                                const fileStatus = state.dayZ.status;
                                const server = "127.0.0.1:2302";
                                state.dayZ.status = { ...fileStatus, FileWritable: true, PrivateMarkersPath: "PrivateMarkers.json",
                                    MarkerServer: server, SessionMarkers: Array.from({ length: 80 }, (_, i) => ({ Name: "Метка " + i, X: i, Z: i * 2 })) };
                                window.DayZMapCompanion.receivePerformance({ Server: server, MapName: "Chernarus", Fps: 72, Ping: 58 }, "Выйдите с сервера DayZ.");
                                const toggle = document.querySelector("#nav-toggle");
                                if (toggle.getAttribute("aria-expanded") === "true") toggle.click();
                                const editor = get("#editor"), bar = get(".session-bar");
                                const map = get(".session-map"), footer = get(".session-footer");
                                const rail = get(".sidebar");
                                const labeled = [...document.querySelectorAll("#nav button")].every(b => b.title && b.getAttribute("aria-label") === b.title);
                                const fits = editor.top >= get(".window-caption").bottom && bar.bottom <= map.top
                                    && map.bottom <= footer.top && footer.bottom <= editor.bottom + 1
                                    && map.height > editor.height * .65 && map.width > editor.width - 24;
                                toggle.click();
                                const expanded = get(".sidebar").width > rail.width && get(".session-map").width < map.width;
                                toggle.click();
                                const restored = get(".session-map").width === map.width;
                                const popup = document.querySelector("#nav-flyout");
                                const trigger = document.querySelector('[data-nav-group="markers"]');
                                trigger.click();
                                const group = popup.querySelector('[data-tab="dayz"]');
                                const rect = get("#nav-flyout");
                                const accessible = popup.matches(":popover-open") && rect.left >= rail.right
                                    && rect.bottom <= innerHeight && get(".sidebar").width === rail.width
                                    && get(".session-map").width === map.width && JSON.parse(lastMapPlacement).flyout?.width > 0
                                    && document.activeElement === group;
                                group?.click();
                                if (popup.matches(":popover-open") || JSON.parse(lastMapPlacement).flyout)
                                    throw new Error("Navigation popup did not close on selection");
                                const settings = document.querySelector('[data-nav-group="application"]');
                                settings.click();
                                if (get("#nav-flyout").bottom > innerHeight || popup.querySelectorAll("button").length !== 4)
                                    throw new Error("Settings popup does not fit");
                                document.dispatchEvent(new KeyboardEvent("keydown", {key:"Escape"}));
                                if (popup.matches(":popover-open") || document.activeElement !== settings)
                                    throw new Error("Escape did not restore navigation focus");
                                settings.click();
                                settings.click();
                                if (popup.matches(":popover-open")) throw new Error("Repeated click did not close popup");
                                const compact = activeTab === "dayz" && get(".sidebar").width === rail.width
                                    && !document.querySelector(".nav-children") && document.querySelector('[data-nav-group="markers"].current') !== null;
                                document.querySelector('#nav [data-tab="performance"]').click();
                                const staysCompact = activeTab === "performance" && get(".sidebar").width === rail.width;
                                toggle.click();
                                document.querySelector('#nav [data-tab="overview"]').click();
                                const staysExpanded = get(".sidebar").width > rail.width;
                                toggle.click();
                                const ok = fits && labeled && expanded && restored && accessible && compact && staysCompact
                                    && staysExpanded && rail.width <= 56 && get(".sidebar").width === rail.width;
                                window.DayZMapCompanion.receivePerformance({ Server: "" }, null);
                                state.dayZ.status = fileStatus;
                                return { ok, fits, labeled, expanded, restored, accessible, compact, staysCompact, staysExpanded, rail, map, editor };
                            })()
                            """);
                        using var report = JsonDocument.Parse(layoutResult);
                        if (!report.RootElement.GetProperty("ok").GetBoolean())
                            throw new Exception($"Overview layout at {width}×{height}px: {layoutResult}");
                        var workspaces = await web.CoreWebView2.ExecuteScriptAsync("""
                            (() => {
                                const rect = selector => document.querySelector(selector).getBoundingClientRect();
                                const split = (main, side) => side.left >= main.right && Math.abs(side.top - main.top) < 2;
                                const stacked = (main, side) => side.top >= main.bottom && Math.abs(side.left - main.left) < 25;
                                const arranged = [];
                                const wide = window.innerWidth > 1160;
                                state.update = { CurrentVersion: "1", LatestVersion: "2", IsUpdateAvailable: true, ReleaseNotes: "## Test release" };
                                for (const tab of ["tasks", "dayz"]) {
                                    window.DayZMapCompanion.openTab(tab);
                                    const main = rect(".settings-workspace > :first-child"), side = rect(".settings-side");
                                    if ((wide ? split : stacked)(main, side)) arranged.push(tab);
                                }
                                window.DayZMapCompanion.openTab("updates");
                                const status = rect(".update-status"), notes = rect(".update-notes-slot");
                                const actions = rect('[data-command="installUpdate"]');
                                if (status.bottom <= actions.top && actions.bottom <= notes.top
                                    && Math.abs(notes.left - actions.left) < 2
                                    && !document.querySelector(".settings-workspace")) arranged.push("updates");
                                window.DayZMapCompanion.openTab("crosshair");
                                const main = rect("#editor"), side = rect(".preview-wrap");
                                if ((wide ? (a, b) => b.left >= a.right : stacked)(main, side)) arranged.push("crosshair");
                                window.DayZMapCompanion.openTab("hotkeys");
                                const compact = document.querySelector(".compact-settings").getBoundingClientRect().width <= 820.1
                                    && getComputedStyle(document.querySelector(".preview-wrap")).display === "none";
                                window.DayZMapCompanion.openTab("treasures");
                                if (!wide || split(rect(".treasure-workspace > :first-child"), rect(".treasure-capture-side"))) arranged.push("treasures");
                                return { ok: arranged.length === 5 && compact, arranged };
                            })()
                            """);
                        using var workspaceReport = JsonDocument.Parse(workspaces);
                        if (!workspaceReport.RootElement.GetProperty("ok").GetBoolean())
                            throw new Exception($"Workspace layout at {width}px: {workspaces}");
                    }
                    var markerMenuResult = await web.CoreWebView2.ExecuteScriptAsync("""
                        (() => {
                            const server = "127.0.0.1:2302";
                            state.dayZ.status = { ...state.dayZ.status, MarkerServer: server,
                                SessionMarkers: [{ Name: "Проверка", X: 1450, Z: 2400 }] };
                            window.DayZMapCompanion.receivePerformance({ Server: server, MapName: "Chernarus" });
                            const menu = document.getElementById("session-marker-popover");
                            const opened = () => menu.matches(":popover-open");
                            for (const [tab, action] of [["dayz", "coordinates"], ["dayz", "name"]]) {
                                window.DayZMapCompanion.openTab(tab);
                                const trigger = document.querySelector("[data-session-marker-menu]");
                                trigger.click();
                                if (!opened() || document.activeElement !== menu.firstElementChild)
                                    return { tab, step: "open", opened: opened(), focus: document.activeElement.outerHTML.slice(0, 100) };
                                document.querySelector("#editor h2").click();
                                if (opened()) return { tab, step: "outside" };
                                trigger.click();
                                document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape" }));
                                if (opened() || document.activeElement !== trigger) return { tab, step: "escape" };
                                trigger.click();
                                trigger.click();
                                if (opened()) return { tab, step: "toggle" };
                                trigger.click();
                                window.dispatchEvent(new Event("blur"));
                                if (opened()) return { tab, step: "blur" };
                                trigger.click();
                                menu.querySelector(`[data-copy-session-marker="${action}"]`).click();
                                if (opened() || trigger.getAttribute("aria-expanded") !== "false") return { tab, step: "copy" };
                            }
                            return true;
                        })()
                        """);
                    if (markerMenuResult != "true") throw new Exception($"Marker menu interaction failed: {markerMenuResult}");
                    await copyRequestsReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    if (!copyRequests.SequenceEqual(new (string?, string?, int, int)[] { ("coordinates", "Проверка", 1450, 2400), ("name", "Проверка", 1450, 2400) }))
                        throw new Exception("The marker menu sent the wrong copy requests.");
                    await web.CoreWebView2.ExecuteScriptAsync("window.DayZMapCompanion.openTab('overview');");
                    var proof = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "editor-rendering-preview.png"));
                    using var stream = File.Create(proof);
                    await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
                }
                catch (Exception ex) { failure = ex; }
                finally { form.Close(); }
            };
            Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(55))) throw new Exception("Editor rendering fixture timed out");
        if (failure is not null) throw new Exception("Editor rendering failed: " + failure.Message, failure);
    }
}
