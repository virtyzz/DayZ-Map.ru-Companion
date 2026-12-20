'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../src/EditorForm.cs'), 'utf8');
new vm.Script(source.split('<script>')[1].split('</script>')[0]);
const accountSource = source.slice(source.indexOf('let accountEmail ='), source.indexOf('function renderPlayerPosition('));
const accountContext = vm.createContext({ state: { account: {} }, escapeHtml: String });
vm.runInContext(accountSource, accountContext);
const accountHtml = () => vm.runInContext('renderAccount()', accountContext);
assert.match(accountHtml(), /Получить код/);
assert.match(accountHtml(), /data-account-action="discord"/);
accountContext.state.account.emailCodeRequested = true;
assert.match(accountHtml(), /autocomplete="one-time-code"/);
accountContext.state.account.busy = 'discord';
assert.match(accountHtml(), /data-account-action="cancel"/);
accountContext.state.account = { user: { DisplayName: 'Игрок', Email: 'player@example.com' } };
assert.match(accountHtml(), /Вход выполнен/);
assert.match(accountHtml(), /data-account-action="logout"/);
assert.doesNotMatch(accountHtml(), /data-account-action="discord"/);
const renderer = source.slice(source.indexOf('function renderOverlayCamera('), source.indexOf('function renderTreasures('));
const bindings = source.slice(source.indexOf('  const positionSetting = () =>'), source.indexOf('  syncTreasureCaptureLayout();'));
const settingsDetails = (key, title, content) => `<details data-settings-disclosure="${key}"><summary>${title}</summary>${content}</details>`;
for (const center of [false, true]) for (const keepZoom of [false, true]) for (const showLabel of [false, true]) for (const labelContent of ['name', 'position', 'both']) {
    const fields = new Map();
    const messages = [];
    const context = vm.createContext({
        state: { playerPosition: { settings: { CenterOnPlayer: center, KeepZoom: keepZoom, CenteringZoom: 10, MarkerSize: 40, ShowLabel: showLabel, LabelContent: labelContent } } },
        playerPositionShapes: [{ id: 'triangle', name: 'Треугольник' }],
        renderOcrStatus: () => '', escapeHtml: value => value, settingsDetails,
        playerPositionSettingsTimer: null, clearTimeout() {}, setTimeout() {},
        post: message => messages.push(message),
        document: {
            querySelector: selector => fields.get(selector) || null,
            querySelectorAll: selectors => selectors.split(', ').map(selector => fields.get(selector)).filter(Boolean)
        }
    });
    context.keyHint = String;
    context.state.dayZ = { settings: { MapOverlay: { CenterOnPlayer: !center, KeepZoom: !keepZoom, CenteringZoom: 6 } } };
    vm.runInContext(renderer, context);
    const render = () => {
        const html = vm.runInContext('renderPlayerPosition(true)', context);
        assert.equal(/data-map-center checked/.test(html), !center);
        assert.equal(/data-map-zoom[^>]*disabled/.test(html), center || !keepZoom);
        const group = html.match(/<div class="field" data-position-centering-block>([\s\S]*?)<\/div>/)[1];
        for (const key of ['center', 'keep-zoom', 'zoom']) assert.match(group, new RegExp(`data-position-${key}\\b`));
        assert.doesNotMatch(group, /class="field"/, 'centering controls share a single field');
        fields.clear();
        for (const match of html.matchAll(/<input\b[^>]*data-position-[^>]*>/g)) {
            const text = match[0];
            const key = `[${text.match(/data-position-[\w-]+/)[0]}]`;
            fields.set(key, { checked: /\bchecked\b/.test(text), disabled: /\bdisabled\b/.test(text),
                value: text.match(/value="([^"]*)"/)?.[1] || '', events: {},
                addEventListener(name, listener) { this.events[name] = listener; } });
        }
        assert.doesNotMatch(html, /data-position-(auto-map|map|label|label-content)\b/, 'removed controls must not be rendered');
    };
    context.render = render;
    render();
    assert.equal(fields.get('[data-position-keep-zoom]').disabled, !center);
    assert.equal(fields.get('[data-position-zoom]').disabled, !center || keepZoom);
    vm.runInContext(bindings, context);
    fields.get('[data-position-center]').checked = !center;
    fields.get('[data-position-center]').events.change();
    assert.equal(messages.at(-1).settings.CenterOnPlayer, !center);
    assert.equal(messages.at(-1).settings.KeepZoom, keepZoom);
    assert.equal(messages.at(-1).settings.CenteringZoom, 10);
    assert.equal(messages.at(-1).settings.MarkerSize, 40);
    assert.equal(messages.at(-1).settings.ShowLabel, true);
    assert.equal(messages.at(-1).settings.LabelContent, 'name');
    assert.equal(fields.get('[data-position-keep-zoom]').disabled, center);
    assert.equal(fields.get('[data-position-zoom]').disabled, center || keepZoom);

}
const sharingFields = new Map([
    ['[data-position-visibility]', { value: 'profiles' }],
    ['[data-position-auto-map]', { checked: false }],
    ['[data-position-map]', { value: 'cherno' }]
]);
const selectedProfiles = [{ value: 'a', checked: true }, { value: 'b', checked: true }, { value: 'c', checked: false }];
const sharingContext = vm.createContext({
    state: { playerPosition: { settings: { MapId: 'cherno', Visibility: 'profiles', ProfileIds: ['a', 'b'] }, destination: {
        Maps: [{ Id: 'cherno', Name: 'Черноруссия' }],
        Profiles: [{ Id: 'a', MapId: 'cherno', Name: 'A' }, { Id: 'b', MapId: 'cherno', Name: 'B' }, { Id: 'hidden', MapId: 'deadfall', Name: 'Wrong map' }]
    } } },
    document: { querySelector: selector => sharingFields.get(selector), querySelectorAll: selector => selector === '[data-position-profile]' ? selectedProfiles : [] },
    playerPositionShapes: [{ id: 'triangle', name: 'Треугольник' }], escapeHtml: String, renderOcrStatus: () => '', settingsDetails
});
sharingContext.keyHint = String;
sharingContext.state.dayZ = { settings: { MapOverlay: {} } };
vm.runInContext(renderer, sharingContext);
const sharingHtml = vm.runInContext('renderPlayerPosition()', sharingContext);
assert.match(sharingHtml, /Только для меня/);
assert.match(sharingHtml, /Всем на сайте/);
assert.match(sharingHtml, /Выбранные профили/);
const settingsHtml = vm.runInContext('renderPlayerPosition(true)', sharingContext);
assert.doesNotMatch(sharingHtml, /data-position-centering-block/);
assert.doesNotMatch(settingsHtml, /data-position-visibility/);
assert.match(settingsHtml, /data-settings-disclosure="position-display"[\s\S]*data-settings-disclosure="position-diagnostics"[\s\S]*data-command="selectPlayerPositionRegion"/);
assert.match(settingsHtml, /data-settings-disclosure="position-diagnostics"[\s\S]*data-command="testPlayerPosition"/);
assert.match(sharingHtml, /data-position-profile value="a" checked/);
assert.match(sharingHtml, /data-position-profile value="b" checked/);
assert.doesNotMatch(sharingHtml, /Wrong map/);
sharingContext.state.account = {};
const signedOutHtml = vm.runInContext('renderPlayerPosition()', sharingContext);
assert.match(signedOutHtml, /data-tab="account"/);
assert.match(vm.runInContext('renderPlayerPosition(true)', sharingContext), /data-position-centering-block/);
assert.doesNotMatch(signedOutHtml, /Откройте DayZ-Map/);
vm.runInContext(bindings.slice(0, bindings.indexOf('  const savePlayerPositionSettings')), sharingContext);
const chosen = vm.runInContext('positionSetting()', sharingContext);
assert.deepEqual(Array.from(chosen.ProfileIds), ['a', 'b']);
assert.equal(chosen.Visibility, 'profiles');
assert.equal(chosen.AutoSelectMap, true);
assert.equal(chosen.ShowLabel, true);
assert.equal(chosen.LabelContent, 'name');

const markers = [];
const markerSettings = [];
const editor = fs.readFileSync(path.join(__dirname, '../assets/editor.js'), 'utf8');
const banner = { textContent: '' };
const toastClasses = new Set();
const toast = { classList: {
    add: name => toastClasses.add(name), remove: name => toastClasses.delete(name),
    toggle: (name, value) => value ? toastClasses.add(name) : toastClasses.delete(name)
} };
const ui = vm.createContext({
    state: {}, activeTab: 'overview', prefs: () => ({ Notifications: true }),
    one: selector => selector === '#failure' ? banner : toast,
    setTimeout() {}, clearTimeout() {}
});
vm.runInContext(editor.slice(editor.indexOf('let toastTimer'), editor.indexOf('const fieldHelp')), ui);
const network = error => ({ config: {}, account: { feedback: error, connectionError: error } });
const offline = network('Сервер DayZ-Map вернул ошибку (502).');
const online = network(null);
ui.observeChanges(online, offline);
assert.equal(banner.textContent, offline.account.feedback);
ui.observeChanges(offline, online);
assert.equal(banner.textContent, '');
assert.equal(toastClasses.has('show'), false);
ui.observeChanges(online, offline);
ui.activeTab = 'tasks';
ui.notice('Ошибка файла', false);
ui.observeChanges(offline, online);
assert.equal(vm.runInContext("failures.has('overview')", ui), false);
assert.equal(banner.textContent, 'Ошибка файла');
assert.equal(toastClasses.has('show'), true);
const nodes = () => ({
    classList: { add() {}, remove() {} }, append() {}, remove() {}, setAttribute() {}, after() {}, replaceChildren() {}, querySelector() { return null; }
});
const listeners = {};
const overviewWindow = {
    dayzMap: {
        map: { getContainer: nodes, getZoom: () => 7 },
        gameToLeafletCoords: (x, z) => [z, x],
        showPlayerPositionMarker(position, x, z, y, name, color, shape, options) {
            this.playerPositionMarker = { position };
            markers.push(position);
            markerSettings.push(options);
        },
        clearPlayerPositionMarker() { this.playerPositionMarker = null; markers.push(null); }
    }
};
overviewWindow.top = overviewWindow;
overviewWindow.matchMedia = () => ({ matches: true });
let sidebarTop = 448;
const sidebar = { getClientRects: () => [1], getBoundingClientRect: () => ({ top: sidebarTop }), matches: s => s === '.sidebar' };
const embeddedMap = fs.readFileSync(path.join(__dirname, '../assets/session-map-view.js'), 'utf8');
vm.runInNewContext(embeddedMap, {
    window: overviewWindow,
    location: { origin: 'https://dayz-map.ru', pathname: '/deer-isle/' },
    document: { head: nodes(), documentElement: nodes(), createElement: nodes, querySelector: () => sidebar, addEventListener(name, action) { listeners[name] = action; } },
    requestAnimationFrame: callback => callback(),
    MutationObserver: class { observe() {} disconnect() {} }
});
const sample = {
    MapId: 'deerisle', X: 4000, Y: 20, Z: 6500, Template: { Name: 'Я', Color: '#3498db', Type: 'triangle' },
    MarkerSize: 32, Visibility: 'profiles', CenterOnPlayer: true, KeepZoom: true, CenteringZoom: 12, IntervalSeconds: 0.5,
    MeasuredAt: '2026-11-29T00:00:00Z',
    Server: { Address: '192.0.2.1:2302' }
};
overviewWindow.DayZCompanionOverviewPosition(sample);
assert.equal(markers.length, 0);
listeners.DOMContentLoaded();
assert.deepEqual(markers[0], [6500, 4000]);
assert.equal(overviewWindow.dayzMap.playerPositionMarker.position, markers[0], 'hover must see the local GPS indicator');
assert.equal(markerSettings[0].visibility, 'profiles');
assert.equal(markerSettings[0].centerOnPlayer, true);
assert.equal(markerSettings[0].keepZoom, true);
assert.equal(markerSettings[0].intervalSeconds, 0.5);
assert.equal(markerSettings[0].measuredAt, sample.MeasuredAt);
assert.equal(markerSettings[0].serverInfo.Address, '192.0.2.1:2302');
overviewWindow.DayZCompanionOverviewPosition({ ...sample, KeepZoom: false });
assert.equal(markerSettings[1].keepZoom, false);
assert.equal(markerSettings[1].centeringZoom, 12);
overviewWindow.DayZCompanionOverviewPosition({ ...sample, X: 4100, CenterOnPlayer: false });
assert.deepEqual(markers.at(-1), [6500, 4100]);
assert.equal(markerSettings.at(-1).centerOnPlayer, false);
overviewWindow.DayZCompanionOverviewPosition({ ...sample, MapId: 'cherno' });
assert.equal(markers.at(-1), null);
overviewWindow.DayZCompanionOverviewPosition(sample);
overviewWindow.DayZCompanionOverviewPosition(null);
assert.equal(markers.at(-1), null);
let view = { center: [100, 200], zoom: 5 };
const map = overviewWindow.dayzMap;
const container = { ...nodes(), getBoundingClientRect: () => ({ top: 16 }), style: { setProperty(k,v) { this[k] = v; } } };
Object.assign(map.map, {
    getContainer: () => container, getMinZoom: () => 2, getMaxZoom: () => 12,
    getCenter: () => view.center, getZoom: () => view.zoom, invalidateSize() {},
    setView(center, zoom) { view = { center, zoom }; }
});
const show = map.showPlayerPositionMarker;
map.showPlayerPositionMarker = function(...args) {
    show.apply(this, args);
    const options = args.at(-1);
    if (options.centerOnPlayer) this.map.setView(args[0], options.keepZoom ? view.zoom : options.centeringZoom);
};
const stationary = { ...sample, CenterOnPlayer: false, KeepZoom: false };
overviewWindow.DayZCompanionOverviewPosition(stationary);
const overlay = { CenterOnPlayer: true, KeepZoom: false, CenteringZoom: 9 };
overviewWindow.DayZCompanionMapOverlay(true, overlay);
assert.deepEqual(view, { center: [6500, 4000], zoom: 9 });
overviewWindow.DayZCompanionOverviewPosition({ ...stationary, X: 4100 }, true);
assert.deepEqual(view, { center: [6500, 4100], zoom: 9 });
const stepZoom = overviewWindow.DayZCompanionAdjustFollowZoom;
assert.equal(stepZoom(1), 10);
assert.equal(view.zoom, 10);
assert.equal(stepZoom(-1), 9);
for(let i = 0; i < 15; i++) stepZoom(1);
assert.equal(view.zoom, 12);
overviewWindow.DayZCompanionMapOverlay(false);
assert.equal(stepZoom(-1), null);
assert.equal(container.style['--map-tools-top'], '432px');
sidebarTop = 99;
listeners.transitionend({ propertyName: 'transform', target: sidebar });
assert.equal(container.style['--map-tools-top'], '83px');
assert.deepEqual(view, { center: [100, 200], zoom: 5 });
overviewWindow.DayZCompanionMapOverlay(true, { ...overlay, KeepZoom: true });
assert.equal(stepZoom(-1), 4);
overviewWindow.DayZCompanionOverviewPosition(stationary, true);
assert.equal(view.zoom, 4);
overviewWindow.DayZCompanionMapOverlay(false);
overviewWindow.DayZCompanionOverviewPosition(sample, true);
assert.deepEqual(view, { center: [100, 200], zoom: 5 }, 'GPS before overlay setup must not move the overview');
overviewWindow.DayZCompanionMapOverlay(true, { CenterOnPlayer: false });
assert.equal(stepZoom(1), null);
overviewWindow.DayZCompanionOverviewPosition({ ...sample, X: 4200 }, true);
assert.deepEqual(view, { center: [100, 200], zoom: 5 });
overviewWindow.DayZCompanionMapOverlay(false);
assert.deepEqual(view, { center: [6500, 4200], zoom: 5 });
console.log('PASS player-position UI: dependencies, privacy modes, multi-profile, map filtering and JavaScript syntax');
