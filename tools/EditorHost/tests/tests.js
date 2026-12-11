// The campaign editor's tests (the globe page, mod/editor). run.html loads this; it opens the real page in the frame on copies of shipped
// campaigns it makes itself (POST /api/copy, folders test_*), drives it the way a person does (the page's own buttons, fields and mouse
// events) and the way its tools do (the model's commands, the panels' functions), and an agent's way (the bridge, through /api/do), and
// measures what comes out. Results: window.testResults { passed, failed, skipped, groups, results: [{ group, scene, name, pass, message }],
// failures, measured, folders, finished }, and the panel on the right. ?only=<group>[,<group>...] runs those groups (names in GROUPS).
//
// Run: start the developers' host (dotnet run --project tools/EditorHost -c Release, or bin\Release\net10.0\EditorHost.exe --port 8773;
// it serves this folder under /tests/), open http://localhost:8773/tests/run.html in a browser and wait for PASS or FAIL (about two
// minutes). No other editor page should be open on the same host while the bridge group runs: commands go to whichever page polls.
// Each run copies Hold the Gap and East Asia 1985 into tools/CampaignEditor/drafts/test_<scene>_<run> (git-ignored) and, at the end, deletes
// the copies it made (POST /api/delete, which only the developers' host answers); the panel says how many. ?keep=1 leaves them, to look at.
// The 'new' group makes a campaign of its own a scene through the page's New campaign window (test_new_<run>_small, _dateline), deleted
// the same way.
//
// A failing test is a defect of the page, unless the test is wrong: the page is not bent to the tests, nor the tests to the page.
// What the page must never do again (the editor has no features the mod doesn't have, such as land depots):
// derive land depots or land supply; the 'gone' group holds that.

const HOLD_THE_GAP = 'atlantic_1972_hold_the_gap', PACIFIC = 'east_asia_1985';
const ON_LINE_KM = 0.1;            // A track passes this close to each station on it: "exactly".
const CENTRE_KM = 6;               // Away from stations a track runs this close to the hex centres.
const VISITS_HEX_KM = 15;          // A track stays this close to the centre of every hex of its chain.
const ON_CENTRE_KM = 0.01;         // A waypoint or a land unit stands on its hex's centre.
const REDRAW_MS = 33, BRUSH_MOVE_MS = 33, STROKE_END_MS = 250;
const GROUPS = ['gone', 'load', 'rules', 'bases', 'forces', 'fleets', 'land', 'rail', 'front', 'notes', 'quicksave', 'editfile', 'undo', 'bridge', 'dateline', 'speed', 'texts', 'sea', 'save',
    'sectors', 'straits', 'crossings', 'supply', 'patrols', 'opening', 'campaign', 'setup', 'new', 'p1', 'p2a', 'tables', 'places', 'traffic', 'shapes', 'fronts'];

const only = (new URLSearchParams(location.search).get('only') || '').split(',').filter(Boolean);
const runId = Date.now().toString(36);
const R = { passed: 0, failed: 0, skipped: 0, groups: {}, results: [], failures: [], measured: {}, folders: [], finished: false };
window.testResults = R;
let F = null, M = null, scene = '', group = '', currentTest = '', baseline = '', baselineRegions = '', loads = 0;
let sceneFrom = '', sceneShort = '';     // (the shipped campaign the scene's copy came from, and its short name: a group may copy it again)
let sceneCopy = '';                      // (the scene's own copy, which a group that opens another campaign comes back to)
let keepShown = false;                   // (the bridge group: a page opened again stays shown, so that it polls the host)

// ---- Reporting ----
const panel = id => document.getElementById(id);
function line(cls, head, text) {
    const div = document.createElement('div');
    div.className = 'r ' + cls;
    const b = document.createElement('b');
    b.textContent = head;
    div.append(b);
    if (text) { const d = document.createElement('div'); d.textContent = text.slice(0, 1200); div.append(d); }
    panel('testList').append(div);
}
function progress() {
    panel('testCounts').textContent = `${R.passed} passed, ${R.failed} failed, ${R.skipped} skipped.\n${scene} · ${group} · ${currentTest}`;
}
function record(pass, name, message) {
    const g = R.groups[group] || (R.groups[group] = { passed: 0, failed: 0, skipped: 0 });
    const full = `${scene ? scene + ' · ' : ''}${group}: ${name}`;
    if (pass === null) { R.skipped++; g.skipped++; } else if (pass) { R.passed++; g.passed++; } else { R.failed++; g.failed++; R.failures.push(`${full} -- ${message || ''}`); }
    R.results.push({ group, scene, name, pass, message: message || '' });
    if (pass === false) line('fail', full, message);
    else if (pass === null) line('skip', `${full} (skipped)`, message);
    progress();
    return !!pass;
}
const ok = (cond, name, detail) => record(!!cond, name, cond ? '' : detail === undefined ? '' : typeof detail === 'string' ? detail : JSON.stringify(detail));
const skip = (name, why) => record(null, name, why);

function firstDifference(a, b, path = '') {
    if (JSON.stringify(a) === JSON.stringify(b)) return null;
    if (a && b && typeof a === 'object' && typeof b === 'object') {
        const ka = Object.keys(a), kb = Object.keys(b);
        if (!Array.isArray(a) && ka.join() !== kb.join() && ka.length === kb.length && ka.every(k => kb.includes(k))) return `${path}: the same keys in another order (${ka.slice(0, 8)} against ${kb.slice(0, 8)})`;
        for (const k of new Set([...ka, ...kb])) { const d = firstDifference(a[k], b[k], `${path}/${k}`); if (d) return d; }
    }
    return `${path || '/'}: ${String(JSON.stringify(a)).slice(0, 200)} against ${String(JSON.stringify(b)).slice(0, 200)}`;
}
// Exactly the same text: values, key order and all.
const sameText = (a, b, name) => ok(a === b, name, a === b ? '' : firstDifference(JSON.parse(a), JSON.parse(b)) || 'the texts differ');

// ---- Waiting (timers stall in a hidden pane; messages don't) ----
const tick = () => new Promise(done => { const m = new MessageChannel(); m.port1.onmessage = () => { m.port1.close(); done(); }; m.port2.postMessage(0); });
async function until(cond, ms, what) {
    const from = performance.now();
    for (let i = 0; ; i++) {
        let v = false;
        try { v = cond(); } catch { v = false; }
        if (v) return v;
        if (performance.now() - from > ms) throw new Error(`Waited ${Math.round(ms / 1000)} s: ${what}.`);
        if (i % 50 === 49) await new Promise(r => setTimeout(r, 15)); else await tick();
    }
}
const pause = async ms => { const from = performance.now(); while (performance.now() - from < ms) await tick(); };

// ---- The host ----
const HEADERS = { 'X-DCM-Editor': '1', 'Content-Type': 'text/plain; charset=utf-8' };
async function host(path, body) {
    const r = await fetch(path, body === undefined ? { cache: 'no-store' } : { method: 'POST', headers: HEADERS, body: typeof body === 'string' ? body : JSON.stringify(body), cache: 'no-store' });
    const text = await r.text();
    let json = null;
    try { json = JSON.parse(text); } catch { /* not JSON */ }
    return { status: r.status, json, text };
}
async function copyOf(from, short) {
    const folder = `test_${short}_${runId}`, r = await host('/api/copy', { from, folder, name: `Test ${short} ${runId}` });
    if (r.status !== 200) throw new Error(`The host would not copy ${from}: ${r.status} ${r.text}`);
    R.folders.push(r.json.folder);
    return r.json.folder;
}
const fileText = async folder => (await host('/api/campaign?folder=' + encodeURIComponent(folder))).json.json;

// ---- The page ----
const $p = id => F.document.getElementById(id);
const C = () => M.model.C;
const json = () => JSON.stringify(M.model.C);
const has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
const said = () => $p('where').className.includes('said') ? $p('where').textContent : '';
const cont = lon => M.model.cont(lon);
const land = () => M.maps.land;

async function openPage(folder) {
    if (M && M.model.C) M.model.markSaved();       // (no "leave the page?" on the way out)
    const frame = panel('page');
    testEnv.leaving = true;
    testEnv.hidden = true;
    const ready = new Promise((done, failed) => { testEnv.frameReady = w => done(w); testEnv.frameFailed = t => failed(new Error(t)); });
    frame.src = `/tests/frame.html?folder=${encodeURIComponent(folder)}&load=${++loads}`;
    F = await Promise.race([ready, new Promise((_, no) => setTimeout(() => no(new Error('The page did not come in 90 s.')), 90000))]);
    testEnv.leaving = false;
    testEnv.frameFailed = t => testEnv.pageErrors.push(t);
    M = F.M;
    // ((Campaign editor 1.1, P1) Inside the bridge group the page must stay shown, or it stops polling the host: a reopen after a failure
    // (calm, t) shows it again, so one failure there no longer stalls every command after it.)
    if (keepShown) { testEnv.hidden = false; F.document.dispatchEvent(new F.Event('visibilitychange')); }
    await until(() => M.model.C && M.model.folder === folder && M.S.landReady && !$p('loading') && M.R.allUnits().length > 0 && (!M.model.C.fleets || !M.maps.sea.none), 120000, `${folder} did not load whole (land, terrain, units, sectors)`);
    await until(() => M.S.check.answer || M.S.check.error, 60000, 'the first Check did not come');
    baseline = json();
    baselineRegions = JSON.stringify(M.model.regions);
}

// (The page opened with no campaign named: its start screen.)
async function openStartScreen() {
    if (M && M.model.C) M.model.markSaved();
    const frame = panel('page');
    testEnv.leaving = true;
    testEnv.hidden = true;
    const ready = new Promise((done, failed) => { testEnv.frameReady = w => done(w); testEnv.frameFailed = t => failed(new Error(t)); });
    frame.src = `/tests/frame.html?load=${++loads}`;
    F = await Promise.race([ready, new Promise((_, no) => setTimeout(() => no(new Error('The page did not come in 90 s.')), 90000))]);
    testEnv.leaving = false;
    testEnv.frameFailed = t => testEnv.pageErrors.push(t);
    M = F.M;
    await until(() => M.S.campaigns && !$p('loading'), 120000, 'the start screen did not come (the campaigns, the terrain)');
}

// Back to the campaign as it loaded and the page as it opened: every step undone (a test that leaves something undo can't take back has
// its own failure), every mode off.
async function calm() {
    const S = M.S;
    for (let i = 0; i < 3 && F.document.getElementById('dialog').classList.contains('open'); i++) $p('dialogClose').click();
    if (M.front.painting()) M.front.strokeCancel();
    key('Escape'); key('Escape'); key('Escape');
    S.setTool(null);
    S.selected = null; S.hovered = null; S.placing = null; S.landMode = null; S.lineFrom = null; S.countryMode = false; S.corpsForm = null;
    S.brushSide = 1; S.brushSize = 3; S.follow = true; S.fill = true; S.unitQuery = ''; S.unitType = ''; S.anyYear = false; S.sideTab = 0; S.forceTab = 'sea';
    if (S.noteMode) $p('notesButton').click();
    for (const k of Object.keys(S.layers)) S.layers[k] = true;
    $p('campaigns').classList.remove('open');
    S.say('');
    while (M.model.undo()) { /* all of it */ }
    if (json() !== baseline) {
        ok(false, `${currentTest}: undoing every step gives back the campaign as it loaded`, firstDifference(JSON.parse(json()), JSON.parse(baseline)));
        await openPage(M.model.folder);
    } else if (JSON.stringify(M.model.regions) !== baselineRegions) {
        ok(false, `${currentTest}: undoing every step gives back the sea regions as they loaded`, firstDifference(M.model.regions, JSON.parse(baselineRegions)));
        await openPage(M.model.folder);
    }
}

async function t(name, fn) {
    currentTest = name;
    progress();
    const errors = testEnv.pageErrors.length;
    try { await fn(); } catch (error) { ok(false, `${name}: threw`, `${error.message} ${String(error.stack).split('\n').slice(1, 4).join(' ')}`); }
    if (testEnv.pageErrors.length > errors) ok(false, `${name}: the page threw nothing`, testEnv.pageErrors.slice(errors).join(' | '));
    try { await calm(); } catch (error) { ok(false, `${name}: the page could be calmed after it`, error.message); await openPage(M.model.folder); }
}

// A change by one path: it changes the campaign, is one undo step (or o.steps), undo gives back the exact text, redo the exact edit.
// (o.setup: edits made first that the path is not measured on; calm() undoes them after.)
async function path(name, act, check, o = {}) {
    await t(name, async () => {
        if (o.setup) await o.setup();
        const before = json(), depth = M.model.depth();
        M.S.say('');
        await act();
        const after = json();
        ok(after !== before, `${name}: changes the campaign`, said() ? `the page said: ${said()}` : undefined);
        if (check) await check(JSON.parse(after));
        const steps = M.model.depth() - depth;
        ok(steps === (o.steps || 1), `${name}: ${o.steps || 1} undo step${(o.steps || 1) > 1 ? 's' : ''}`, `${steps} steps`);
        while (M.model.depth() > depth) M.model.undo();
        sameText(json(), before, `${name}: undo gives back the exact campaign`);
        for (let i = 0; i < steps; i++) M.model.redo();
        sameText(json(), after, `${name}: redo gives back the exact edit`);
    });
}

// A refusal: the campaign stays as it was, no undo step, and the page says why in its words.
async function refused(name, act, want) {
    await t(name, async () => {
        const before = json(), depth = M.model.depth();
        M.S.say('');
        let thrown = '';
        try { await act(); } catch (error) { thrown = error.message; }
        ok(json() === before && M.model.depth() === depth, `${name}: changes nothing`);
        const text = thrown || said();
        ok(want instanceof RegExp ? want.test(text) : text.includes(want), `${name}: says "${want}"`, `it said: "${text}"`);
    });
}

// ---- Driving the page ----
const key = (k, o = {}) => F.dispatchEvent(new F.KeyboardEvent('keydown', Object.assign({ key: k, bubbles: true, cancelable: true }, o)));
function mouse(target, type, x, y, buttons = 1) {
    target.dispatchEvent(new F.MouseEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons, view: F }));
}
function look(lat, lon, ppd) {
    const v = M.Globe.view;
    v.lat = lat;
    v.lon = ((cont(lon) + 540) % 360) - 180;
    if (ppd) v.ppd = Math.max(M.Globe.smallest(), ppd);
    M.draw.paint();
}
function screenOf(lat, lon) {
    const P = [0, 0, 0], box = $p('map').getBoundingClientRect();
    M.Globe.project(lat, cont(lon), P);
    return P[2] > 0.02 ? [box.left + P[0], box.top + P[1]] : null;
}
// Hover, press, release over a place, as a click on the globe (the page reads the hits of its last paint).
function clickMap(lat, lon, ppd) {
    look(lat, lon, ppd);
    const [x, y] = screenOf(lat, lon), map = $p('map');
    mouse(map, 'mousemove', x, y, 0);
    mouse(map, 'mousedown', x, y);
    mouse(map, 'mouseup', x, y, 0);
    M.draw.paint();
}
// A thing on the globe carried to another place: hover on it first, press, move, release.
function dragMap(from, to, ppd) {
    look(from[0], from[1], ppd);
    const a = screenOf(...from), map = $p('map');
    mouse(map, 'mousemove', a[0], a[1], 0);
    mouse(map, 'mousedown', a[0], a[1]);
    const b = screenOf(...to);
    if (!b) throw new Error('The drop point is round the back of the globe.');
    mouse(map, 'mousemove', (a[0] + b[0]) / 2, (a[1] + b[1]) / 2);
    mouse(map, 'mousemove', b[0], b[1]);
    mouse(map, 'mouseup', b[0], b[1], 0);
    M.draw.paint();
}
// A row of a window's list carried onto the globe.
function dragRow(row, lat, lon, ppd) {
    if (!row) throw new Error('No such row in the window.');
    look(lat, lon, ppd);
    const box = row.getBoundingClientRect(), [x, y] = screenOf(lat, lon), map = $p('map');
    mouse(row, 'mousedown', box.left + 5, box.top + 5);
    mouse(map, 'mousemove', (x + box.left) / 2, (y + box.top) / 2);
    mouse(map, 'mousemove', x, y);
    mouse(map, 'mouseup', x, y, 0);
    M.draw.paint();
}
const body = () => $p('panelBody');
const q1 = sel => body().querySelector(sel);
function tool(id) {
    if (M.S.tool !== id) (id === 'check' ? $p('checkStat') : $p('rail').querySelector(`[data-tool="${id}"]`)).click();
    M.draw.paint();
}
function setKey(k, v) {
    const input = q1(`[data-key="${k}"]`);
    if (!input) throw new Error(`No field ${k} in the window.`);
    input.value = v;
    if (String(input.value) !== String(v) && input.tagName === 'SELECT') throw new Error(`The choice ${k} has no ${v}.`);
    input.dispatchEvent(new F.Event('change', { bubbles: true }));
}
function typeKey(k, v) {
    const input = q1(`[data-key="${k}"]`);
    if (!input) throw new Error(`No field ${k} in the window.`);
    input.value = v;
    input.dispatchEvent(new F.Event('input', { bubbles: true }));
}
const otherOption = k => { const s = q1(`select[data-key="${k}"]`); return s ? [...s.options].map(o => o.value).find(v => v !== '' && v !== s.value) : undefined; };
function press(sel) { const el = q1(sel); if (!el) throw new Error(`Nothing ${sel} in the window.`); el.click(); }
function rowFor(attr, value) { return body().querySelector(`[${attr}="${F.CSS.escape(value)}"]`); }
const select = (kind, ref) => M.S.select(kind, ref, false);

// ---- Measuring ----
const nmTo = (a, b) => M.L.nm(a[0], cont(a[1]), b[0], cont(b[1]));
const km = (a, b) => nmTo(a, b) * 1.852;
const hexAt = c => M.L.centreOf(c);
function kmGrid(origin) {
    const k = Math.cos(origin[0] * Math.PI / 180), lon0 = cont(origin[1]);
    return p => [(cont(p[1]) - lon0) * 111.195 * k, (p[0] - origin[0]) * 111.195];
}
function kmToLine(place, points) {
    const flat = kmGrid(place);
    let best = 1e9, [ax, ay] = flat(points[0]);
    if (points.length === 1) return Math.hypot(ax, ay);
    for (let i = 1; i < points.length; i++) {
        const [bx, by] = flat(points[i]), dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy || 1;
        const s = Math.max(0, Math.min(1, -(ax * dx + ay * dy) / len));
        best = Math.min(best, Math.hypot(ax + s * dx, ay + s * dy));
        ax = bx; ay = by;
    }
    return best;
}
const frozen = o => o && JSON.parse(JSON.stringify(o));
const uniqueName = (items, test = () => true) => items.find(i => test(i) && items.filter(x => x.name === i.name).length === 1);
const sideIds = () => C().sides.map(s => s.id);

// A land hex of a side with nothing on it or beside it, near a place if given.
function plainHex(near, sideNo, skipHexes = new Set()) {
    const L = M.L, l = land(), taken = new Set([...L.nodes().map(L.nodeCell), ...L.placed().map(L.unitCell), ...C().bases.map(b => L.cellOf(b.lat, b.lon)), ...M.model.index().cities.map(k => L.cellOf(k.lat, k.lon))]);
    for (const c of L.railHexes()) taken.add(c);
    let best = -1, bestKm = 1e9;
    for (let i = 0; i < l.n; i++) {
        if (taken.has(i) || skipHexes.has(i) || l.neighbours[i].length < 6 || l.neighbours[i].some(n => taken.has(n)) || (sideNo && l.owner[i] !== sideNo)) continue;
        if (!near) return i;
        const d = km(near, hexAt(i));
        if (d < bestKm) { bestKm = d; best = i; }
    }
    return best;
}
// Open sea inside the theatre, away from bases: near a force at sea, else a sector's middle.
function seaPoint() {
    const isLand = M.maps.isLand, far = p => !C().bases.some(b => km([b.lat, b.lon], p) < 80);
    const tries = [...C().forces.filter(f => f.at).map(f => [f.at[0] + 0.3, cont(f.at[1]) + 0.3]), ...M.maps.sea.sectors.map(s => [s.lat, cont(s.lon)])];
    return tries.find(p => M.R.insideBounds(p[0], p[1]) && !isLand(p[0], p[1]) && !isLand(p[0] + 0.1, p[1]) && !isLand(p[0] - 0.1, p[1]) && far(p)) || null;
}
const firstFront = side => { const l = land(); for (let i = 0; i < l.n; i++) if (M.L.isFront(i, side) && l.neighbours[i].length >= 6) return i; return -1; };
const keyCitiesFree = () => M.model.index().cities.filter(k => {
    const L = M.L, c = L.cellOf(k.lat, k.lon);
    return c >= 0 && !L.nodes().some(n => L.nodeCell(n) === c) && !C().bases.some(b => L.cellOf(b.lat, b.lon) === c) && !M.model.index().cities.some(o => o !== k && L.cellOf(o.lat, o.lon) === c);
});
const looks = () => ({ isLand: M.maps.isLand, ownerAt: M.maps.ownerAt, sectors: M.maps.sea.none ? null : M.maps.sea.sectors, onEnemyLand: M.L.onEnemyLand, linksWithNoRoute: M.L.linksWithNoRoute });
const findings = () => M.R.problems(looks()).map(p => (p.stop ? 'STOP ' : '') + p.text);
const reEsc = s => String(s).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// ==== The land depots and land supply are gone: the game has none ====
async function goneTests() {
    await t('no land depots and no land supply on the page', async () => {
        const S = M.S;
        ok(!('landSupply' in S.layers) && !('depots' in S.layers), 'no "land supply" or "depots" layer', Object.keys(S.layers));
        $p('layersButton').click();
        const layerNames = [...$p('layersBody').querySelectorAll('[data-layer]')].map(e => e.textContent.trim());
        $p('layersButton').click();
        ok(!layerNames.some(n => /land supply|depot/i.test(n)), 'the Layers window lists no land supply or depots', layerNames);
        ok(layerNames.includes('Supply'), 'the sea\'s Supply layer (a base\'s supplyFrom, a fleet\'s depot) stays', layerNames);
        for (const gone of ['depots', 'frontWithoutSupply', 'depotFed', 'supplyLayer']) ok(!(gone in M.L), `landwar.js has no ${gone}()`);
        ok(!('setSupply' in M.Globe) && !('supply' in M.Globe.show), 'the globe has no land supply tint');
    });
    await t('no finding about land supply, whatever the front', async () => {
        const l = land();
        if (l.none) return skip('front', 'no land map');
        // (Half of each side's land to the other: fronts with no rail or port anywhere near.)
        const ones = [], twos = [];
        for (let i = 0; i < l.n; i += 2) (l.owner[i] === 1 ? ones : l.owner[i] === 2 ? twos : []).push(i);
        M.front.paintCells(2, ones, 'test');
        M.front.paintCells(1, twos, 'test');
        const shown = findings();
        ok(!shown.some(s => /suppl|depot/i.test(s)), 'the editor finds nothing about supply or depots', shown.filter(s => /suppl|depot/i.test(s)));
        tool('check');
        const words = body().textContent;
        ok(!/no supply|land supply|derived depot/i.test(words), 'the Check window says nothing about land supply', words.match(/.{0,40}suppl.{0,40}/i));
        M.draw.paint();
        const kinds = new Set(M.S.hits.map(h => h.kind));
        ok(!kinds.has('depot'), 'nothing drawn is a land depot', [...kinds]);
    });
}

// ==== Loading ====
async function loadTests() {
    await t('the campaign loads whole', async () => {
        const text = await fileText(M.model.folder);
        sameText(baseline, JSON.stringify(JSON.parse(text)), 'the page holds campaign.json as the host sent it');
        ok(M.model.changes() === 0 && !M.model.canUndo(), 'nothing to save or undo after loading');
        const ix = M.model.index();
        ok($p('sBases').textContent === String(C().bases.length), 'the top strip counts the bases', $p('sBases').textContent);
        ok($p('sForces').textContent === String(C().forces.length), 'the top strip counts the forces', $p('sForces').textContent);
        ok($p('sLand').textContent === String(ix.divisions.length), 'the top strip counts the land units', $p('sLand').textContent);
        ok($p('sFleets').textContent === String((C().fleets || []).length), 'the top strip counts the fleets', $p('sFleets').textContent);
        const l = (await host('/api/land?folder=' + M.model.folder)).json;
        ok(!land().none && land().n === l.cells.ids.length && !land().stale, 'the land map is the host\'s, current', [land().n, l.cells.ids.length, land().stale]);
        const painted = Object.entries((C().landWar || {}).startCells || {}), wrong = painted.filter(([id, side]) => land().byId.has(id) && land().owner[land().byId.get(id)] !== M.model.sideNo(side));
        ok(!wrong.length, 'every painted start hex shows its side', wrong.slice(0, 5));
        const s = (await host('/api/sectors?folder=' + M.model.folder)).json;
        ok(M.maps.sea.sectors.length === (s.sectors || []).length, 'the sea sectors are the host\'s', [M.maps.sea.sectors.length, (s.sectors || []).length]);
        const units = (await host('/api/units')).json;
        ok(M.R.allUnits().length === units.length, 'the unit picker has the host\'s whole list', [M.R.allUnits().length, units.length]);
        ok(M.S.check.answer && M.S.check.answer.ok, 'the game\'s Check says it loads', M.S.check.answer && M.S.check.answer.errors);
        ok($p('save').textContent === 'SAVE' && $p('ownBadge').textContent === '', 'a copy of one\'s own saves as itself', $p('save').textContent);
        ok($p('title').textContent.includes(runId), 'its name is at the top left', $p('title').textContent);
        ok(!findings().some(f => f.startsWith('STOP')), 'the editor sees nothing that stops it', findings());
    });
    await t('every tool window opens', async () => {
        const tools = [...$p('rail').querySelectorAll('[data-tool]')].map(b => b.dataset.tool);
        for (const id of tools) {
            tool(id);
            // (Texts is a wide window of its own over the dimmed page, not the side window.)
            if (id === 'texts') {
                ok($p('texts').classList.contains('open') && $p('textsDim').classList.contains('open') && !$p('panel').classList.contains('open')
                   && M.texts.items().length > 0 && $p('txList').querySelector('.row'), 'the texts window opens with something in it', M.texts.items().length);
                $p('texts').dispatchEvent(new F.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
                ok(!$p('texts').classList.contains('open') && !$p('textsDim').classList.contains('open') && M.S.tool === null, 'Esc closes the texts window', M.S.tool);
                tool(id);
                ok($p('texts').classList.contains('open'), 'and it opens again');
            } else if (id === 'tables')
                // ((Campaign editor 1.1, P2b) Tables too, a wide window of its own.)
                ok($p('tables').classList.contains('open') && !$p('panel').classList.contains('open') && $p('tbList').querySelector('.row'), 'the tables window opens with something in it');
            else
                ok($p('panel').classList.contains('open') && body().children.length > 0, `the ${id} window opens with something in it`);
            if (id !== 'texts' && M.texts.isOpen) ok(false, `the ${id} tool closes the texts window`);
            if (id !== 'tables' && M.tables.isOpen) ok(false, `the ${id} tool closes the tables window`);
        }
        // ((P2c part 2) Traffic under SEA: thirteen. (P2c part 3) Territories under WAR: fourteen. (P2d part 3) Fronts under LAND: fifteen.)
        ok(tools.length === 15, 'fifteen tools on the rail', tools);
    });
}

// ==== Every refusal of rules.js, with its words ====
async function rulesTests() {
    const R = M.R;
    await t('names and numbers', () => {
        ok(R.noName('  ') === 'It needs a name.', 'noName', R.noName('  '));
        ok(R.badName('A;B') === 'A base\'s name can\'t have ; # // [ or ].' && R.badName('A//B') && R.badName('A[1]') && R.badName('#1') && !R.badName('Brest'), 'badName');
        ok(R.wholeNumber(-1) === 'That is a whole number, 0 or more.' && R.wholeNumber('1.5') && R.wholeNumber('') && !R.wholeNumber('3'), 'wholeNumber');
        ok(R.strengthRefused(0) === 'Strength is above 0, at most 100.' && R.strengthRefused(101) && !R.strengthRefused(100), 'strengthRefused');
    });
    await t('bases', () => {
        const held = C().bases.find(b => C().forces.some(f => f.base === b.id) && !R.usedBy(b.id, b).filter(u => !u.startsWith('forces')).length);
        const heldWhy = held && R.whyNotRemoved('base', held);
        ok(held && (/ has forces based there: move them first\.$/.test(heldWhy) || / is still named by forces: /.test(heldWhy)), 'whyNotRemoved: forces based there', heldWhy);
        const named = C().bases.find(b => R.usedBy(b.id, b).length);
        ok(named && /^.+ is still named by .+\.$/.test(R.whyNotRemoved('base', named)), 'whyNotRemoved: still named by', named && R.whyNotRemoved('base', named));
        const side = C().bases.find(b => R.sideHeld(b));
        ok(side && /is named by .+: move those first\.$/.test(R.sideHeld(side)), 'sideHeld', side && R.sideHeld(side));
        const depot = C().bases.find(b => b.depot && R.depotInUse(b));
        ok(depot && new RegExp(`^${reEsc(depot.name)} stays a depot: .+ need it\\.$`).test(R.depotInUse(depot)), 'depotInUse', depot && R.depotInUse(depot));
        const b = C().bases[0], other = C().bases[1];
        ok(R.baseIdRefused(b, 'a b') === 'An id has letters, digits, _ and - only.', 'baseIdRefused: letters');
        ok(R.baseIdRefused(b, other.id) === `The id ${other.id} is taken.`, 'baseIdRefused: taken');
        const usedId = C().bases.find(x => R.usedBy(x.id, x).length);
        ok(new RegExp(`^${reEsc(usedId.name)} is named by .+: keep its id\\.$`).test(R.baseIdRefused(usedId, 'fresh_id') || ''), 'baseIdRefused: named', R.baseIdRefused(usedId, 'fresh_id'));
        const kindUsed = C().bases.find(x => R.usedBy(x.id, x).filter(u => u !== 'landWar').length);
        ok(/is named by .+: move those first\.$/.test(R.kindRefused(kindUsed) || ''), 'kindRefused', R.kindRefused(kindUsed));
        const field = C().bases.find(x => x.kind === 'AirBase');
        const enemyPort = field && C().bases.find(x => x.kind !== 'AirBase' && x.side !== field.side);
        ok(field && R.portRefused(field, enemyPort.id) === 'An airfield\'s port is a port or naval base of its side.', 'portRefused: another side\'s port');
        const colocated = C().bases.find(x => x.colocated);
        if (colocated) ok(R.portRefused(colocated, '') === `${colocated.name} shares its port's place ("colocated"): it keeps a port.`, 'portRefused: colocated');
        else skip('portRefused: colocated', 'no colocated airfield');
        const notDepot = C().bases.find(x => !x.depot), anyDepot = C().bases.find(x => x.depot);
        ok(R.supplyFromRefused(b, notDepot.id) === 'A base is supplied from a depot.' && R.supplyFromRefused(anyDepot, anyDepot.id) === 'A base is supplied from a depot.', 'supplyFromRefused: not a depot, or itself');
    });
    await t('forces', () => {
        const [a, b] = C().forces;
        ok(R.forceNameRefused(a, ' ') === 'It needs a name.', 'forceNameRefused: no name');
        ok(R.forceNameRefused(a, b.name) === `Another force is called ${b.name}.`, 'forceNameRefused: taken');
        // (A patrol route is no hold on a force: it goes with it, renamed or deleted. So the force is one something else names.)
        const named = C().forces.find(f => R.usedBy(f.name, f).filter(u => !/^patrols(: |$)/.test(u)).length);
        if (named) ok(/: keep its name\.$/.test(R.forceNameRefused(named, 'Zz new') || ''), 'forceNameRefused: named by the campaign', R.forceNameRefused(named, 'Zz new'));
        else skip('forceNameRefused: named', 'no force is named by the campaign');
        ok(R.countRefused(3, 2) === '3 of them are named: take names off first.', 'countRefused');
        const spoken = C().forces.find(f => (f.units || []).some(u => R.shipsOf(u).some(R.shipSpoken)));
        if (spoken) {
            const row = spoken.units.findIndex(u => R.shipsOf(u).some(R.shipSpoken)), ship = R.shipsOf(spoken.units[row]).find(R.shipSpoken);
            ok(R.unitRemoveRefused(spoken, row) === `${ship} is named by the campaign's air wings or stand-ins: keep her.`, 'unitRemoveRefused');
            ok(R.namesRefused(spoken, row, []) === `${ship} is named by the campaign's air wings or stand-ins: keep her.`, 'namesRefused: a spoken ship');
            ok(/keep her\.$|still named by/.test(R.whyNotRemoved('force', spoken) || ''), 'whyNotRemoved: a force with a spoken ship', R.whyNotRemoved('force', spoken));
        } else skip('unitRemoveRefused', 'no ship is named by stand-ins or air wings');
        const surface = C().forces.find(f => f.type === 'Surface' && (f.units || []).length && !R.shipsOf(f.units[0]).some(R.shipSpoken));
        const twice = R.namesRefused(surface, 0, ['Twin', 'twin']);
        ok(twice === 'Twin is already named: two ships of a class and side can\'t share a name.' || twice === 'twin is already named: two ships of a class and side can\'t share a name.', 'namesRefused: twice', twice);
        const air = C().forces.find(f => f.type === 'Air'), port = C().bases.find(x => x.kind !== 'AirBase' && x.side === surface.side), field = C().bases.find(x => x.kind === 'AirBase' && x.side === surface.side), enemy = C().bases.find(x => x.side !== surface.side);
        ok(R.dropRefused(surface, enemy, 0, 0, () => false) === `${surface.name} can't dock at the other side's ${enemy.name}.`, 'dropRefused: the other side\'s base');
        if (field) ok(R.dropRefused(surface, field, 0, 0, () => false) === `${surface.name} can't base at ${field.name}: ships use ports.`, 'dropRefused: a ship on an airfield');
        if (air && port) ok(R.dropRefused(Object.assign({}, air, { side: port.side }), port, 0, 0, () => false) === `${air.name} can't base at ${port.name}: squadrons use airfields.`, 'dropRefused: a squadron in a port');
        if (air) ok(R.dropRefused(air, null, 0, 0, () => false) === `${air.name} is a squadron: drop it on a base.`, 'dropRefused: a squadron at sea');
        ok(R.dropRefused({ name: 'G', type: 'Ground' }, null, 0, 0, () => false) === 'G is a ground force: drop it on a base.', 'dropRefused: a ground force at sea');
        ok(R.dropRefused(surface, null, C().bounds.latMin - 5, C().bounds.lonMin, () => false) === R.OUTSIDE && R.OUTSIDE === 'That is outside the campaign\'s map.', 'dropRefused: outside the map');
        const inside = [C().bounds.latMin + 1, C().bounds.lonMin + 1];
        ok(R.dropRefused(surface, null, inside[0], inside[1], () => true) === `${surface.name} can't sit on land: drop it at sea or on a base.`, 'dropRefused: on land');
        const landing = (C().invasions || []).map(i => C().forces.find(f => f.name === i.landing)).find(Boolean);
        if (landing) {
            ok(R.putInPortRefused(landing) === `${landing.name} is landing in an invasion: it starts at sea.`, 'putInPortRefused');
            ok(R.dropRefused(landing, C().bases.find(x => x.side === landing.side), 0, 0, () => false) === `${landing.name} is landing in an invasion: it starts at sea.`, 'dropRefused: a landing force in port');
        } else skip('putInPortRefused', 'no landing under way in this campaign');
    });
    await t('land, cities, rail', () => {
        const ix = M.model.index(), [a, b] = ix.divisions;
        if (!a) return skip('land', 'no land units');
        ok(R.unitNameRefused(a, b.name) === `Another unit is called ${b.name}.` && R.unitNameRefused(a, ' ') === 'It needs a name.', 'unitNameRefused');
        const corps = [...ix.corps.values()].find(c => c.divisions.length);
        const n = corps ? M.model.index().divisions.filter(d => d.corps === corps.id).length : 0;
        ok(corps && R.corpsRemoveRefused(corps.corps) === `${corps.name} still has ${n} unit${n === 1 ? '' : 's'}: move them to another corps first.`, 'corpsRemoveRefused', corps && R.corpsRemoveRefused(corps.corps));
        const end = ((C().landWar || {}).ends || []).find(e => e && e.rule === 'capital');
        const capital = end && ix.cities.find(k => k.name === end.city);
        if (capital) {
            ok(R.cityRemoveRefused(capital) === `${capital.name} is the capital of the war end ${end.name}: keep it.`, 'cityRemoveRefused');
            ok(R.cityRenameRefused(capital, 'Other') === R.cityRemoveRefused(capital) && R.cityRenameRefused(capital, capital.name) === null, 'cityRenameRefused');
        } else skip('cityRemoveRefused', 'no capital war end');
        const nodes = M.L.nodes();
        ok(R.nodeIdRefused(nodes[0], 'a b') === 'An id has letters, digits, _ and - only.' && R.nodeIdRefused(nodes[0], nodes[1].id) === `The id ${nodes[1].id} is taken.`, 'nodeIdRefused');
        const crossing = M.L.crossings()[0];
        if (crossing) ok(R.nodeRemoveRefused(M.L.node(crossing.a)) === `${M.L.node(crossing.a).name} is an end of the crossing ${crossing.name}.`, 'nodeRemoveRefused');
        else skip('nodeRemoveRefused', 'no sea crossing');
    });
    await t('what the editor sees mirrors the game\'s rules', () => {
        const f = C().forces[0], d = M.model.index().divisions[0], p = (C().patrols || [])[0], inv = (C().invasions || [])[0], fleet = (C().fleets || [])[0];
        M.model.edit(f, 'test', o => { o.base = 'no_such_base'; o.units = []; });
        ok(findings().includes(`STOP ${f.name} starts at a base that does not exist`), 'a force at a base that does not exist');
        ok(findings().includes(`STOP ${f.name} has no ships or aircraft`), 'a force with no units');
        if (p) { M.model.edit(p, 'test', o => { o.force = 'Nobody'; }); ok(findings().includes('STOP A patrol route names no force'), 'a patrol naming no force'); }
        else skip('a patrol naming no force', 'no patrols');
        if (inv) { M.model.edit(inv, 'test', o => { o.target = 'nowhere'; }); ok(findings().includes(`STOP The landing by ${inv.landing} has no enemy base to take`), 'a landing with no enemy base'); }
        else skip('a landing with no enemy base', 'no landings');
        if (fleet && (fleet.regions || []).length && !M.maps.sea.none) {
            const s = M.maps.sea.byId.get(fleet.regions[0]);
            M.model.edit(fleet, 'test', o => { o.regions = o.regions.slice(1); });
            ok(s && findings().some(x => x.startsWith(`STOP ${s.name}: in no fleet of`)), 'a sector in no fleet of a side', findings().filter(x => x.includes(s && s.name)));
        }
        if (d) { M.model.edit(d, 'test', o => { delete o.at; }); ok(findings().includes('STOP 1 land unit has no place'), 'a land unit with no place is a stop', findings()); }
        const at = C().forces.find(x => x.at);
        if (at) {
            const landHex = hexAt(plainHex());
            M.model.edit(at, 'test', o => { o.at = [landHex[0], landHex[1]]; });
            ok(findings().includes(`${at.name} sits on land`), 'a force at sea on land is a warning');
        }
        tool('check');
        ok(body().querySelectorAll('.problem.stop[data-problem]').length >= 3, 'the Check window lists the stops', body().querySelectorAll('.problem.stop').length);
        ok(/to fix/.test($p('sCheck').textContent), 'the top strip says there is something to fix', $p('sCheck').textContent);
    });
}

// ==== Bases ====
async function basesTests() {
    const R = M.R;
    // (A port with no other base within 60 km: what the pointer grabs on the globe is that one.)
    const naval = frozen(uniqueName(C().bases, b => b.kind !== 'AirBase' && R.insideBounds(b.lat + 0.3, b.lon + 0.3) && !C().bases.some(o => o !== b && km([o.lat, o.lon], [b.lat, b.lon]) < 60))), id = naval.id, base = () => M.model.base(id);
    const withField = frozen(uniqueName(C().bases, b => b.field && b.field.lat != null));
    await path('a base moved (moveBase)', () => M.bases.moveBase(base(), base().lat + 0.3, cont(base().lon) + 0.3),
        j => { const b = j.bases.find(x => x.id === id); ok(Math.abs(b.lat - naval.lat - 0.3) < 0.011, 'it stands where it was put', [b.lat, b.lon]); });
    await path('a base dragged on the globe', () => { tool('bases'); dragMap([base().lat, base().lon], [base().lat + 0.25, cont(base().lon) - 0.25], 60); },
        j => { const b = j.bases.find(x => x.id === id); ok(Math.abs(b.lat - (naval.lat + 0.25)) < 0.03 && Math.abs(cont(b.lon) - (cont(naval.lon) - 0.25)) < 0.03, 'it stands where it was dropped', [b.lat, b.lon]); });
    await path('a base dragged from the list', () => { tool('bases'); dragRow(rowFor('data-base', id), base().lat - 0.2, cont(base().lon) + 0.2, 40); },
        j => { const b = j.bases.find(x => x.id === id); ok(Math.abs(b.lat - (naval.lat - 0.2)) < 0.03, 'it stands where it was dropped', [b.lat, b.lon]); });
    if (withField) {
        const fid = withField.id;
        await path('an airfield\'s runway moves with it', () => M.bases.moveBase(M.model.base(fid), withField.lat + 0.3, cont(withField.lon) + 0.3),
            j => { const b = j.bases.find(x => x.id === fid); ok(Math.abs(b.field.lat - withField.field.lat - 0.3) < 0.001, 'the field keeps its offset', [b.field, withField.field]); });
    } else skip('an airfield\'s runway moves with it', 'no base has a field');
    await refused('a base moved off the map', () => M.bases.moveBase(base(), C().bounds.latMin - 5, C().bounds.lonMin), R.OUTSIDE);
    for (const [key, value, title] of [['name', 'Test name', 'renamed'], ['income', '7', 'income']]) {
        await path(`a base ${title} in its window`, () => { select('base', base()); setKey(key, value); },
            j => ok(String(j.bases.find(x => x.id === id)[key]) === value, `the ${key} is ${value}`));
    }
    await path('a base\'s nation in its window', () => { select('base', base()); const v = otherOption('nation'); if (!v) throw new Error('no other nation'); setKey('nation', v); });
    await path('a base\'s weight in its window', () => { select('base', base()); setKey('weight', R.weightOf(base()) === 'minor' ? 'major' : 'minor'); });
    const free = frozen(uniqueName(C().bases, b => !R.sideHeld(b) && !b.depot && R.baseGroup(b).length === 1));
    if (free) await path('a base to the other side in its window', () => { select('base', M.model.base(free.id)); setKey('side', otherOption('side')); },
        j => { const b = j.bases.find(x => x.id === free.id); ok(b.side !== free.side && C().sides.find(s => s.id === b.side).nations.includes(b.nation), 'its side and a nation of it'); });
    else skip('a base to the other side', 'every base is named by something');
    const pair = frozen(C().bases.find(b => b.kind !== 'AirBase' && C().bases.some(x => x.port === b.id) && !R.sideHeld(b)));
    if (pair) await path('a port and its airfields change side together (setSide)', () => M.bases.setSide(M.model.base(pair.id), C().sides.find(s => s.id !== pair.side).id),
        j => ok(j.bases.filter(x => x.id === pair.id || x.port === pair.id).every(x => x.side !== pair.side), 'all of them moved'));
    else skip('a port and its airfields change side together', 'no free pair');
    const tickable = uniqueName(C().bases, b => !b.depot);
    await path('a base made a depot (tick)', () => { select('base', M.model.base(tickable.id)); press('[data-tick="depot"]'); }, j => ok(j.bases.find(x => x.id === tickable.id).depot === true, 'it is a depot'));
    for (const k of ['homeland', 'captured'])
        await path(`a base's ${k} tick`, () => { select('base', M.model.base(tickable.id)); press(`[data-tick="${k}"]`); });
    // ((Campaign editor 1.1, P1) The loader sets "shipyard" from "yards" (CampaignDefinition.Load): a tick there would change nothing.)
    await t('a base has no Shipyard tick', () => { select('base', M.model.base(tickable.id)); ok(!body().querySelector('[data-tick="shipyard"]'), 'no Shipyard tick in the window'); });
    const fed = C().bases.find(b => b.kind !== 'AirBase' && C().bases.some(d => d.depot && d.side === b.side && d !== b && d.id !== b.supplyFrom));
    if (fed) await path('a base\'s supply from another depot', () => { select('base', M.model.base(fed.id)); setKey('supplyFrom', otherOption('supplyFrom')); });
    const field = C().bases.find(b => b.kind === 'AirBase' && C().bases.filter(p => p.kind !== 'AirBase' && p.side === b.side).length > 1 && !b.colocated);
    if (field) await path('an airfield\'s port in its window', () => { select('base', M.model.base(field.id)); setKey('port', otherOption('port')); });
    const sea = seaPoint();
    await path('a new port where the globe is clicked', () => { tool('bases'); press('[data-place="Port"]'); clickMap(sea[0], sea[1], 30); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.kind === 'Port' && made.id === 'new_port' && Math.abs(made.lat - sea[0]) < 0.05, 'a port stands there', made); ok(M.S.selected && M.S.selected.ref.id === made.id, 'and its window is open'); });
    await path('a new airfield, given an id and a kind', () => {
        tool('bases'); press('[data-place="AirBase"]'); clickMap(sea[0], sea[1], 30);
        setKey('id', 'test_base'); setKey('kind', 'NavalBase');
    }, j => { const made = j.bases[j.bases.length - 1]; ok(made.id === 'test_base' && made.kind === 'NavalBase', 'the new base has its id and kind', made); }, { steps: 3 });
    await refused('a base renamed with a ;', () => { select('base', base()); setKey('name', 'Base; One'); }, 'A base\'s name can\'t have ; # // [ or ].');
    await refused('a base renamed to nothing', () => { select('base', base()); setKey('name', '  '); }, 'It needs a name.');
    await refused('a base\'s income of -1', () => { select('base', base()); setKey('income', '-1'); }, 'That is a whole number, 0 or more.');
    await t('a new base\'s id with a space is refused', () => {
        tool('bases'); press('[data-place="Port"]'); clickMap(sea[0], sea[1], 30);
        M.S.say('');
        const before = json();
        setKey('id', 'a b');
        ok(json() === before, 'the id stays');
        ok(said() === 'An id has letters, digits, _ and - only.', 'says "An id has letters, digits, _ and - only."', said());
        const other = C().bases[0].id;
        M.S.say('');
        setKey('id', other);
        ok(json() === before && said() === `The id ${other} is taken.`, 'a taken id is refused with its words', said());
    });
    const working = C().bases.find(b => b.depot && R.depotInUse(b));
    await refused('a working depot ticked off', () => { select('base', working); press('[data-tick="depot"]'); }, `${working.name} stays a depot:`);
    const held = C().bases.find(b => R.sideHeld(b));
    await refused('a base others name to the other side', () => { select('base', held); setKey('side', otherOption('side')); }, /is named by .+: move those first\./);
    const busy = C().bases.find(b => R.whyNotRemoved('base', b));
    await refused('a base still in use deleted', () => { select('base', busy); press('[data-delete]'); }, R.whyNotRemoved('base', busy));
    const unused = C().bases.find(b => !R.whyNotRemoved('base', b));
    // ((Campaign editor 1.1, P1) A base deleted: the page asks where its own go in saved games (State/SaveMigration, "removedBases").)
    const answerDelete = async n => {
        await until(() => $p('dialog').classList.contains('open'), 5000, 'no question about saved games');
        $p('dialogBody').querySelector(`[data-answer="${n}"]`).click();
        await until(() => !$p('dialog').classList.contains('open'), 5000, 'the question stayed open');
    };
    if (unused) {
        const to = R.removedToChoices(unused)[0];
        await path('a base deleted from its window, its own sent to the base offered', async () => { select('base', unused); press('[data-delete]'); await answerDelete(0); }, j => {
            ok(!j.bases.some(x => x.id === unused.id), 'it is gone');
            ok(j.removedBases && j.removedBases[unused.id] === to.id, 'saved games send its own to the base offered first', j.removedBases);
            ok(to.side === unused.side && (to.kind === 'AirBase') === (unused.kind === 'AirBase'), 'the base offered first is of its side and kind');
        });
        await path('a base deleted with no entry for saved games', async () => { select('base', unused); press('[data-delete]'); await answerDelete(1); },
            j => ok(!j.bases.some(x => x.id === unused.id) && JSON.stringify(j.removedBases) === JSON.stringify(JSON.parse(baseline).removedBases), 'gone, and "removedBases" as it was'));
        await t('a base delete cancelled changes nothing', async () => { select('base', unused); press('[data-delete]'); await answerDelete(2); ok(json() === baseline && !M.model.canUndo(), 'nothing changed'); });
        await path('a base deleted with the Delete key', async () => { tool('bases'); select('base', M.model.base(unused.id)); key('Delete'); await answerDelete(0); });
        await t('a base made on this page deleted: no question', () => {
            const before = json();
            tool('bases'); press('[data-place="Port"]'); clickMap(...seaPoint(), 30);
            const made = M.S.selected.ref; press('[data-delete]');
            ok(!$p('dialog').classList.contains('open') && !C().bases.includes(made) && json() === before, 'it goes at once, with no entry for saved games');
        });
    } else skip('a base deleted', 'every base is in use');
    // (Validate: a "removedBases" base is no longer in "bases": its id can't be given to a new one.)
    const goneId = Object.keys(C().removedBases || {})[0];
    if (goneId) await t('a new base can\'t take the id of a base taken out', () => {
        tool('bases'); press('[data-place="Port"]'); clickMap(...seaPoint(), 30);
        M.S.say(''); const before = json();
        setKey('id', goneId);
        ok(json() === before && /saved games still know it/.test(said()), 'refused with the reason', said());
    });
    else skip('a removed base\'s id', 'the campaign took no base out');

    // (A base made on the page: its id follows its name until the id is typed; a base that was there keeps its.)
    // (From the list, where the New buttons are: a base open shows its own window.)
    const newPort = () => { tool('bases'); M.S.selected = null; M.S.openPanel(); press('[data-place="Port"]'); clickMap(sea[0], sea[1], 30); };
    await path('a new base renamed: its id follows its name', () => { newPort(); setKey('name', 'Test harbour'); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.name === 'Test harbour' && made.id === 'test_harbour', 'the id of its name', made); }, { steps: 2 });
    await path('a new base renamed twice: the id follows again', () => { newPort(); setKey('name', 'Test harbour'); setKey('name', 'Test haven'); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.id === 'test_haven', 'the id of its last name', made); }, { steps: 3 });
    await path('two new bases whose names give one id: kept apart', () => { newPort(); setKey('name', 'Test harbour'); newPort(); setKey('name', 'Test-harbour'); },
        j => { const ids = j.bases.slice(-2).map(b => b.id); ok(ids.join() === 'test_harbour,test_harbour_2', 'unique ids', ids); }, { steps: 4 });
    await path('a new base whose id was typed: renamed, the id stays', () => { newPort(); setKey('id', 'test_typed'); setKey('name', 'Test other'); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.id === 'test_typed' && made.name === 'Test other', 'the typed id', made); }, { steps: 3 });
    await path('a base that was there renamed: its id stays', () => { select('base', base()); setKey('name', 'Test renamed'); },
        j => ok(j.bases.some(x => x.id === id && x.name === 'Test renamed'), 'the same id', j.bases.find(x => x.name === 'Test renamed')));
    await path('a new base with a force made at it, renamed: its id stays (the force names it)', () => { newPort(); press('[data-newforce]'); select('base', C().bases[C().bases.length - 1]); setKey('name', 'Test named'); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.id === 'new_port' && made.name === 'Test named' && j.forces[j.forces.length - 1].base === 'new_port', 'the id the force names', made); }, { steps: 3 });

    // (A base clicked on the sea pixel of a coast: the side of the land beside it, not the nearest base's.)
    const coast = coastPoint();
    if (!coast) skip('a base on the coast takes the side of its land', 'no coast with land of a side here');
    else await path(`a base clicked on the coast takes the side of its land (${coast.side}${coast.differs ? ', the nearest base another\'s' : ''})`,
        () => { tool('bases'); press('[data-place="Port"]'); clickMap(coast.p[0], coast.p[1], 80); },
        j => { const made = j.bases[j.bases.length - 1]; ok(made.side === coast.side && C().sides.find(s => s.id === made.side).nations.includes(made.nation), 'the land\'s side, a nation of it', made); });

    // (Esc in Bases: an open base goes back to the list; from the list Esc closes the window.)
    await t('Esc in Bases: back to the list, then the window closes', () => {
        tool('bases'); select('base', base());
        ok(M.S.tool === 'bases' && M.S.selected, 'a base open in Bases');
        key('Escape');
        ok(M.S.tool === 'bases' && !M.S.selected && body().querySelector('[data-base]'), 'Esc: the list again, the window open', { tool: M.S.tool, selected: !!M.S.selected });
        key('Escape');
        ok(M.S.tool !== 'bases', 'Esc from the list: the window closes', M.S.tool);
        // (A new base's "made: give it a name" goes with the Esc back to the list.)
        newPort();
        ok(/made: give it a name/.test($p('where').textContent), 'a new port: the status line says it', $p('where').textContent);
        key('Escape');
        ok(!/made: give it a name/.test($p('where').textContent) && !M.S.selected, 'Esc: back to the list, the status line cleared', $p('where').textContent);
    });
}

// A point of sea within 0.15° of land a side holds (a coast clicked), away from the bases; the nearest base another side's if there is one.
function coastPoint() {
    const l = land(), nearestSide = p => { let best = null, d = 1e9; for (const x of C().bases) { const k = km([x.lat, x.lon], p); if (k < d) { d = k; best = x; } } return best && best.side; };
    let fallback = null;
    for (let i = 0; i < l.n; i++) {
        // (A hex with fewer than six land neighbours: one by the sea, or the map's edge.)
        if (!l.owner[i] || l.neighbours[i].length >= 6) continue;
        const c = hexAt(i);
        for (let k = 0; k < 8; k++) {
            const a = k * Math.PI / 4;
            for (let s = 1; s <= 12; s++) {
                const p = [c[0] + Math.sin(a) * s * 0.05, cont(c[1]) + Math.cos(a) * s * 0.05];
                if (M.maps.cellAt(p[0], p[1]) >= 0) continue;
                const near = M.maps.landCellNear(p[0], p[1]);
                if (near < 0 || !l.owner[near] || M.maps.cellAt(p[0] + 0.01, p[1]) >= 0 || M.maps.cellAt(p[0] - 0.01, p[1]) >= 0 || M.maps.cellAt(p[0], p[1] + 0.01) >= 0 || M.maps.cellAt(p[0], p[1] - 0.01) >= 0
                    || !M.R.insideBounds(p[0], p[1]) || C().bases.some(x => km([x.lat, x.lon], p) < 30)) break;
                const side = C().sides[l.owner[near] - 1].id;
                if (nearestSide(p) !== side) return { p, side, differs: true };
                fallback = fallback || { p, side, differs: false };
                break;
            }
        }
    }
    return fallback;
}

// ==== Naval and air forces, the unit picker ====
async function forcesTests() {
    const R = M.R;
    const inPort = uniqueName(C().forces, f => !f.at && f.type === 'Surface' && (f.units || []).length && !R.whyNotRemoved('force', f) && !R.landsNow(f) && (f.units || []).every(u => !R.shipsOf(u).length));
    const name = inPort.name, force = () => C().forces.find(f => f === inPort);
    const sea = seaPoint();
    await path('a force dragged from the list to sea', () => { tool('forces'); M.S.forceTab = 'port'; M.S.openPanel(); dragRow(rowFor('data-force', name), sea[0], sea[1], 30); },
        j => { const f = j.forces.find(x => x.name === name); ok(f.at && Math.abs(f.at[0] - sea[0]) < 0.05, 'it stands where it was dropped', f.at); });
    await path('a force put to sea (dropForce)', () => M.forces.dropForce(force(), null, sea[0], sea[1]), j => ok(j.forces.find(x => x.name === name).at, 'it is at sea'));
    const dock = C().bases.find(b => b.side === inPort.side && b.kind !== 'AirBase' && b.id !== inPort.base && !C().bases.some(o => o !== b && km([o.lat, o.lon], [b.lat, b.lon]) < 40));
    if (dock) await path('a force dragged onto another port docks there', () => { tool('forces'); M.S.forceTab = 'port'; M.S.openPanel(); dragRow(rowFor('data-force', name), dock.lat, dock.lon, 60); },
        j => ok(j.forces.find(x => x.name === name).base === dock.id, 'its base is that port', j.forces.find(x => x.name === name).base));
    else skip('a force docked by dragging', 'no lone port of its side');
    const atSea = uniqueName(C().forces, f => f.at && f.type === 'Surface' && !R.landsNow(f));
    const at0 = atSea && atSea.at.slice();
    if (atSea) {
        await path('a force at sea dragged on the globe', () => { tool('forces'); dragMap([at0[0], at0[1]], [at0[0] + 0.3, cont(at0[1]) + 0.3], 40); },
            j => { const f = j.forces.find(x => x.name === atSea.name); ok(Math.abs(f.at[0] - at0[0] - 0.3) < 0.05, 'it stands where it was dropped', f.at); });
        await path('a force at sea put in port (Starts)', () => { select('force', atSea); setKey('starts', 'port'); }, j => ok(!j.forces.find(x => x.name === atSea.name).at, 'it starts in port'));
    } else skip('a force at sea dragged', 'none at sea');
    await path('a force sent to sea (Starts)', () => { select('force', force()); setKey('starts', 'sea'); }, j => {
        const f = j.forces.find(x => x.name === name), home = M.model.base(f.base);
        ok(f.at, 'it starts at sea');
        // (On the water nearest its base: its pixel and the eight round it water, no further than the old ring.)
        const ring = M.maps.seaNear(home.lat, cont(home.lon), M.R.insideBounds), from = [home.lat, home.lon];
        ok(f.at && M.maps.openWater(f.at[0], cont(f.at[1]), 0) && M.R.insideBounds(f.at[0], f.at[1]), 'on water, inside the theatre', f.at);
        ok(f.at && (!ring || km(f.at, from) <= km(ring, from) + 0.5), 'no further from its base than the 10 nm ring', { at: f.at, km: f.at && km(f.at, from), ring: ring && km(ring, from) });
        measure('force to sea: km from its base', f.at && km(f.at, from));
    });
    // (Another force opened: the unit search starts empty; the same one again keeps it.)
    await t('the unit search is cleared when another force is opened', () => {
        const other = C().forces.find(f => f !== force() && f.type !== 'Ground');
        select('force', force()); typeKey('unitQuery', 'abc');
        select('force', force());
        ok(M.S.unitQuery === 'abc', 'the same force again: kept', M.S.unitQuery);
        select('force', other);
        const box = q1('[data-key="unitQuery"]');
        ok(M.S.unitQuery === '' && (!box || box.value === ''), 'another force: empty', { query: M.S.unitQuery, box: box && box.value });
    });
    await path('a force renamed', () => { select('force', force()); setKey('name', 'Test force'); }, j => ok(j.forces.some(x => x.name === 'Test force'), 'the name'));
    await path('a force\'s base', () => { select('force', force()); const v = otherOption('base'); if (!v) throw new Error('no other base'); setKey('base', v); });
    await path('a force\'s flag', () => { select('force', force()); const v = otherOption('nation'); if (!v) throw new Error('no other flag'); setKey('nation', v); });
    const units = inPort.units.length;
    await path('a ship added from the game\'s list (the picker)', () => {
        select('force', force());
        const u = M.R.allUnits().find(x => x.kind === 'ship' && M.R.inService(x));
        typeKey('unitQuery', u.name);
        const row = body().querySelector(`#unitResults [data-addunit="${F.CSS.escape(u.id)}"]`);
        if (!row) throw new Error(`the picker did not find ${u.name}`);
        row.click();
    }, j => ok(j.forces.find(x => x.name === name).units.length === units + 1, 'one class more'));
    await t('the picker searches by type and the year', () => {
        select('force', force());
        const types = [...q1('select[data-key="unitType"]').options].map(o => o.value).filter(Boolean);
        ok(types.length > 3, 'it offers the ship types', types);
        setKey('unitType', types[0]);
        const rows = [...body().querySelectorAll('#unitResults [data-addunit]')];
        ok(rows.length > 0 && rows.every(r => M.R.unitInfo(r.dataset.addunit).type === types[0] && M.R.unitInfo(r.dataset.addunit).kind === 'ship'), 'it lists ships of that type only');
        ok(rows.every(r => M.R.inService(M.R.unitInfo(r.dataset.addunit))), 'in service at the start only');
        press('[data-tick="anyYear"]');
        const all = body().querySelectorAll('#unitResults [data-addunit]').length;
        ok(all >= rows.length, 'every year shows as many or more', [rows.length, all]);
        const air = C().forces.find(f => f.type === 'Air');
        if (air) { select('force', air); typeKey('unitQuery', 'a'); const r = [...body().querySelectorAll('#unitResults [data-addunit]')]; ok(r.length && r.every(x => M.R.unitInfo(x.dataset.addunit).kind === 'air'), 'a squadron picks aircraft only'); }
    });
    await path('a class counted', () => { select('force', force()); setKey('count:0', '9'); }, j => ok(/ x9$/.test(j.forces.find(x => x.name === name).units[0]), 'nine of them', j.forces.find(x => x.name === name).units[0]));
    await path('ships named', () => { select('force', force()); setKey('names:0', 'Alpha; Bravo'); }, j => ok(/ named Alpha; Bravo$/.test(j.forces.find(x => x.name === name).units[0]), 'the names', j.forces.find(x => x.name === name).units[0]));
    await path('a class taken off', () => { select('force', force()); press('[data-unitremove="0"]'); }, j => ok(j.forces.find(x => x.name === name).units.length === units - 1, 'one class fewer'));
    const home = M.model.base(inPort.base);
    await path('a new force at a base (Bases window)', () => { select('base', home); press('[data-newforce]'); },
        j => { const f = j.forces[j.forces.length - 1]; ok(f.base === home.id && f.side === home.side && f.type === 'Surface' && f.units.length === 0, 'it is at that base, empty', f); ok(M.S.tool === 'forces', 'and the forces window shows it'); });
    await path('a force deleted', () => { select('force', force()); press('[data-delete]'); }, j => ok(!j.forces.some(x => x.name === name), 'it is gone'));
    await refused('a force renamed to another\'s name', () => { select('force', force()); setKey('name', C().forces.find(f => f !== inPort).name); }, 'Another force is called');
    const isPatrol = u => /^patrols(: |$)/.test(u);
    const named = C().forces.find(f => R.usedBy(f.name, f).filter(u => !isPatrol(u)).length);
    if (named) {
        await refused('a force the campaign names renamed', () => { select('force', named); setKey('name', 'Renamed away'); }, 'keep its name.');
        await refused('a force the campaign names deleted', () => { select('force', named); press('[data-delete]'); }, 'is still named by');
    } else skip('a force the campaign names', 'none');
    // (A force only its patrol route names: the route goes with it, renamed or deleted, in the same undo step.)
    const patrolled = uniqueName(C().forces, f => { const u = R.usedBy(f.name, f); return u.length && u.every(isPatrol) && !R.whyNotRemoved('force', f); });
    if (patrolled) {
        const was = patrolled.name, routes = (C().patrols || []).filter(r => r.force === was).length;
        await path('a patrolled force renamed takes its route along', () => { select('force', patrolled); setKey('name', 'Renamed patrol'); },
            j => ok(j.patrols.filter(r => r.force === 'Renamed patrol').length === routes && !j.patrols.some(r => r.force === was), 'its route names it by its new name', j.patrols.map(r => r.force)));
        await path('a patrolled force deleted takes its route away', () => { select('force', patrolled); press('[data-delete]'); },
            j => ok(!(j.patrols || []).some(r => r.force === patrolled.name), 'no route names it', (j.patrols || []).map(r => r.force)));
    } else skip('a patrolled force renamed or deleted', 'no force only a route names');
    await refused('a ship dragged onto land', () => { tool('forces'); M.S.forceTab = 'port'; M.S.openPanel(); const h = hexAt(plainHex()); dragRow(rowFor('data-force', name), h[0], h[1], 30); }, 'can\'t sit on land');
    const enemyPort = C().bases.find(b => b.side !== inPort.side && b.kind !== 'AirBase' && !C().bases.some(o => o !== b && km([o.lat, o.lon], [b.lat, b.lon]) < 40));
    if (enemyPort) await refused('a ship dragged onto the enemy\'s port', () => { tool('forces'); M.S.forceTab = 'port'; M.S.openPanel(); dragRow(rowFor('data-force', name), enemyPort.lat, enemyPort.lon, 60); }, 'can\'t dock at the other side\'s');
    const squadron = uniqueName(C().forces, f => f.type === 'Air');
    if (squadron) await refused('a squadron dragged to sea', () => { tool('forces'); M.S.forceTab = 'air'; M.S.openPanel(); dragRow(rowFor('data-force', squadron.name), sea[0], sea[1], 30); }, 'is a squadron: drop it on a base.');
    await refused('a class counted below its names', () => {
        const f = C().forces.find(x => x.type === 'Surface' && x.units.some(u => R.shipsOf(u).length > 1));
        if (!f) throw new Error('2 of them are named: no such force here');
        select('force', f);
        const row = f.units.findIndex(u => R.shipsOf(u).length > 1);
        setKey(`count:${row}`, '1');
    }, 'of them are named: take names off first.');
    await refused('two ships of a class given one name', () => { select('force', force()); setKey('names:0', 'Twin; Twin'); }, 'Twin is already named');
    const spoken = C().forces.find(f => (f.units || []).some(u => R.shipsOf(u).some(R.shipSpoken)));
    if (spoken) await refused('a ship the stand-ins name taken off', () => { select('force', spoken); press(`[data-unitremove="${spoken.units.findIndex(u => R.shipsOf(u).some(R.shipSpoken))}"]`); }, 'keep her.');
    else skip('a ship the stand-ins name taken off', 'none');
    const landing = (C().invasions || []).map(i => C().forces.find(f => f.name === i.landing)).find(f => f && f.type === 'Surface');
    if (landing) await refused('a landing force put in port', () => { select('force', landing); setKey('starts', 'port'); }, 'is landing in an invasion: it starts at sea.');
    else skip('a landing force put in port', 'no landing');
}

// ==== Fleets: their name, base and depot, new and deleted, the sectors each holds (ValidateSectors) ====
async function fleetsTests() {
    const fleets = C().fleets || [];
    if (!fleets.length) return skip('fleets', 'none in this campaign');
    const f = fleets.find(x => C().bases.filter(b => b.side === x.side && b.kind !== 'AirBase').length > 1), fid = f.id, fleet = () => C().fleets.find(x => x.id === fid);
    const open = () => { tool('sectors'); M.S.sideTab = C().sides.findIndex(s => s.id === f.side); M.S.openPanel(); if (!(M.S.selected && M.S.selected.ref === fleet())) press(`[data-fleet="${F.CSS.escape(fid)}"]`); };
    await path('a fleet renamed (its card)', () => { open(); setKey('fleet.name', 'Test fleet'); }, j => ok(j.fleets.find(x => x.id === fid).name === 'Test fleet', 'the name'));
    await path('a fleet\'s base', () => { open(); setKey('fleet.base', otherOption('fleet.base')); });
    const depots = C().bases.filter(b => b.depot && b.side === f.side);
    if (depots.length > (f.depot ? 1 : 0)) await path('a fleet\'s depot', () => { open(); setKey('fleet.depot', otherOption('fleet.depot')); });
    else skip('a fleet\'s depot', 'no other depot of its side');
    await refused('a fleet renamed to nothing', () => { open(); setKey('fleet.name', ' '); }, 'It needs a name.');
    // (The window offers only what fits; a value from elsewhere, put in by hand, is still refused.)
    const field = C().bases.find(b => b.kind === 'AirBase' && b.side === f.side) || C().bases.find(b => b.side !== f.side);
    await refused('a fleet based at an airfield or the enemy\'s port', () => { open(); const s = q1('[data-key="fleet.base"]'); s.append(new F.Option('x', field.id)); setKey('fleet.base', field.id); }, 'A fleet\'s base is a port or naval base of its side.');
    const notDepot = C().bases.find(b => !b.depot && b.side === f.side);
    await refused('a fleet supplied from a base that is no depot', () => { open(); const s = q1('[data-key="fleet.depot"]'); s.append(new F.Option('x', notDepot.id)); setKey('fleet.depot', notDepot.id); }, 'A fleet\'s depot is a depot of its side.');
    await t('a fleet\'s window offers only its side\'s depots', () => {
        open();
        const wrong = [...q1('[data-key="fleet.depot"]').options].filter(o => o.value && !(M.model.base(o.value).depot && M.model.base(o.value).side === f.side)).map(o => o.textContent);
        ok(!wrong.length, 'only depots of its side', wrong);
    });
    await fleetSectorTests();
}

// ==== Land units and corps ====
async function landTests() {
    const L = M.L, R = M.R, ix = () => M.model.index();
    if (!C().landWar) return skip('land', 'no land war');
    const unit = uniqueName(L.placed(), u => u.corps && ix().corps.has(u.corps) && ix().corps.get(u.corps).divisions.length > 1) || uniqueName(L.placed());
    const sideNo = M.model.sideNo(unit.side), to = plainHex(unit.at, sideNo), at0 = unit.at.slice(), want = L.written(to);
    const rowOfUnit = () => { const c = ix().corps.get(unit.corps); return rowFor('data-division', `${c.id}:${c.divisions.indexOf(unit)}`); };
    await path('a land unit moved (dropDivision)', () => M.land.dropDivision(unit, want[0], want[1]), j => ok(JSON.stringify(unit.at) === JSON.stringify(want), 'it stands on the hex\'s centre', unit.at));
    await path('a land unit dragged from its corps\' list', () => { select('division', unit); dragRow(rowOfUnit(), want[0], want[1], 40); },
        () => { ok(JSON.stringify(unit.at) === JSON.stringify(want), 'it stands on the hex\'s centre', unit.at); ok(km(unit.at, hexAt(to)) <= ON_CENTRE_KM, `within ${ON_CENTRE_KM} km of the centre`); });
    await path('a land unit dragged on the globe', () => { tool('land'); dragMap(L.unitPlace(unit), want, 40); }, () => ok(JSON.stringify(unit.at) === JSON.stringify(want), 'it stands on the hex\'s centre', [unit.at, want]));
    const sea = seaPoint();
    await refused('a land unit dragged to sea', () => { select('division', unit); dragRow(rowOfUnit(), sea[0], sea[1], 30); }, `${unit.name} needs land in the war: not the sea or neutral ground.`);
    await path('a new division where the globe is clicked', () => { tool('land'); press('[data-act="newDivision"]'); clickMap(want[0], want[1], 40); }, () => {
        const made = ix().divisions.find(d => d.name === 'New division');
        ok(made && JSON.stringify(made.at) === JSON.stringify(want), 'it stands on the hex\'s centre', made && made.at);
        ok(made && M.model.sideNo(made.side) === land().owner[to], 'it takes the side of the land');
        ok(made && (C().divisionTemplates || []).some(t => t.nation === made.nation && t.type === made.type) || !(C().divisionTemplates || []).length, 'its nation and type are a template the campaign has', made);
    });
    await path('a land unit deleted (its window)', () => { select('division', unit); press('[data-act="deleteDivision"]'); }, () => ok(!ix().divisions.includes(unit), 'it is gone'));
    await path('a land unit deleted with the Delete key', () => { tool('land'); select('division', unit); key('Delete'); }, () => ok(!ix().divisions.includes(unit), 'it is gone'));
    await path('a land unit renamed', () => { select('division', unit); setKey('d.name', 'Test division'); }, () => ok(unit.name === 'Test division', 'the name'));
    await path('a land unit\'s strength', () => { select('division', unit); setKey('d.strength', '55'); }, () => ok(unit.strength === 55, 'the strength'));
    await path('a land unit made a brigade (tick)', () => { select('division', unit); press('[data-tick="brigade"]'); });
    for (const [k, word] of [['d.nation', 'nation'], ['d.type', 'type'], ['d.corps', 'corps'], ['d.side', 'side']]) {
        select('division', unit);
        const v = otherOption(k);
        M.S.setTool(null);
        if (!v) { skip(`a land unit's ${word}`, 'the window offers no other'); continue; }
        await path(`a land unit's ${word}`, () => { select('division', unit); setKey(k, v); },
            () => ok(!(C().divisionTemplates || []).length || (C().divisionTemplates || []).some(t => t.nation === unit.nation && t.type === unit.type), 'its nation and type stay a template the campaign has', [unit.nation, unit.type]));
    }
    await refused('a land unit\'s strength of 250', () => { select('division', unit); setKey('d.strength', '250'); }, 'Strength is above 0, at most 100.');
    const other = ix().divisions.find(d => d !== unit);
    await refused('a land unit given another\'s name', () => { select('division', unit); setKey('d.name', other.name); }, `Another unit is called ${other.name}.`);
    const enemyCorps = [...ix().corps.values()].find(c => c.side !== unit.side);
    if (enemyCorps) await refused('a land unit put in the other side\'s corps', () => { select('division', unit); const s = q1('[data-key="d.corps"]'); s.append(new F.Option('x', enemyCorps.id)); setKey('d.corps', enemyCorps.id); }, 'A unit\'s corps is a corps of its side.');
    await path('a new corps from a unit\'s window, the unit in it', () => {
        select('division', unit); press('[data-act="newCorps"]');
        setKey('form.name', 'TEST CORPS'); press('[data-act="makeCorps"]');
    }, () => { const c = (C().landWar.corps || []).find(x => x.name === 'TEST CORPS'); ok(c && unit.corps === c.id, 'the corps is made and the unit is in it', c); });
    await refused('a new corps with no name', () => { select('division', unit); press('[data-act="newCorps"]'); setKey('form.name', ' '); press('[data-act="makeCorps"]'); }, 'It needs a name.');
    const corps = ix().corps.get(unit.corps);
    if (corps) {
        const c = corps.corps;
        await path('a corps renamed', () => { select('corps', c); setKey('c.name', 'Test corps'); }, () => ok(c.name === 'Test corps', 'the name'));
        await path('a corps\' parent', () => { select('corps', c); setKey('c.parent', 'Test army'); }, () => ok(c.parent === 'Test army', 'the parent'));
        await path('a corps\' echelon', () => { select('corps', c); setKey('c.echelon', c.echelon === 'army' ? 'corps' : 'army'); });
        // ((Campaign editor 1.1, P2d part 1; the design page landwar.html, part E) A corps' "support" tick: true when on, the key out when off.)
        const hadSupport = !!c.support;
        await path('a corps\' support tick', () => { select('corps', c); press('[data-tick="support"]'); },
            () => ok(hadSupport ? !Object.prototype.hasOwnProperty.call(c, 'support') : c.support === true, hadSupport ? 'the key out' : '"support": true', c));
        await t('a corps with units can\'t be deleted', () => {
            select('corps', c);
            const tile = [...body().querySelectorAll('.tile')].find(x => x.textContent === 'Delete corps');
            ok(tile && tile.classList.contains('off') && tile.title === M.R.corpsRemoveRefused(c), 'its Delete tile is greyed, the reason its tooltip', tile && tile.title);
        });
        await refused('a corps with units deleted with the Delete key', () => { tool('land'); select('corps', c); key('Delete'); }, `${c.name} still has`);
        await t('a new empty corps deleted', () => {
            tool('land'); press('[data-act="newCorps"]'); setKey('form.name', 'EMPTY CORPS'); press('[data-act="makeCorps"]');
            const made = C().landWar.corps.find(x => x.name === 'EMPTY CORPS'), before = json(), depth = M.model.depth();
            ok(made && M.S.selected && M.S.selected.ref === made, 'the new corps is made and chosen');
            press('[data-act="deleteCorps"]');
            ok(!C().landWar.corps.some(x => x.name === 'EMPTY CORPS') && M.model.depth() === depth + 1, 'it is gone, one undo step');
            M.model.undo();
            sameText(json(), before, 'undo gives it back exactly');
        });
    } else skip('corps', 'the unit has no corps');
    const supportCorps = (C().landWar.corps || []).find(x => x && x.support === true);
    if (supportCorps) {
        await t('a support corps shows its tick on, in the design page\'s words', () => {
            select('corps', supportCorps);
            const tk = q1('[data-tick="support"]');
            ok(tk && tk.classList.contains('on') && /^Support: no field army \(airborne, marines, special forces\)$/.test(tk.textContent), 'ticked', tk && tk.textContent);
        });
        await path('a support corps ticked off: its "support" key goes', () => { select('corps', supportCorps); press('[data-tick="support"]'); },
            () => ok(!Object.prototype.hasOwnProperty.call(supportCorps, 'support'), 'no "support" key', supportCorps));
    } else skip('a support corps', 'none in this campaign');
    await t('every land unit stands on a hex centre', () => {
        const off = L.placed().filter(d => { const c = L.unitCell(d); return c < 0 || km(L.unitPlace(d), hexAt(c)) > ON_CENTRE_KM; });
        ok(!off.length, 'every placed unit is drawn on its hex\'s centre', off.map(d => d.name).slice(0, 8));
    });
    void at0;
}

// ==== Railways ====
function lineFacts() {
    const L = M.L;
    return L.drawnLines().lines.map(l => {
        const hexes = [];
        for (const [a, b] of l.pairs) { const part = L.trackChain(L.node(a), L.node(b)); hexes.push(...(hexes.length ? part.slice(1) : part)); }
        const set = new Set(hexes);
        const stations = L.nodes().filter(n => !n.bend && (l.pairs.flat().includes(n.id) || set.has(L.nodeCell(n))));
        return { points: l.points, pairs: l.pairs, hexes, set, stations, name: `${(L.node(l.pairs[0][0]) || {}).name} to ${(L.node(l.pairs[l.pairs.length - 1][1]) || {}).name}` };
    });
}

// The track as the page draws it: through every station on it (0.1 km), on the hex centres away from them, every hex visited, no tear.
function trackHolds(lines, label) {
    const L = M.L, missed = [], strung = [], offCentre = [], tears = [];
    for (const line of lines) {
        for (const n of line.stations) { const d = kmToLine(L.nodePlace(n), line.points); if (d > ON_LINE_KM) missed.push(`${n.name} ${d.toFixed(2)} km off ${line.name}`); }
        for (const k of M.model.index().cities) if (line.set.has(L.cellOf(k.lat, k.lon))) { const d = kmToLine([k.lat, cont(k.lon)], line.points); if (d > ON_LINE_KM) missed.push(`city ${k.name} ${d.toFixed(2)} km off ${line.name}`); }
        const pinned = new Set();
        line.hexes.forEach((c, i) => { if (L.placeInHex(c) || line.stations.some(n => L.nodeCell(n) === c) || i === 0 || i === line.hexes.length - 1) for (let k = -6; k <= 6; k++) pinned.add(i + k); });
        line.hexes.forEach((c, i) => {
            const d = kmToLine(hexAt(c), line.points);
            if (d > VISITS_HEX_KM) strung.push(`${line.name} misses a hex by ${d.toFixed(1)} km`);
            else if (!pinned.has(i) && d > CENTRE_KM) offCentre.push(`${line.name} ${d.toFixed(1)} km off a centre`);
        });
        for (let i = 1; i < line.points.length; i++) if (km(line.points[i - 1], line.points[i]) > 55 || Math.abs(cont(line.points[i - 1][1]) - cont(line.points[i][1])) > 90) { tears.push(line.name); break; }
    }
    ok(lines.length > 0, `${label}: there is track to measure`);
    ok(!missed.length, `${label}: no track misses a station or city on it by more than ${ON_LINE_KM} km`, `${missed.length}: ${missed.slice(0, 10).join('; ')}`);
    ok(!strung.length, `${label}: a track visits every hex of its chain, within ${VISITS_HEX_KM} km`, `${strung.length}: ${strung.slice(0, 8).join('; ')}`);
    ok(!offCentre.length, `${label}: away from stations a track runs on the hex centres, within ${CENTRE_KM} km`, `${offCentre.length}: ${offCentre.slice(0, 8).join('; ')}`);
    ok(!tears.length, `${label}: no track is torn`, tears.slice(0, 8));
}

async function railTests() {
    const L = M.L, R = M.R;
    if (!C().landWar || !C().landWar.rail) return skip('rail', 'no railway');
    await t('the campaign\'s own track', () => {
        trackHolds(lineFacts(), 'as loaded');
        const notAdjacent = [];
        for (const [a, b] of L.links()) { const chain = L.trackChain(L.node(a), L.node(b)); if (chain) for (let i = 1; i < chain.length; i++) if (!land().neighbours[chain[i - 1]].includes(chain[i])) notAdjacent.push(`${a}-${b}`); }
        ok(!notAdjacent.length, 'a link is a chain of neighbouring hexes', notAdjacent.slice(0, 8));
        const doubles = L.nodes().filter((n, i, all) => all.findIndex(m => L.nodeCell(m) === L.nodeCell(n)) !== i);
        ok(!doubles.length, 'one node a hex', doubles.map(n => n.name).slice(0, 8));
        const bends = L.nodes().filter(n => n.bend && km(L.nodePlace(n), hexAt(L.nodeCell(n))) > ON_CENTRE_KM);
        ok(!bends.length, 'every waypoint stands on its hex\'s centre', bends.map(n => n.id).slice(0, 8));
    });
    const linked = uniqueName(L.nodes().filter(n => !n.bend && L.links().some(l => l.includes(n.id)) && !R.nodeRemoveRefused(n))), id = linked.id;
    const free = plainHex(L.nodePlace(linked), land().owner[L.nodeCell(linked)]);
    const city = keyCitiesFree().find(k => !L.railHexes().has(L.cellOf(k.lat, k.lon)));
    if (city) await path('a new station on a key city (click)', () => { tool('rail'); press('[data-act="station"]'); clickMap(city.lat, city.lon, 40); }, () => {
        const made = L.nodes().find(n => n.name === city.name);
        ok(made && !made.bend, 'a station of the city\'s name', made);
        ok(made && km(L.nodePlace(made), [city.lat, city.lon]) <= ON_LINE_KM, 'it stands at the city');
        ok(made && M.S.selected && M.S.selected.ref === made, 'its window is open');
    });
    else skip('a new station on a key city', 'every city has a station');
    await path('a new station on plain land (click)', () => { tool('rail'); press('[data-act="station"]'); const h = hexAt(free); clickMap(h[0], h[1], 40); },
        () => { const made = L.nodes().find(n => n.name === 'New station'); ok(made && L.nodeCell(made) === free && !made.bend, 'a station on that hex', made); });
    await refused('a new station on a hex that has one', () => { tool('rail'); press('[data-act="station"]'); const p = L.nodePlace(linked); clickMap(p[0], p[1], 40); }, `That hex already has a node: ${linked.name}.`);
    await path('a station dragged on the globe', () => { tool('rail'); dragMap(L.nodePlace(linked), hexAt(free), 40); }, () => ok(L.nodeCell(linked) === free, 'it stands on the hex it was dropped on', [L.nodeCell(linked), free]));
    await path('a station dragged from the list', () => { tool('rail'); dragRow(rowFor('data-node', id), ...hexAt(free), 40); }, () => ok(L.nodeCell(linked) === free, 'it stands on that hex'));
    const otherNode = L.nodes().find(n => !n.bend && n !== linked);
    await refused('a station dragged onto another\'s hex', () => { tool('rail'); dragRow(rowFor('data-node', id), ...L.nodePlace(otherNode), 40); }, 'That hex already has a node: one node a hex.');
    await path('a station renamed', () => { select('node', linked); setKey('n.name', 'Test node'); }, () => ok(linked.name === 'Test node', 'the name'));
    const linkCount = L.links().filter(l => l.includes(id)).length;
    await path('a station\'s id, its links with it', () => { select('node', linked); setKey('n.id', 'renamed_node'); },
        () => { ok(linked.id === 'renamed_node' && L.links().filter(l => l.includes('renamed_node')).length === linkCount && !L.links().some(l => l.includes(id)), 'every link names the new id'); });
    await refused('a station\'s id with a space', () => { select('node', linked); setKey('n.id', 'a b'); }, 'An id has letters, digits, _ and - only.');
    await refused('a station\'s id taken', () => { select('node', linked); setKey('n.id', otherNode.id); }, `The id ${otherNode.id} is taken.`);
    await path('a station\'s country', () => { select('node', linked); const v = otherOption('n.country'); if (!v) throw new Error('no other country'); setKey('n.country', v); });
    await path('a station\'s theatre', () => { select('node', linked); setKey('n.theatre', 'Test theatre'); });
    await path('a station\'s base', () => { select('node', linked); setKey('n.baseId', otherOption('n.baseId')); });
    await path('a station a source of supply (tick)', () => { select('node', linked); press('[data-tick="source"]'); });
    const plainNode = L.nodes().find(n => !n.bend && !L.portOnHex(n) && n.kind !== 'port');
    if (plainNode) await path('a station ticked a port', () => { select('node', plainNode); press('[data-tick="port"]'); }, () => ok(plainNode.kind === 'port', 'its kind is port'));
    const depot = L.nodes().find(n => !n.bend && (n.kind === 'depot' || n.kind === 'junction') && !L.portOnHex(n));
    if (depot) await t('a rail depot ticked a port and back is a depot again', () => {
        const was = depot.kind;
        select('node', depot); press('[data-tick="port"]');
        ok(depot.kind === 'port', 'a port');
        select('node', depot); press('[data-tick="port"]');
        ok(depot.kind === was, `a ${was} again`, depot.kind);
    });
    else skip('a rail depot ticked a port and back', 'no depot or junction node');
    // ((Campaign editor 1.1, P2d part 1; the design page landwar.html, part E) A station's Kind: the loader's four (RailNodeDefinition.Kinds), the
    // game's city when left out; Port is the Port tick's own; the Key city tick (a key city on the hex) stays apart from it.)
    const kindNode = L.nodes().find(n => !n.bend && !L.portOnHex(n) && n.kind !== 'depot' && n.kind !== 'port');
    if (kindNode) {
        await t('a station\'s Kind: the game\'s four, its own chosen, the line under it', () => {
            select('node', kindNode);
            const s = q1('select[data-key="n.kind"]');
            ok(s && JSON.stringify([...s.options].map(o => o.value)) === JSON.stringify(M.vocab.railNodeKinds) && JSON.stringify([...s.options].map(o => o.textContent)) === '["City","Junction","Port","Depot"]', 'City, Junction, Port, Depot', s && [...s.options].map(o => o.value));
            ok(s.value === (kindNode.kind == null ? 'city' : kindNode.kind), 'its own kind (city when left out)', [s.value, kindNode.kind]);
            ok(body().textContent.includes('City, junction, port or depot (the game\'s: city). Junctions, depots and any station where three or more tracks meet are targets.'), 'the line under it (LandRail.IsTarget :390-391)');
            // (The key city's tick is "Key city", apart from the Kind's "City".)
            ok(q1('[data-tick="city"]') && q1('[data-tick="city"]').textContent.trim() === 'Key city', 'the tick beside Port says "Key city"', q1('[data-tick="city"]') && q1('[data-tick="city"]').textContent);
        });
        await path('a station made a depot by its Kind; no key city made or taken', () => { select('node', kindNode); setKey('n.kind', 'depot'); }, j => {
            ok(kindNode.kind === 'depot', 'kind depot', kindNode.kind);
            ok(JSON.stringify(j.keyCities) === JSON.stringify(JSON.parse(baseline).keyCities), 'the key cities as they were');
        });
        await t('a station made a port by its Kind is the Port tick\'s: ticked off, its kind before again', () => {
            const was = kindNode.kind;
            select('node', kindNode); setKey('n.kind', 'port');
            ok(kindNode.kind === 'port' && q1('[data-tick="port"]').classList.contains('on'), 'a port, its Port tick on');
            select('node', kindNode); press('[data-tick="port"]');
            ok(kindNode.kind === (was == null ? 'city' : was), `a ${was == null ? 'city' : was} again`, kindNode.kind);
        });
    } else skip('a station\'s Kind', 'no plain station');
    const portKind = L.nodes().find(n => !n.bend && L.portOnHex(n) && n.kind !== 'junction');
    if (portKind) await path('a station on a port\'s hex made a junction: written, its Port tick still on (the port on its hex)', () => { select('node', portKind); setKey('n.kind', 'junction'); },
        () => { ok(portKind.kind === 'junction', 'kind junction'); select('node', portKind); ok(q1('[data-tick="port"]').classList.contains('on'), 'Port ticked'); });
    const portNode = L.nodes().find(n => L.portOnHex(n));
    if (portNode) await refused('a station on a port\'s hex ticked off the port', () => { select('node', portNode); press('[data-tick="port"]'); }, `A port stands on ${portNode.name}'s hex: it stays a port.`);
    const cityNode = L.nodes().find(n => L.cityOnHex(n) && !R.cityRemoveRefused(L.cityOfHex(n)));
    if (cityNode) {
        const cityName = L.cityOfHex(cityNode).name;
        await path('a station\'s Key city ticked off takes its key city', () => { select('node', cityNode); press('[data-tick="city"]'); }, () => ok(!M.model.index().cities.some(k => k.name === cityName), 'the key city is gone'));
        await path('and ticked on again brings it back whole', () => { select('node', cityNode); press('[data-tick="city"]'); press('[data-tick="city"]'); },
            () => ok(M.model.index().cities.some(k => k.name === cityName), 'the key city is back'), { steps: 2 });
    } else skip('Key city tick', 'no node on a key city');
    const end = (C().landWar.ends || []).find(e => e && e.rule === 'capital'), capitalNode = end && L.nodes().find(n => L.cityOnHex(n) && L.cityOfHex(n).name === end.city);
    if (capitalNode) await refused('a capital\'s Key city ticked off', () => { select('node', capitalNode); press('[data-tick="city"]'); }, `is the capital of the war end ${end.name}: keep it.`);
    else skip('a capital\'s Key city ticked off', 'no capital war end on a node');
    await path('a station deleted (its window), its links with it', () => { select('node', linked); press('[data-act="deleteNode"]'); }, () => ok(!L.node(id) && !L.links().some(l => l.includes(id)), 'it and its links are gone'));
    await path('a station deleted with the Delete key', () => { tool('rail'); select('node', linked); key('Delete'); }, () => ok(!L.node(id), 'it is gone'));
    await path('a line lifted from a station\'s window', () => { select('node', linked); body().querySelector('[data-act="unlink"]').click(); }, () => ok(L.links().filter(l => l.includes(id)).length === linkCount - 1, 'one link fewer'));
    const crossing = L.crossings()[0];
    if (crossing) await refused('a sea crossing\'s end deleted', () => { select('node', L.node(crossing.a)); M.land.removeNode(L.node(crossing.a)); }, `is an end of the crossing ${crossing.name}.`);
    const place = L.unlinkedPlaces()[0];
    if (place) await path('a key city or port with no station made one', () => { tool('rail'); body().querySelector(`[data-act="place"][data-arg="${F.CSS.escape(place.name)}"]`).click(); press('[data-act="makePlace"]'); },
        () => ok(L.nodes().some(n => n.name === place.name && !n.bend), 'the station is there'));

    // Laying track: city, plain land, city, as a person clicks it.
    const pairOf = () => {
        const freeCities = keyCitiesFree().filter(k => !L.railHexes().has(L.cellOf(k.lat, k.lon)));
        let pair = null, best = 1e9;
        for (const a of freeCities) for (const b of freeCities) { const d = km([a.lat, a.lon], [b.lat, b.lon]); if (a !== b && d > 150 && d < best && land().owner[L.cellOf(a.lat, a.lon)] && land().owner[L.cellOf(a.lat, a.lon)] === land().owner[L.cellOf(b.lat, b.lon)]) { best = d; pair = [a, b]; } }
        if (!pair) return null;
        const half = [(pair[0].lat + pair[1].lat) / 2, (cont(pair[0].lon) + cont(pair[1].lon)) / 2];
        return { a: pair[0], b: pair[1], middle: plainHex(half) };
    };
    const lay = pairOf();
    if (lay) {
        const layTrack = () => { tool('rail'); press('[data-act="line"]'); clickMap(lay.a.lat, lay.a.lon, 40); clickMap(...hexAt(lay.middle), 40); clickMap(lay.b.lat, lay.b.lon, 40); key('Escape'); };
        await path('track laid: city, plain land, city', layTrack, () => {
            const a = L.nodes().find(n => n.name === lay.a.name), b = L.nodes().find(n => n.name === lay.b.name), mid = L.nodes().find(n => n.bend && L.nodeCell(n) === lay.middle);
            ok(a && !a.bend && b && !b.bend, 'each city made a station');
            ok(mid && km(L.nodePlace(mid), hexAt(lay.middle)) <= ON_CENTRE_KM && km([mid.lat, mid.lon], hexAt(lay.middle)) <= ON_CENTRE_KM, 'plain land made a waypoint on the hex\'s centre', mid);
            ok(a && mid && b && L.linked(a.id, mid.id) && L.linked(mid.id, b.id), 'the clicks are joined');
            ok(a && L.tagsOf(a).includes('station') && L.onTrack(a), 'the city is a station on the track');
            const line = lineFacts().filter(l => a && l.pairs.flat().includes(a.id));
            trackHolds(line, 'the new track');
        }, { steps: 3 });
        await path('track lifted where it is clicked', () => {
            layTrack();
            const before = L.links().length, seg = L.drawnLines().segments.find(s => s.pairs.flat().includes(L.nodes().find(n => n.name === lay.a.name).id));
            const mid = seg.points[seg.points.length >> 1];
            press('[data-act="erase"]');
            clickMap(mid[0], mid[1], 40);
            key('Escape');
            ok(L.links().length < before, 'its links go', [before, L.links().length]);
        }, () => ok(!L.nodes().some(n => n.bend && L.nodeCell(n) === lay.middle), 'its waypoint goes with it'), { steps: 4 });
        await t('a waypoint made a station', () => {
            layTrack();
            const mid = L.nodes().find(n => n.bend && L.nodeCell(n) === lay.middle);
            select('node', mid);
            typeKey('stationName', 'Test station');
            press('[data-act="makeStation"]');
            ok(!mid.bend && mid.name === 'Test station', 'it is a station now', mid);
            trackHolds(lineFacts().filter(l => l.pairs.flat().includes(mid.id)), 'through the new station');
        });
    } else skip('track laid', 'no two free cities of a side 150 km apart');
    await refused('track laid off the land in the war', () => { tool('rail'); press('[data-act="line"]'); const s = seaPoint(); clickMap(s[0], s[1], 40); }, 'Track runs on land in the war: not the sea or neutral ground.');
}

// ==== The front brush, with units following ====
function stroke(cells, side, size) {
    tool('front');
    M.S.brushSide = side; M.S.brushSize = size;
    const first = hexAt(cells[0]);
    look(first[0], first[1], 20);
    const map = $p('map'), a = screenOf(...first);
    mouse(map, 'mousemove', a[0], a[1], 0);
    mouse(map, 'mousedown', a[0], a[1]);
    for (const c of cells) { const p = screenOf(...hexAt(c)); if (p) mouse(map, 'mousemove', p[0], p[1]); }
    const last = screenOf(...hexAt(cells[cells.length - 1])) || a;
    mouse(map, 'mousemove', last[0] + 2, last[1]);
    mouse(map, 'mouseup', last[0] + 2, last[1], 0);
}
function hopsFrom(sources, pass, limit = 1e9) {
    const l = land(), hops = new Int32Array(l.n).fill(-1), queue = [...sources];
    for (const s of sources) hops[s] = 0;
    for (let q = 0; q < queue.length; q++) {
        if (hops[queue[q]] >= limit) continue;
        for (const n of l.neighbours[queue[q]]) if (hops[n] < 0 && pass(n)) { hops[n] = hops[queue[q]] + 1; queue.push(n); }
    }
    return hops;
}
// A stretch of a side's front with room to work, as the flat page's test found one.
function frontSite(side) {
    const L = M.L, l = land(), other = 3 - side, depth = L.behindFront(side), guarded = new Set(L.garrisonPlaces(side).map(p => p.c)), own = c => l.owner[c] === side;
    const fixed = new Set([...M.model.index().cities, ...C().bases].map(p => L.cellOf(p.lat, p.lon)).filter(c => c >= 0 && l.owner[c] === side));
    for (let h = 0; h < l.n; h++) {
        if (depth[h] !== 0 || l.neighbours[h].length < 6 || guarded.has(h)) continue;
        const enemies = l.neighbours[h].filter(n => l.owner[n] === other);
        if (!enemies.length) continue;
        const reach = hopsFrom([h], own, 10), deep = [];
        for (let i = 0; i < l.n; i++) if (reach[i] >= 3 && depth[i] >= 3 && !guarded.has(i)) deep.push(i);
        const guards = []; for (const c of fixed) if (reach[c] >= 2 && depth[c] >= 2 && guarded.has(c)) guards.push(c);
        if (deep.length < 8 || !guards.length) continue;
        const taken = hopsFrom(enemies, c => l.owner[c] === other, 4), chosen = [];
        for (let i = 0; i < l.n; i++) if (taken[i] >= 0) chosen.push(i);
        if (chosen.length < 12 || !l.neighbours[h].filter(n => l.owner[n] === other).every(n => taken[n] >= 0)) continue;
        return { h, deep, guards, chosen, other };
    }
    return null;
}

async function frontTests() {
    const L = M.L;
    if (!C().landWar || land().none) return skip('front', 'no land war');
    const h = firstFront(1), enemy = land().neighbours[h].find(n => land().owner[n] === 2);
    await path('a stroke of the brush', () => stroke([enemy], 1, 3), () => {
        ok(land().owner[enemy] === 1 && C().landWar.startCells[land().ids[enemy]] === C().sides[0].id, 'the hex is painted, in startCells');
    });
    await t('a stroke and its restoring leave no change (no unit following)', () => {
        M.S.follow = false; M.S.fill = false;
        stroke([enemy], 1, 3);
        stroke([enemy], 0, 5);
        sameText(json(), baseline, 'the campaign is as it was');
        const had = 'startCells' in C().landWar;
        M.model.undo();
        const painted = json();
        ok(land().owner[enemy] === 1 && C().landWar.startCells[land().ids[enemy]] === C().sides[0].id, 'undoing the restoring paints the hex again');
        M.model.undo();
        sameText(json(), baseline, 'undoing both is the campaign as it was');
        ok(('startCells' in C().landWar) === had, 'startCells is there only if it was before');
        // ((P1) Undo and redo give startCells back in its own order: the very text, unsorted.)
        M.model.redo(); sameText(json(), painted, 'redo paints again');
        M.model.redo(); sameText(json(), baseline, 'redo restores again');
    });
    await t('Esc takes a stroke back', () => {
        tool('front'); M.S.brushSide = 1; M.S.brushSize = 3;
        const p = hexAt(enemy);
        look(p[0], p[1], 20);
        const [x, y] = screenOf(...p), map = $p('map');
        mouse(map, 'mousemove', x, y, 0);
        mouse(map, 'mousedown', x, y);
        ok(land().owner[enemy] === 1 && M.front.painting(), 'set up: the hex is painted mid-stroke');
        key('Escape');
        ok(!M.front.painting() && land().owner[enemy] === 2, 'the hex is back');
        ok(json() === baseline && !M.model.canUndo(), 'no change is left');
    });
    await t('a fast stroke skips no hex', () => {
        let from = null, far;
        for (let h2 = 0; h2 < land().n && far === undefined; h2++) {
            if (!M.L.isFront(h2, 2)) continue;
            from = hexAt(h2);
            far = [...land().owner.keys()].find(i => land().owner[i] === 2 && land().base[i] === 2 && km(hexAt(i), from) > 100 && km(hexAt(i), from) < 300);
        }
        if (far === undefined) return skip('a fast stroke', 'no land of the second side 100 to 300 km along from its front');
        tool('front'); M.S.brushSide = 1; M.S.brushSize = 1;
        // (Close in: a mouse event's place is a whole pixel, which far out is kilometres off the hex centre aimed at.)
        look(from[0], from[1], 40);
        const a = screenOf(...from), b = screenOf(...hexAt(far)), map = $p('map');
        mouse(map, 'mousemove', a[0], a[1], 0);
        mouse(map, 'mousedown', a[0], a[1]);
        mouse(map, 'mousemove', b[0], b[1]);
        mouse(map, 'mouseup', b[0], b[1], 0);
        // (Measured on the brush's own flat grid, about the stroke's end.)
        const flat = kmGrid(hexAt(far)), [bx, by] = flat(from), missed = [];
        for (let i = 0; i < land().n; i++) {
            if (land().base[i] !== 2) continue;
            const [px, py] = flat(hexAt(i)), k = Math.max(0, Math.min(1, (px * bx + py * by) / (bx * bx + by * by)));
            if (Math.hypot(px - k * bx, py - k * by) <= 12.5 * 0.85 && land().owner[i] !== 1) missed.push(land().ids[i]);
        }
        ok(!missed.length, 'every hex along it is painted', missed.slice(0, 8));
    });
    const country = land().country[enemy], countryName = land().countries[country];
    await path(`a country given (${countryName})`, () => { tool('front'); M.S.brushSide = 1; M.S.openPanel(); press('[data-act="country"]'); clickMap(...hexAt(enemy), 20); }, () => {
        const left = [...land().country.keys()].filter(i => land().country[i] === country && land().owner[i] !== 1);
        ok(!left.length, `all of ${countryName} is the first side's`, `${left.length} hexes left`);
        ok(!M.S.countryMode, 'and the mode ends');
    });
    await path('hexes painted (paintCells)', () => M.front.paintCells(2, [h], 'test'), () => ok(land().owner[h] === 2, 'painted'));
    for (const how of ['the brush', 'Give a country']) {
        if (how === 'Give a country') break;     // (Give a country's followers ride on the same finish() as the brush; once is enough.)
        await t(`units follow the front (${how})`, () => {
            // ((Campaign editor 1.1, P1) The page's module as it is now: a test before this one that reopened the page leaves the group's
            // own L on the old frame, whose units the new page's model doesn't hold (model.remove found no list for them).)
            const L = M.L;
            const side = 1, site = frontSite(side);
            if (!site) return skip('units follow the front', 'no site with room');
            const { deep, guards, chosen } = site;
            // (Everything near cleared off, so what moves is the test's.)
            for (const d of [...L.placed()]) if (km(d.at, hexAt(site.h)) < 400) M.model.remove(M.model.index().listOf.get(d), d, 'test');
            const spare = L.placed().filter(d => M.model.sideNo(d.side) === side), [onFront, behind, guard] = spare;
            if (!guard) return skip('units follow the front', 'too few units of the side');
            for (const [d, c] of [[onFront, site.h], [behind, deep[0]], [guard, guards[0]]]) M.model.edit(d, 'test', o => { o.at = L.written(c); });
            const atBefore = [onFront, behind, guard].map(d => d.at.join()), depth = M.model.depth(), wrongBefore = new Set(L.placed().filter(L.onEnemyLand));
            stroke(chosen, side, 1);
            ok(!L.isFront(site.h, side), 'set up: the front has left the hex');
            ok(onFront.at.join() !== atBefore[0] && L.isFront(L.unitCell(onFront), side), 'the unit on the front fell back to the new front', onFront.at);
            ok(behind.at.join() !== atBefore[1] && L.isFront(L.unitCell(behind), side), 'the unit behind came up to man it', behind.at);
            ok(guard.at.join() === atBefore[2], 'the garrison stayed');
            ok(!L.placed().some(d => L.onEnemyLand(d) && !wrongBefore.has(d)), 'no unit stands on the enemy\'s land');
            ok([onFront, behind].every(d => km(d.at, hexAt(L.unitCell(d))) <= ON_CENTRE_KM), 'on hex centres');
            ok(M.model.depth() === depth + 1, 'the stroke and the units are one undo step', M.model.depth() - depth);
            M.model.undo();
            ok([onFront, behind, guard].every((d, i) => d.at.join() === atBefore[i]), 'undo puts the units back');
            ok(land().owner[chosen[0]] === site.other, 'and the land');
        });
    }
    await t('with the ticks off, no unit moves', () => {
        const L = M.L, site = frontSite(1);
        if (!site) return skip('ticks off', 'no site');
        tool('front');
        press('[data-tick="follow"]'); press('[data-tick="fill"]');
        ok(!M.S.follow && !M.S.fill, 'set up: both ticks off');
        const before = JSON.stringify(L.placed().map(d => d.at));
        stroke(site.chosen, 1, 1);
        ok(JSON.stringify(L.placed().map(d => d.at)) === before, 'no unit moved');
    });
}

// ==== Notes ====
const notesKey = () => `dcm-editor-notes-${M.model.folder}`;
async function notesTests() {
    const at = hexAt(plainHex()), text = 'A test note';
    await t('a note pinned, read and removed', async () => {
        $p('notesButton').click();
        ok(M.S.noteMode && M.S.layers.notes, 'NOTES turns pinning on');
        clickMap(at[0], at[1], 30);
        const input = $p('noteText');
        ok($p('noteWin').classList.contains('open') && input, 'a click on the globe opens the note box');
        input.value = text;
        input.dispatchEvent(new F.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
        const note = M.notes.notes.find(n => n.text === text);
        ok(note && Math.abs(note.lat - at[0]) < 0.02, 'Enter pins it where the globe was clicked', note);
        ok(json() === baseline && !M.model.canUndo(), 'a note is no change to the campaign');
        ok(JSON.parse(testEnv.store.get(notesKey()) || '[]').some(n => n.text === text), 'it is kept with the campaign in the browser');
        ok(/agent/.test(F.document.querySelector('#notesButton').title), 'on the developers\' host the tooltip names an agent', F.document.querySelector('#notesButton').title);
        $p('notesButton').click();
        M.draw.paint();
        const hit = M.S.hits.find(h => h.kind === 'note' && h.ref === note), box = $p('map').getBoundingClientRect(), map = $p('map');
        ok(hit, 'the pin is drawn');
        mouse(map, 'mousemove', box.left + hit.x, box.top + hit.y, 0);
        mouse(map, 'mousedown', box.left + hit.x, box.top + hit.y);
        mouse(map, 'mouseup', box.left + hit.x, box.top + hit.y, 0);
        ok($p('noteWin').classList.contains('open') && $p('noteBody').textContent.includes(text), 'a click on the pin reads it');
        await openPage(M.model.folder);
        ok(M.notes.notes.some(n => n.text === text), 'the note outlives a reload of the page');
        look(at[0], at[1], 30);
        const hit2 =M.S.hits.find(h => h.kind === 'note' && h.ref.text === text);
        if (hit2) { const b = $p('map').getBoundingClientRect(); mouse($p('map'), 'mousemove', b.left + hit2.x, b.top + hit2.y, 0); mouse($p('map'), 'mousedown', b.left + hit2.x, b.top + hit2.y); mouse($p('map'), 'mouseup', b.left + hit2.x, b.top + hit2.y, 0); }
        const remove = $p('noteRemove');
        ok(remove, 'the note window has REMOVE');
        if (remove) remove.click();
        ok(!M.notes.notes.some(n => n.text === text) && !JSON.parse(testEnv.store.get(notesKey()) || '[]').some(n => n.text === text), 'REMOVE takes it away, in the browser too');
    });
}

// ==== Quicksave and Quickload ====
const slotKey = () => `dcm-editor-quicksave-${M.model.folder}`;
function campaignsTile(act) { if (!$p('campaigns').classList.contains('open')) $p('who').click(); return $p('campaignsBody').querySelector(`[data-act="${act}"]`); }
async function quicksaveTests() {
    const base = C().bases[0];
    await t('Quicksave and Quickload from the Campaigns window', async () => {
        testEnv.store.delete(slotKey());
        const tile = campaignsTile('quicksave');
        ok(tile, 'the Campaigns window has Quicksave');
        tile.click();
        await until(() => testEnv.store.has(slotKey()), 5000, 'nothing was quicksaved');
        const slot = JSON.parse(testEnv.store.get(slotKey()));
        ok(slot.format === 'dcm-campaign-quicksave' && slot.folder === M.model.folder && slot.savedAt, 'the slot says what and when', Object.keys(slot));
        sameText(JSON.stringify(slot.campaign), json(), 'the slot holds the whole campaign');
        ok(M.model.changes() === 0, 'a quicksave is no change to the campaign');
        M.model.edit(base, 'test', o => { o.name = 'Renamed after'; });
        const edited = json();
        $p('campaigns').classList.remove('open');
        campaignsTile('quickload').click();
        sameText(json(), JSON.stringify(slot.campaign), 'Quickload puts the slot\'s campaign in place');
        ok(/^Quickload/.test(M.model.undoLabel()), 'as one undo step', M.model.undoLabel());
        M.model.undo();
        sameText(json(), edited, 'undo brings back what was there');
        M.model.undo();
        sameText(json(), baseline, 'and undo past it the campaign as loaded');
        ok(!M.model.canUndo(), 'with nothing left to undo');
        M.model.redo(); M.model.redo();
        sameText(json(), JSON.stringify(slot.campaign), 'redo twice gives the quickloaded campaign');
        // (After a Quickload the window's own edits still work, and undo past them: the page fixer's findings 1 and 2.)
        select('base', M.model.base(base.id));
        setKey('name', 'After the quickload');
        ok(M.model.base(base.id).name === 'After the quickload', 'a field edits the quickloaded campaign');
        const node = M.L.nodes().find(n => M.L.cityOnHex(n) && !M.R.cityRemoveRefused(M.L.cityOfHex(n)));
        if (node) { select('node', node); press('[data-tick="city"]'); ok(!M.L.cityOnHex(node), 'the Key city tick works after a Quickload'); }
        while (M.model.undo()) { /* */ }
        sameText(json(), baseline, 'undo all the way gives the campaign as loaded');
        testEnv.store.delete(slotKey());
    });
    await t('Quicksave asks before writing over a slot this page did not make', async () => {
        await openPage(M.model.folder);
        const other = JSON.parse(baseline);
        other.name = 'Older work';
        testEnv.store.set(slotKey(), JSON.stringify({ format: 'dcm-campaign-quicksave', version: 1, folder: M.model.folder, savedAt: '2026-01-01T00:00:00Z', campaign: other }));
        campaignsTile('quicksave').click();
        await until(() => $p('dialog').classList.contains('open'), 3000, 'no question came');
        ok(/did not load or make/.test($p('dialogBody').textContent), 'it asks, saying why', $p('dialogBody').textContent);
        $p('dialogBody').querySelector('[data-answer="1"]').click();
        await until(() => said(), 3000, 'nothing was said');
        ok(JSON.parse(testEnv.store.get(slotKey())).campaign.name === 'Older work', 'CANCEL keeps the slot');
        ok(said() === 'The quicksave slot was kept as it was.', 'and says so', said());
        campaignsTile('quicksave').click();
        await until(() => $p('dialog').classList.contains('open'), 3000, 'no question came');
        $p('dialogBody').querySelector('[data-answer="0"]').click();
        await until(() => JSON.parse(testEnv.store.get(slotKey())).campaign.name !== 'Older work', 3000, 'the slot was not written');
        ok(true, 'WRITE OVER IT writes it');
        campaignsTile('quicksave').click();
        await pause(50);
        ok(!$p('dialog').classList.contains('open'), 'its own slot it writes without asking');
        testEnv.store.delete(slotKey());
    });
    await t('a slot that can\'t be read stays, and says so', async () => {
        testEnv.store.set(slotKey(), '{"not a quicksave');
        $p('campaigns').classList.remove('open');
        $p('who').click();
        const off = [...$p('campaignsBody').querySelectorAll('.tile.off')].find(x => x.textContent === 'Quickload');
        ok(off && /can't be read/.test(off.title), 'Quickload is greyed: the quicksave can\'t be read', off && off.title);
        let thrown = '';
        try { M.quick.quickload(); } catch (error) { thrown = error.message; }
        ok(/^The quicksave can't be read: /.test(thrown), 'Quickload refuses with its words', thrown);
        ok(testEnv.store.get(slotKey()) === '{"not a quicksave' && json() === baseline, 'the slot and the campaign are untouched');
        testEnv.store.delete(slotKey());
        let none = '';
        try { M.quick.quickload(); } catch (error) { none = error.message; }
        ok(none === 'There is no quicksave of this campaign.', 'with no slot it says so', none);
    });
    // (A save that sends the regions may give the campaign a sectors file of its own and rename "seaRegions" outside the undo history:
    // a Quickload brings back the slot's content but never the old name, which would point the campaign back at the shared file.)
    await t('Quickload keeps the name of the sectors\' file the host gave', async () => {
        const was = C().seaRegions;
        await M.quick.quicksave(async () => true);
        C().seaRegions = 'sea_regions_given_by_the_host.json';
        M.quick.quickload();
        ok(C().seaRegions === 'sea_regions_given_by_the_host.json', 'the name stays the one the host gave', C().seaRegions);
        M.model.undo();
        if (was === undefined) delete C().seaRegions; else C().seaRegions = was;
        testEnv.store.delete(slotKey());
    });
    await t('a quicksave outlives a reload of the page', async () => {
        M.model.edit(C().bases[0], 'test', o => { o.name = 'Kept aside'; });
        const kept = json();
        await M.quick.quicksave(async () => true);
        await openPage(M.model.folder);
        ok(json() === baseline, 'the page opens on the campaign as saved, not the slot');
        campaignsTile('quickload').click();
        sameText(json(), kept, 'Quickload brings back what was put aside');
        testEnv.store.delete(slotKey());
    });
}

// ==== The flat page's edit files ====
function loadEditFile(text, name) {
    const input = $p('editFile'), dt = new F.DataTransfer();
    dt.items.add(new F.File([text], name, { type: 'application/json' }));
    input.files = dt.files;
    input.dispatchEvent(new F.Event('change'));
}
async function editFileTests() {
    if (M.model.C.id && scene === 'Hold the Gap') {
        const fixture = await (await fetch('/tests/fixtures/hold_the_gap_edit.json', { cache: 'no-store' })).text();
        await t('a 316-change edit loads whole', async () => {
            const e = M.edits.upgraded(JSON.parse(fixture));
            ok(M.edits.count(e) === 316, 'the file holds 316 changes', M.edits.count(e));
            // ((Campaign editor 1.1, P1) The file is older than the campaign; Hold the Gap has had rail stations of its own since (1.0.x) under some
            // of the ids the file adds. The page rightly leaves those out and says so: they are the only lines expected.)
            // (One the campaign has just as the file adds it is no collision: edits.apply counts it as there already.)
            const nodesNow = new Map(M.L.nodes().map(n => [n.id, n]));
            const plain = o => { const c = JSON.parse(JSON.stringify(o)); delete c._key; delete c._new; return JSON.stringify(c); };
            const taken = ((e.railNodes || {}).added || []).filter(a => nodesNow.has(a.id) && plain(nodesNow.get(a.id)) !== plain(M.edits.nodeFields(a, null)))
                .map(a => `rail node ${a.id}: added, and the campaign has another of that id`);
            loadEditFile(fixture, 'hold_the_gap_edit.json');
            await until(() => $p('dialog').classList.contains('open'), 5000, 'no question about another campaign\'s edit');
            ok(/is an edit of atlantic_1972_hold_the_gap/.test($p('dialogBody').textContent), 'it asks first: the file names the shipped campaign, this is a copy', $p('dialogBody').textContent);
            $p('dialogBody').querySelector('[data-answer="0"]').click();
            await until(() => M.model.depth() === 1, 10000, 'the edit was not applied');
            const lines = (M.S.orphans && M.S.orphans.lines) || [];
            ok(JSON.stringify([...lines].sort()) === JSON.stringify([...taken].sort()), 'nothing of it is left out but the rail stations the campaign has itself now',
                { more: lines.filter(l => !taken.includes(l)), missing: taken.filter(l => !lines.includes(l)) });
            ok(/^Loaded hold_the_gap_edit\.json \(316 changes\)/.test(said()), 'the page says what came in', said());
            // (Each of its entries as it is now in the campaign.)
            const ix = M.model.index(), wrong = [];
            const byName = list => { const seen = {}, m = new Map(); for (const i of list) { seen[i.name] = (seen[i.name] || 0) + 1; m.set(seen[i.name] > 1 ? `${i.name} #${seen[i.name]}` : i.name, i); } return m; };
            const lists = { bases: new Map(C().bases.map(b => [b.id, b])), forces: byName(C().forces), divisions: byName(ix.divisions), corps: new Map((C().landWar.corps || []).map(c => [c.id, c])), railNodes: new Map(M.L.nodes().map(n => [n.id, n])), cities: new Map(ix.cities.map(k => [k.name, k])), fleets: new Map((C().fleets || []).map(f => [f.id, f])) };
            for (const [name, items] of Object.entries(lists)) {
                const part = e[name] || {};
                for (const [k, fields] of Object.entries(part.changed || {})) {
                    const item = items.get(k), want = name === 'railNodes' ? M.edits.nodeFields(fields, item) : fields;
                    if (!item) { wrong.push(`${name} ${k} missing`); continue; }
                    for (const [f, v] of Object.entries(want)) if (v === null ? f in item : JSON.stringify(item[f]) !== JSON.stringify(v)) wrong.push(`${name} ${k}.${f}: ${JSON.stringify(item[f])} against ${JSON.stringify(v)}`);
                }
                for (const a of part.added || []) if (!items.has(name === 'cities' ? a.name : name === 'forces' || name === 'divisions' ? a.name : a.id)) wrong.push(`${name} added ${a.name || a.id} missing`);
                for (const k of part.removed || []) if (items.has(k)) wrong.push(`${name} ${k} still there`);
            }
            for (const [id, side] of Object.entries(e.startCells || {})) if ((C().landWar.startCells || {})[id] !== (side === null ? undefined : side)) wrong.push(`startCells ${id}`);
            if (e.railLinks && JSON.stringify(M.L.links()) !== JSON.stringify(e.railLinks)) wrong.push('the rail links');
            ok(!wrong.length, 'every change of it is in the campaign', `${wrong.length}: ${wrong.slice(0, 10).join('; ')}`);
            ok(M.model.depth() === 1, 'all of it is one undo step');
            M.model.undo();
            sameText(json(), baseline, 'one undo takes all of it back, exactly');
        });
        await t('Load edit file from the Campaigns window opens the file chooser', () => {
            let clicked = false;
            const input = $p('editFile'), real = input.click;
            input.click = () => { clicked = true; };
            campaignsTile('loadEdit').click();
            input.click = real;
            ok(clicked, 'the tile asks for a file');
        });
    } else skip('a 316-change edit', 'it is Hold the Gap\'s');
    await t('edit files the page refuses, with its words', async () => {
        const good = { format: 'dcm-campaign-edit', version: 2, campaign: M.model.folder, bases: { changed: {}, added: [], removed: [] } };
        const cases = [
            [{ ...good, version: 3 }, 'That edit is from a newer version of the editor (version 3).'],
            [{ ...good, version: 'x' }, 'That edit says no version.'],
            [{ format: 'something' }, 'That file is not an edit file of the campaign editor.'],
            [{ ...good, bases: { changed: { [C().bases[0].id]: { weight: '<img src=x onerror=alert(1)>' } }, added: [], removed: [] } }, 'Its bases part is damaged.'],
            [{ ...good, startCells: { a: 5 } }, 'Its startCells part is damaged.'],
            [{ ...good, railLinks: [['a']] }, 'Its railLinks part is damaged.'],
            [{ ...good, version: 0 }, 'There is no way to read version 0 of an edit.'],
        ];
        for (const [e, want] of cases) {
            M.S.say('');
            loadEditFile(JSON.stringify(e), 'bad.json');
            await until(() => said(), 3000, `nothing was said of ${want}`);
            ok(said() === `bad.json could not be used: ${want}`, `refused: ${want}`, said());
        }
        M.S.say('');
        loadEditFile('{ not json', 'bad.json');
        await until(() => said(), 3000, 'nothing was said');
        ok(said() === 'bad.json could not be used: it is not JSON', 'refused: not JSON', said());
        ok(json() === baseline && !M.model.canUndo(), 'none of them changed anything');
    });
    await t('an edit\'s entries that match nothing are listed, not applied', async () => {
        const b = C().bases[0];
        const e = { format: 'dcm-campaign-edit', version: 2, campaign: M.model.folder, bases: { changed: { no_such_base: { name: 'X' }, [b.id]: { income: 9 } }, added: [], removed: ['gone_base'] } };
        loadEditFile(JSON.stringify(e), 'partial.json');
        await until(() => M.model.depth() === 1, 5000, 'the edit was not applied');
        ok(M.model.base(b.id).income === 9, 'what matches is applied');
        ok(M.S.orphans.lines.length === 2 && M.S.orphans.lines.some(l => l.includes('no_such_base')) && M.S.orphans.lines.some(l => l.includes('gone_base')), 'what matches nothing is listed', M.S.orphans.lines);
        ok($p('campaigns').classList.contains('open') && $p('campaignsBody').textContent.includes('no_such_base'), 'in the Campaigns window');
        ok(/2 left out: the Campaigns window lists them\./.test(said()), 'and the page says so', said());
    });
}

// ==== Undo and redo give back the exact campaign ====
async function undoTests() {
    const L = M.L;
    await t('a run of edits undone and done again, step by step', () => {
        const texts = [json()], b = C().bases.find(x => M.R.insideBounds(x.lat + 0.2, x.lon)), f = C().forces[0], d = L.placed()[0];
        const steps = [
            () => M.bases.moveBase(b, b.lat + 0.2, cont(b.lon)),
            () => M.model.edit(f, 'rename', o => { o.name = 'Undo test'; }),
            () => { if (d) M.land.dropDivision(d, ...hexAt(plainHex(d.at))); else M.model.edit(b, 'x', o => { o.income = 3; }); },
            () => { const h = firstFront(1); if (h >= 0) M.front.paintCells(2, [h, ...land().neighbours[h]], 'paint'); else M.model.edit(b, 'x', o => { o.income = 4; }); },
            () => { tool('bases'); select('base', b); press('[data-tick="captured"]'); },
            () => { if (C().landWar && C().landWar.rail) M.land.addStation('Undo station', ...hexAt(plainHex())); else M.model.edit(b, 'x', o => { o.income = 5; }); },
        ];
        for (const step of steps) { step(); texts.push(json()); }
        ok(new Set(texts).size === texts.length, 'each step changed the campaign');
        ok(M.model.depth() === steps.length && M.model.changes() === steps.length, `${steps.length} steps to undo, ${steps.length} changes`, [M.model.depth(), M.model.changes()]);
        ok($p('changes').textContent === `${steps.length} changes not saved`, 'the top strip counts them', $p('changes').textContent);
        for (let i = steps.length - 1; i >= 0; i--) { M.model.undo(); sameText(json(), texts[i], `undo ${steps.length - i} gives back the campaign before step ${i + 1}`); }
        for (let i = 1; i <= steps.length; i++) { M.model.redo(); sameText(json(), texts[i], `redo ${i} gives back the campaign after step ${i}`); }
    });
    await t('the UNDO and REDO buttons and their keys', () => {
        const b = C().bases[0];
        ok($p('undo').disabled && $p('redo').disabled === !M.model.canRedo(), 'UNDO greyed with nothing to undo, REDO as there is something to redo');
        M.model.edit(b, 'Test rename', o => { o.name = 'Undo buttons'; });
        const after = json();
        ok(!$p('undo').disabled && /Undo: Test rename/.test($p('undo').title), 'UNDO names what it undoes', $p('undo').title);
        $p('undo').click();
        ok(json() === baseline && /^Undone: Test rename/.test(said()), 'UNDO undoes and says so', said());
        $p('redo').click();
        ok(json() === after && /^Done again: Test rename/.test(said()), 'REDO does it again and says so', said());
        key('z', { ctrlKey: true });
        ok(json() === baseline, 'Ctrl+Z undoes');
        key('y', { ctrlKey: true });
        ok(json() === after, 'Ctrl+Y does it again');
        key('z', { ctrlKey: true, shiftKey: true });
        ok(json() === after, 'Ctrl+Shift+Z with nothing to redo does nothing');
        M.model.undo();
        ok(M.model.changes() === 0 && $p('changes').textContent === '', 'back to no changes');
        // (A field being typed in keeps Ctrl+Z for itself.)
        select('base', b);
        const name = q1('[data-key="name"]');
        M.model.edit(b, 'x', o => { o.income = 5; });
        name.focus();
        key('z', { ctrlKey: true });
        ok(b.income === 5, 'Ctrl+Z in a text field is the field\'s, not the campaign\'s');
        name.blur();
    });
}

// ==== The bridge: an agent's commands through the host (/api/do) ====
let doId = 0;
async function bridgeTests() {
    // (Commands go to whichever page polls the host: with another page polling, ours might not get them, or theirs ours.)
    const state = (await host('/api/state')).json;
    if (state && state.secondsSincePageSpoke >= 0 && state.secondsSincePageSpoke < 5) return skip('the bridge', `another editor page is polling this host (${state.page && state.page.campaign}): its commands could go astray`);
    testEnv.hidden = false;
    keepShown = true;
    F.document.dispatchEvent(new F.Event('visibilitychange'));
    try {
        await until(() => M.bridge.link.up, 15000, 'the page never spoke to the host');
        const send = async commands => {
            const id = `test_${runId}_${++doId}`, put = await host('/api/do', { id, commands });
            if (put.status !== 200) throw new Error(`/api/do answered ${put.status}: ${put.text}`);
            const from = performance.now();
            for (;;) {
                const r = await host('/api/result?id=' + encodeURIComponent(id));
                if (r.json && r.json.results) return r.json;
                if (performance.now() - from > 30000) throw new Error('the page never answered the commands');
                await pause(150);
            }
        };
        const one = async c => (await send([c])).results[0];
        const st = (await host('/api/state')).json;
        ok(st.page && st.page.campaign === M.model.folder, 'the host has this page\'s state', st.page && st.page.campaign);
        const L = M.L, b = uniqueName(C().bases, x => !M.R.whyNotRemoved('base', x) && M.R.insideBounds(x.lat + 0.2, x.lon + 0.2)), f = uniqueName(C().forces, x => x.type === 'Surface' && !M.R.usedBy(x.name, x).length && !(x.units || []).some(u => M.R.shipsOf(u).some(M.R.shipSpoken)));
        const u = uniqueName(L.placed()), r = uniqueName(L.nodes().filter(x => !x.bend && L.links().some(l => l.includes(x.id)) && !M.R.nodeRemoveRefused(x)));
        const rid = r.id;
        const city = M.model.index().cities.find(k => !M.R.cityRemoveRefused(k) && M.model.index().cities.filter(o => o.name === k.name).length === 1);
        const front = hexAt(firstFront(1)), sea = seaPoint(), spot = plainHex(), spot2 = plainHex(hexAt(spot), 0, new Set([spot, ...land().neighbours[spot]]));
        const cmd = async (name, c, check) => path(`command ${name}`, async () => { const res = await one(c); if (!res.ok) throw new Error(`${c.op}: ${res.error}`); }, check);
        await cmd('moveBase', { op: 'moveBase', name: b.id, lat: b.lat + 0.2, lon: b.lon + 0.2 });
        if (sea) await cmd('moveForce (to sea)', { op: 'moveForce', name: f.name, lat: sea[0], lon: sea[1] }, () => ok(C().forces.find(x => x.name === f.name).at, 'at sea'));
        await cmd('moveUnit', { op: 'moveUnit', name: u.name, lat: front[0], lon: front[1] });
        await cmd('set (a force)', { op: 'set', kind: 'force', name: f.name, fields: { name: 'Set by command' } });
        await cmd('set (a unit)', { op: 'set', kind: 'unit', name: u.name, fields: { strength: 42 } });
        await cmd('set (a base)', { op: 'set', kind: 'base', name: b.id, fields: { income: 6 } });
        await cmd('set (a node id)', { op: 'set', kind: 'rail', name: r.id, fields: { id: 'renamed_node' } }, () => ok(!L.links().some(l => l.includes(rid)) && L.links().some(l => l.includes('renamed_node')), 'its links follow'));
        if (city) await cmd('set (a city)', { op: 'set', kind: 'city', name: city.name, fields: { tier: 'minor', weight: 1 } });
        await cmd('addForce', { op: 'addForce', name: 'Command force', base: C().bases.find(x => x.kind !== 'AirBase').id });
        await cmd('addUnit', { op: 'addUnit', name: 'Command division', lat: front[0], lon: front[1] }, () => { const d = M.model.index().divisions.find(x => x.name === 'Command division'); ok(d && km(d.at, hexAt(L.cellOf(d.at[0], d.at[1]))) <= ON_CENTRE_KM, 'on a hex centre'); });
        await cmd('remove (a unit)', { op: 'remove', kind: 'unit', name: u.name });
        await cmd('remove (a force)', { op: 'remove', kind: 'force', name: f.name });
        await cmd('remove (a base)', { op: 'remove', kind: 'base', name: b.id });
        await cmd('remove (a node)', { op: 'remove', kind: 'rail', name: r.id });
        if (city) await cmd('remove (a city)', { op: 'remove', kind: 'city', name: city.name });
        await cmd('paint', { op: 'paint', side: C().sides[1].id, lat: front[0], lon: front[1], radius: 2 });
        await cmd('addNode', { op: 'addNode', name: 'Command node', lat: hexAt(spot)[0], lon: hexAt(spot)[1] });
        await cmd('railLine', { op: 'railLine', points: [r.id, hexAt(spot2)] }, () => ok(L.nodes().some(n => n.bend && L.nodeCell(n) === spot2), 'a waypoint on the hex'));
        const seg = L.drawnLines().segments.find(s => !s.blocked && !(L.node(s.pairs[0][0]) || {}).bend && !(L.node(s.pairs[s.pairs.length - 1][1]) || {}).bend);
        if (seg) await cmd('eraseLine', { op: 'eraseLine', a: seg.pairs[0][0], b: seg.pairs[seg.pairs.length - 1][1] });
        await t('commands that change no campaign', async () => {
            const v = await one({ op: 'view', lat: 50, lon: 10, ppd: 30 });
            ok(v.ok && M.Globe.view.ppd === 30, 'view', v);
            ok((await one({ op: 'tab', tab: 'rail' })).ok && M.S.tool === 'rail', 'tab');
            const found = await one({ op: 'find', text: C().bases[0].name });
            ok(found.ok && found.value.some(x => x.name === C().bases[0].name), 'find', found);
            ok((await one({ op: 'select', kind: 'base', name: C().bases[0].id })).ok && M.S.selected.ref === C().bases[0], 'select');
            const cells = await one({ op: 'cells' });
            ok(cells.ok && Object.values(cells.value).reduce((a, n) => a + n, 0) === land().n, 'cells counts every hex', cells);
            const audit = await one({ op: 'audit' });
            ok(audit.ok && Array.isArray(audit.value.problems) && !audit.value.problems.some(p => /suppl/i.test(p.text)), 'audit (and nothing about land supply)', audit);
            const note = await one({ op: 'note', lat: 50, lon: 10, text: 'From the bridge' });
            ok(note.ok && M.notes.notes.some(n => n.from === 'agent' && n.text === 'From the bridge'), 'note');
            ok((await one({ op: 'clearNotes', from: 'agent' })).value === 1 && !M.notes.notes.length, 'clearNotes');
            const shot = await one({ op: 'shot', width: 400 });
            ok(shot.ok && /^data:image\/jpeg/.test(shot.value), 'shot');
            const check = await one({ op: 'check' });
            ok(check.ok && check.value.ok === true, 'check', check);
            ok(json() === baseline && !M.model.canUndo(), 'none of them changed the campaign');
            const layers = await one({ op: 'layers', layers: { forces: false } });
            ok(layers.ok && M.S.layers.atSea === false, 'layers (the flat page\'s "forces" is "Forces at sea")');
        });
        await t('quicksave, quickload, undo and redo by command', async () => {
            testEnv.store.delete(slotKey());
            M.model.edit(C().bases[0], 'x', o => { o.name = 'Before the quicksave'; });
            const saved = json();
            ok((await one({ op: 'quicksave' })).ok && JSON.stringify(JSON.parse(testEnv.store.get(slotKey())).campaign) === saved, 'quicksave writes the slot');
            M.model.edit(C().bases[0], 'x', o => { o.name = 'After'; });
            const q = await one({ op: 'quickload' });
            ok(q.ok && json() === saved, 'quickload puts it back', q);
            const un = await one({ op: 'undo' });
            ok(un.ok && C().bases[0].name === 'After', 'undo', un);
            ok((await one({ op: 'redo' })).ok && json() === saved, 'redo');
            const other = JSON.parse(baseline);
            testEnv.store.set(slotKey(), JSON.stringify({ format: 'dcm-campaign-quicksave', version: 1, folder: 'x', campaign: other }));
            await openPage(M.model.folder);
            testEnv.hidden = false;
            F.document.dispatchEvent(new F.Event('visibilitychange'));
            await until(() => M.bridge.link.up, 15000, 'the page never spoke to the host again');
            const refusedSlot = await one({ op: 'quicksave' });
            ok(!refusedSlot.ok && refusedSlot.error === 'The quicksave slot was kept as it was.', 'a slot the page did not make is never written over by a command', refusedSlot);
            testEnv.store.delete(slotKey());
        });
        const refusedCmd = async (name, c, want) => t(`command refused: ${name}`, async () => {
            const before = json(), depth = M.model.depth(), res = await one(c);
            ok(!res.ok && (want instanceof RegExp ? want.test(res.error) : res.error === want), `says "${want}"`, res.error);
            ok(json() === before && M.model.depth() === depth, 'leaves nothing behind');
        });
        const busyBase = C().bases.find(x => M.R.whyNotRemoved('base', x));
        await refusedCmd('a base in use removed', { op: 'remove', kind: 'base', name: busyBase.id }, M.R.whyNotRemoved('base', busyBase));
        // ((Campaign editor 1.1, leftovers) A removed base's "goesTo" is one R.removedToChoices offers, of its kind (SaveMigration puts squadrons
        // at an airfield, groups in port at a port): a base of the other kind, or none of that id, is the bridge's own refusal.)
        const freeBase = C().bases.find(x => !M.R.whyNotRemoved('base', x));
        const otherKind = freeBase && C().bases.find(x => (x.kind === 'AirBase') !== (freeBase.kind === 'AirBase'));
        if (otherKind) await refusedCmd('a base removed, its own sent to a base of the other kind', { op: 'remove', kind: 'base', name: freeBase.id, goesTo: otherKind.id }, `No base "${otherKind.id}" of its kind for its own to go to.`);
        else skip('a base removed, its own sent to a base of the other kind', freeBase ? 'every base is of one kind' : 'every base is in use');
        if (freeBase) await refusedCmd('a base removed, its own sent to a base that does not exist', { op: 'remove', kind: 'base', name: freeBase.id, goesTo: 'no_such_base' }, 'No base "no_such_base" of its kind for its own to go to.');
        else skip('a base removed, its own sent to a base that does not exist', 'every base is in use');
        await refusedCmd('a base renamed with a ;', { op: 'set', kind: 'base', name: C().bases[0].id, fields: { name: 'A;B' } }, 'A base\'s name can\'t have ; # // [ or ].');
        await refusedCmd('a strength of 250', { op: 'set', kind: 'unit', name: L.placed()[0].name, fields: { strength: 250 } }, 'Strength is above 0, at most 100.');
        await refusedCmd('a node of a kind the game has not', { op: 'set', kind: 'rail', name: L.nodes()[0].id, fields: { kind: 'hub' } }, 'No kind "hub": city, junction, port, depot.');
        await refusedCmd('the layer "depots" (gone)', { op: 'layers', layers: { depots: true } }, /^No layer depots: /);
        await refusedCmd('the layer "landSupply" (gone)', { op: 'layers', layers: { landSupply: true } }, /^No layer landSupply: /);
        await refusedCmd('an unknown side', { op: 'paint', side: 'green', lat: front[0], lon: front[1] }, /^No side "green"/);
        await refusedCmd('track out to sea, half laid', { op: 'railLine', points: [hexAt(spot), sea || [0, 0]] }, /not on land in the war\.$/);
        await refusedCmd('an unknown command', { op: 'fly' }, /^No command "fly"/);
        await refusedCmd('a unit dropped at sea', { op: 'moveUnit', name: L.placed()[0].name, lat: sea[0], lon: sea[1] }, /needs land in the war: not the sea or neutral ground\.$/);
        const end = (C().landWar && C().landWar.ends || []).find(e => e && e.rule === 'capital');
        if (end) {
            await refusedCmd('a capital removed', { op: 'remove', kind: 'city', name: end.city }, `${end.city} is the capital of the war end ${end.name}: keep it.`);
            await refusedCmd('a capital renamed', { op: 'set', kind: 'city', name: end.city, fields: { name: 'Elsewhere' } }, `${end.city} is the capital of the war end ${end.name}: keep it.`);
        } else skip('a capital removed by command', 'no capital war end');
        await t('commands sent together, each its own undo step', async () => {
            const res = await send([{ op: 'set', kind: 'base', name: C().bases[0].id, fields: { income: 2 } }, { op: 'set', kind: 'base', name: C().bases[1].id, fields: { income: 3 } }]);
            ok(res.results.every(x => x.ok) && M.model.depth() === 2, 'two commands, two steps', res.results);
            ok(res.page && res.page.campaign === M.model.folder && res.page.undoDepth === 2, 'the answer carries the page\'s state', res.page && res.page.undoDepth);
        });
    } finally {
        keepShown = false;
        testEnv.hidden = true;
        await pause(1000);
    }
}

// ==== The date line (a theatre past 180) ====
async function datelineTests() {
    const b = C().bounds;
    if (b.lonMax <= 180) return skip('the date line', 'this theatre does not cross it');
    await t('the land and the sectors past 180', () => {
        const outside = [];
        for (let i = 0; i < land().n; i++) { const lon = land().centres[i * 2 + 1]; if (lon < b.lonMin - 1 || lon > b.lonMax + 1) outside.push(land().ids[i]); }
        ok(!outside.length, 'every hex is on the theatre\'s own run of longitude', outside.slice(0, 5));
        const east = C().bases.find(x => cont(x.lon) > 180 && M.maps.cellAt(x.lat, cont(x.lon)) >= 0);
        ok(east, 'a base past the date line stands on a hex');
        const s1 = M.maps.sectorAt(26.7, 187.5), s2 = M.maps.sectorAt(26.7, cont(-172.5));
        ok(s1 && s1 === s2, 'a sea sector reads the same either way of writing it', [s1 && s1.name, s2 && s2.name]);
        ok(M.R.insideBounds(26.7, -172.5) && M.R.insideBounds(26.7, 187.5), 'inside the theatre either way');
    });
    const near = C().bases.find(x => cont(x.lon) > 172 && cont(x.lon) < 180 && x.kind !== 'AirBase') || C().bases.find(x => cont(x.lon) > 180 && cont(x.lon) < 188);
    const to = near && (cont(near.lon) < 180 ? 183.5 : 177.5), lat0 = near && near.lat;
    if (near) await path(`a base dragged over the date line (${near.name})`, () => { tool('bases'); dragRow(rowFor('data-base', near.id), lat0 + 0.1, to, 60); },
        j => { const x = j.bases.find(y => y.id === near.id); ok(Math.abs(x.lon - to) < 0.05, 'it is written where it was dropped, on the theatre\'s run of longitude', x.lon); });
    else skip('a base dragged over the date line', 'no base near it');
    const ship = uniqueName(C().forces, f => f.type === 'Surface' && !M.R.landsNow(f));
    await path('a force sent to sea past the date line', () => { tool('forces'); M.S.forceTab = ship.at ? 'sea' : 'port'; M.S.openPanel(); dragRow(rowFor('data-force', ship.name), 26.7, 187.5, 60); },
        j => { const x = j.forces.find(y => y.name === ship.name); ok(x.at && Math.abs(x.at[1] - 187.5) < 0.05, 'it stands at 187.5, the theatre\'s run', x.at); });
    await t('saved past the date line, it reloads where it was', async () => {
        if (near) { tool('bases'); dragRow(rowFor('data-base', near.id), lat0 + 0.1, to, 60); }
        tool('forces'); M.S.forceTab = ship.at ? 'sea' : 'port'; M.S.openPanel(); dragRow(rowFor('data-force', ship.name), 26.7, 187.5, 60);
        const answer = await M.S.save();
        ok(answer && answer.ok, 'it saves', answer && answer.errors);
        const saved = json();
        await openPage(M.model.folder);
        sameText(json(), saved, 'the reloaded campaign is the saved one');
        const x = C().forces.find(y => y.name === ship.name);
        ok(x.at && Math.abs(x.at[1] - 187.5) < 0.05, 'the force is still past 180', x.at);
        if (near) ok(Math.abs(M.model.base(near.id).lon - to) < 0.05 && M.maps.cellAt(M.model.base(near.id).lat, cont(M.model.base(near.id).lon)) >= -1, 'and the base', M.model.base(near.id).lon);
        ok(!land().stale, 'the land map made again matches it');
    });
}

// ==== Speed ====
async function speedTests() {
    const median = (fn, n = 7) => { const all = []; for (let i = 0; i < n; i++) { const a = F.performance.now(); fn(); all.push(F.performance.now() - a); } return all.sort((x, y) => x - y)[n >> 1]; };
    await t('speed', () => {
        const b = C().bounds;
        look((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2, M.Globe.smallest());
        const whole = median(M.draw.paint);
        const h = firstFront(1), at = h >= 0 ? hexAt(h) : [C().bases[0].lat, C().bases[0].lon];
        tool('rail');
        look(at[0], at[1], 40);
        const close = median(M.draw.paint);
        R.measured[scene] = { wholeMapMs: whole, closeInMs: close };
        ok(whole <= REDRAW_MS, `a redraw of the whole theatre within ${REDRAW_MS} ms`, `${whole.toFixed(1)} ms`);
        ok(close <= REDRAW_MS, `a redraw close in, with the rail, within ${REDRAW_MS} ms`, `${close.toFixed(1)} ms`);
        if (h < 0) return skip('the brush', 'no front');
        tool('front'); M.S.brushSide = 1; M.S.brushSize = 3;
        const enemy = land().neighbours[h].find(n => land().owner[n] === 2), p = hexAt(enemy);
        look(p[0], p[1], 20);
        const [x, y] = screenOf(...p), map = $p('map'), moves = [];
        mouse(map, 'mousemove', x, y, 0);
        mouse(map, 'mousedown', x, y);
        for (let i = 1; i <= 7; i++) {
            const a = F.performance.now();
            mouse(map, 'mousemove', x + i * 6, y);
            M.draw.paint();        // (the frame the move asks for)
            moves.push(F.performance.now() - a);
        }
        const a = F.performance.now();
        mouse(map, 'mouseup', x + 42, y, 0);
        const end = F.performance.now() - a, move = moves.sort((m, n) => m - n)[3];
        Object.assign(R.measured[scene], { brushMoveMs: move, strokeEndMs: end });
        ok(move <= BRUSH_MOVE_MS, `a brush move and its redraw within ${BRUSH_MOVE_MS} ms`, `${move.toFixed(1)} ms`);
        ok(end <= STROKE_END_MS, `the end of a stroke (units following) within ${STROKE_END_MS} ms`, `${end.toFixed(1)} ms`);
    });
}

// ==== Save: the host's answer, a reload, the land map made again, the check's errors ====
async function saveTests() {
    const R = M.R;
    // (SAVE's tooltip says where it writes: on the developers' host, the drafts folder and the campaign's own.)
    await t('SAVE\'s tooltip names where it writes', () => {
        const info = M.S.info, title = $p('save').title, folder = String(M.model.folder).replace(/^mine\./, '');
        ok(info.host === 'dev' && M.model.mine && info.playerRoot && title === `Writes the campaign into the drafts folder: ${info.playerRoot}\\${folder} (Ctrl+S)`, 'the drafts folder and the campaign\'s', { title, info });
        ok(!/where the game finds it/.test(title), 'not the game\'s words: this host is not the game');
    });
    // ((Campaign editor 1.1, P2c part 3; the design pageplaces.html, part G) tools/NavCheck's five tests as the host's warnings, asked for by
    // the Check window only: a port put far inland has no water a ship can reach, said in plain words; the checks behind other windows don't
    // ask for them.)
    await t('the Check window shows the sea checks\' warnings in plain words, and only it asks for them', async () => {
        const dry = drySquare(0.8), from = C().bases.find(b => b.kind === 'NavalBase');
        if (!dry || !from) return skip('a port inland', 'no dry land');
        M.model.insert(C().bases, { id: 'test_inland', name: 'Inland test port', side: from.side, nation: from.nation, kind: 'Port', weight: 'minor', lat: dry[0], lon: dry[1], income: 1 }, 'test');
        const words = 'Inland test port has no water a ship can reach.';
        tool('bases');
        await checkNow();
        const count = $p('sCheck').textContent;
        ok(!M.S.check.sea && !('sea' in M.S.check.answer) && !(M.S.check.answer.warnings || []).some(w => w.text === words), 'behind another window: not asked', M.S.check.sea);
        tool('check');
        await until(() => !M.S.check.busy && M.S.check.sea && !M.S.check.stale, 60000, 'the Check window\'s check did not come');
        ok((M.S.check.answer.sea || []).some(w => w.text === words) && !(M.S.check.answer.warnings || []).some(w => w.text === words), 'the host says it, in its own list, not the loader\'s', M.S.check.answer.sea);
        M.S.openPanel();
        // (Under a heading of their own, after the loader's words.)
        const heads = [...body().querySelectorAll('h4')].map(h => h.textContent), sea = heads.findIndex(h => /^Ships and water · \d+$/.test(h));
        ok(sea >= 0 && heads.indexOf('The game says') < sea, 'its own heading, after the game\'s words', heads);
        const shown = [...body().querySelectorAll('.problem.sea')].map(x => x.textContent);
        ok(shown.includes(words), 'the Check window shows it as a warning, in those words', shown.slice(0, 8));
        // (The top bar counts the loader's alone: the same with the Check window open as behind another.)
        ok($p('sCheck').textContent === count, 'the top bar\'s count is as before', [count, $p('sCheck').textContent]);
        tool('bases');
        await checkNow();
        ok($p('sCheck').textContent === count, 'and as before again behind another window', [count, $p('sCheck').textContent]);
    });
    // (NavCheck's test 4 as it makes it: a force inland gets the page's "sits on land" alone, no sea warning.)
    await t('a force at sea moved far inland: the page\'s "sits on land" alone, no sea warning', async () => {
        const dry = drySquare(0.8), f = C().forces.find(x => x.at);
        if (!dry || !f) return skip('a force at sea far inland', 'no dry land or no force at sea');
        M.model.edit(f, 'test', o => { o.at = [dry[0], dry[1]]; });
        tool('check');
        await until(() => !M.S.check.busy && M.S.check.sea && !M.S.check.stale, 60000, 'the Check window\'s check did not come');
        ok(findings().includes(`${f.name} sits on land`), 'the page says it sits on land', findings().slice(0, 5));
        ok(!(M.S.check.answer.sea || []).some(w => w.text.startsWith(f.name)), 'the host says nothing of it', M.S.check.answer.sea);
    });
    await t('the game\'s errors are shown, and a refused campaign is not written', async () => {
        const before = await fileText(M.model.folder), f = C().forces.find(x => x.type === 'Surface');
        M.model.edit(f, 'test', o => { o.base = 'no_such_base'; });
        tool('check');
        press('[data-recheck]');
        await until(() => !M.S.check.busy && M.S.check.answer && !M.S.check.stale, 30000, 'the Check did not come');
        const errors = M.S.check.answer.errors || [];
        ok(errors.length > 0 && errors.some(e => /no_such_base/.test(e.text)), 'the game\'s check names the error', errors.map(e => e.text));
        M.S.openPanel();
        const shown = [...body().querySelectorAll('.problem.stop')].map(x => x.textContent);
        ok(shown.some(s => /no_such_base/.test(s)), 'the Check window shows it in red', shown);
        ok(/The game would not load this campaign\./.test(body().textContent), 'and says the game would not load it');
        $p('save').click();
        await until(() => /refused/.test(said()), 30000, 'the save did not answer');
        ok(said() === 'The game refused the campaign: nothing was written. The Check window says why.', 'SAVE says it was refused', said());
        ok(await fileText(M.model.folder) === before, 'campaign.json is as it was');
        ok(M.model.changes() === 1, 'the change is still unsaved');
    });
    await t('save, the host\'s answer, a reload: the same campaign, the land map made again', async () => {
        const landBefore = (await host('/api/land?folder=' + M.model.folder)).json;
        const b = C().bases.find(x => x.kind !== 'AirBase' && M.maps.cellAt(x.lat, cont(x.lon)) >= 0 && R.insideBounds(x.lat + 0.4, x.lon));
        tool('bases');
        dragRow(rowFor('data-base', b.id), b.lat + 0.4, cont(b.lon), 20);
        select('base', b); setKey('name', 'Saved name');
        const f = C().forces[0];
        M.model.edit(f, 'x', o => { o.name = 'Saved force'; });
        const edited = json();
        $p('save').click();
        await until(() => /^Saved/.test(said()), 120000, 'the save did not finish');
        const answer = M.S.check.answer;
        ok(answer.ok && answer.baked && answer.baked.land === true, 'the host saved it and made the land map again (a base moved)', answer.baked);
        ok(/and made the land map/.test(said()), 'the page says so', said());
        ok(M.model.changes() === 0 && $p('changes').textContent === '', 'nothing left to save');
        sameText(JSON.stringify(JSON.parse(await fileText(M.model.folder))), edited, 'campaign.json holds the campaign as the page had it');
        const landAfter = (await host('/api/land?folder=' + M.model.folder)).json;
        ok(landAfter.hash !== landBefore.hash && !landAfter.stale, 'the land map is a new one, current', [landBefore.hash, landAfter.hash, landAfter.stale]);
        ok(!land().stale && !findings().some(x => /land map/.test(x)), 'the page took the new land map');
        await openPage(M.model.folder);
        sameText(json(), edited, 'reloaded, the page holds the very campaign saved');
        ok(!land().stale && M.model.base(b.id) && M.maps.cellAt(M.model.base(b.id).lat, cont(M.model.base(b.id).lon)) >= -1, 'with a current land map');
        ok(M.S.check.answer && M.S.check.answer.ok, 'and the game\'s check says it loads');
    });
    await t('Ctrl+S saves', async () => {
        M.model.edit(C().bases[0], 'x', o => { o.income = 4; });
        M.S.say('');
        key('s', { ctrlKey: true });
        await until(() => /^Saved/.test(said()), 120000, 'Ctrl+S did not save');
        ok(M.model.changes() === 0 && JSON.parse(await fileText(M.model.folder)).bases[0].income === 4, 'written');
        await openPage(M.model.folder);
    });
}

// ==== The Texts window: it offers only what the game reads, and what it writes the game takes ====
// (No features the mod doesn't have. The window replaced the side window's little boxes; the design
// page is tools/GlobeEditor/texts.html.)
async function textsTests() {
    const W = (await host('/api/wording')).json;
    if (!W || !W.awards || !W.traits || !W.navies || !Array.isArray(W.intel) || !Array.isArray(W.textKeys)) return ok(false, 'the host gives the game\'s wording (GET /api/wording)', W);
    const loaded = JSON.parse(baseline);
    if (loaded.wording) return skip('the Texts window', 'this campaign already has its own "wording": the tests below start from none');
    const PARTS = ['situation', 'enemy', 'intent'];
    const playable = s => !s.aiOnly && !s.comingSoon;
    const modCite = id => (W.awards.navies || []).find(n => n.id === id);
    const modNavy = id => (W.navies.navies || []).find(n => n.id === id);
    const intelKeys = new Set(W.intel.map(e => e.key));
    const year = Number(String(loaded.start || '').slice(0, 4));

    // ---- The window, as a person meets it ----
    const isOpen = () => $p('texts').classList.contains('open');
    const openTexts = async () => {
        tool('texts');
        await until(() => M.texts.wording() && M.texts.items().some(i => i.tab === 'medals'), 30000, 'the game\'s wording did not come');
    };
    const item = id => M.texts.items().find(i => i.id === id);
    const tf = sel => $p('txFields').querySelector(sel);
    const rowOf = id => $p('txList').querySelector(`.row[data-i="${F.CSS.escape(id)}"]`);
    const rowIds = () => [...$p('txList').querySelectorAll('.row')].map(r => r.dataset.i);
    const selected = () => { const r = $p('txList').querySelector('.row.sel'); return r ? r.dataset.i : null; };
    const clickTab = id => { const b = $p('txTabs').querySelector(`[data-tab="${id}"]`); if (!b) throw new Error(`No tab ${id} in the Texts window.`); b.click(); };
    const clickRow = id => { const r = rowOf(id); if (!r) throw new Error(`No row ${id} in the Texts window.`); r.click(); if (selected() !== id) throw new Error(`The row ${id} was not taken.`); };
    const fieldOf = (it, label) => { const k = it.fields.findIndex(f => f.label === label); return k < 0 ? null : tf(`[data-f="${k}"]`); };
    const pairOf = (it, navyLabel) => { const k = it.fields.findIndex(f => f.type === 'pairs'), j = k < 0 ? -1 : it.fields[k].pairs.findIndex(p => p.label === navyLabel); return j < 0 ? null : tf(`[data-f="${k}"][data-p="${j}"]`); };
    const rank = (k, short) => tf(`input[data-r="${k}"]${short ? '[data-s]' : ':not([data-s])'}`);
    const removeButton = () => $p('txRemove');
    const menuOpen = () => { $p('txMenu').classList.remove('open'); $p('txAddButton').click(); return [...$p('txMenu').querySelectorAll('[data-new]')].map(r => r.dataset.new); };
    const pick = what => { const r = $p('txMenu').querySelector(`[data-new="${F.CSS.escape(what)}"]`); if (!r) throw new Error(`ADD offers no ${what}.`); r.click(); };
    const winKey = (target, k, o = {}) => target.dispatchEvent(new F.KeyboardEvent('keydown', Object.assign({ key: k, bubbles: true, cancelable: true }, o)));
    // A person's typing: the field focused, the text put in at the caret by the browser's own insertText (so the input event is the
    // browser's); only where the browser won't, the value changed and an input event like the browser's sent. all: over what is selected,
    // the whole field.
    const typeInto = (el, text, all) => {
        if (!el) throw new Error('No such field in the Texts window.');
        if (F.document.activeElement !== el) el.focus();
        if (all) { try { el.select(); } catch { /* a field without a selection */ } }
        const before = el.value;
        let done = false;
        try { done = F.document.execCommand('insertText', false, text) && (el.value !== before || before === text); } catch { done = false; }
        if (!done) {
            el.value = all ? text : before + text;
            el.dispatchEvent(new F.InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
        }
    };
    const clearField = el => {
        if (!el) throw new Error('No such field in the Texts window.');
        el.focus();
        try { el.select(); } catch { /* */ }
        const before = el.value;
        let done = false;
        try { done = F.document.execCommand('delete') && (el.value === '' || before === ''); } catch { done = false; }
        if (!done) { el.value = ''; el.dispatchEvent(new F.InputEvent('input', { bubbles: true, inputType: 'deleteContentBackward' })); }
    };
    // (Leaving a field. A pane without the system's focus sends no focus events: the focusout a person's click elsewhere would give is sent.)
    const leave = () => {
        const a = F.document.activeElement;
        if (!a || !$p('txFields').contains(a)) return;
        a.blur();
        if (!F.document.hasFocus()) a.dispatchEvent(new F.FocusEvent('focusout', { bubbles: true }));
    };
    // (What the window draws once a field is left comes on the page's next turn.)
    const settled = async (cond, what) => { try { await until(cond, 3000, what); return true; } catch { return false; } };

    // ---- The file ----
    const gameCheck = async () => (await host('/api/check?folder=' + encodeURIComponent(M.model.folder), json())).json || {};
    const texts = a => (a.errors || []).map(e => e.text || e).concat((a.warnings || []).map(w => w.text || w));
    // (Everything but the top-level keys named as it loaded: the window wrote nowhere else.)
    const elsewhereAsLoaded = (keys, name) => {
        const a = JSON.parse(json()), b = JSON.parse(baseline);
        for (const k of [].concat(keys)) { delete a[k]; delete b[k]; }
        sameText(JSON.stringify(a), JSON.stringify(b), name);
    };
    const emptiesIn = (v, at) => v === '' ? [at] : Array.isArray(v) ? (v.length ? v.flatMap((x, i) => emptiesIn(x, `${at}/${i}`)) : [at])
        : v && typeof v === 'object' ? (Object.keys(v).length ? Object.entries(v).flatMap(([k, x]) => emptiesIn(x, `${at}/${k}`)) : [at]) : [];
    const writtenEmpties = c => [...emptiesIn(c.wording, 'wording'), ...emptiesIn(c.texts, 'texts'), ...emptiesIn((c.story || {}).opening, 'story/opening'), ...emptiesIn(c.description, 'description')];
    const loadedEmpties = new Set(writtenEmpties(loaded));
    const noEmpties = name => { const found = writtenEmpties(C()).filter(p => !loadedEmpties.has(p)); ok(!found.length, name, found); };
    const ownOf = it => {
        const c = C(), w = c.wording || {}, T = c.texts || {}, id = it.id.slice(it.id.indexOf(':') + 1);
        if (it.id.startsWith('intel:')) return typeof T[id] === 'string' && T[id].trim() !== '';
        if (it.id.startsWith('trait:')) return !!(w.traits || {})[id];
        if (it.id.startsWith('navy:')) return !!(w.navies || {})[id];
        if (it.id.startsWith('award:')) return !!(w.awards || {})[id] || Object.values(w.awardNavies || {}).some(n => (n.names || {})[id] !== undefined);
        if (it.id.startsWith('cite:')) return !modCite(id) || ['issuer', 'issuance', 'signatory'].some(k => ((w.awardNavies || {})[id] || {})[k] !== undefined);
        if (it.id.startsWith('allied:')) return true;
        if (it.id.startsWith('text:')) return typeof T[id] === 'string' && T[id].trim() !== '';
        if (it.id === 'description') return !!String(c.description || '').trim();
        if (it.id.startsWith('order:')) { const s = ((c.careerStarts || {}).starts || []).find((x, i) => x && (x.id || i) == id) || {}, o = s.firstOrder || {}; return !!String(o.title || '').trim() || !!String(o.briefing || '').trim(); }
        if (it.id === 'cableTap') return !!String((c.cableTap || {}).story || '').trim();
        return null;     // (a briefing: its dot is the side's colour)
    };
    const LONG = Array.from({ length: 14 }, (_, i) => `Paragraph ${i + 1}. ` + 'The convoy sails at dawn under a low grey sky, its escorts spread wide against the submarines. '.repeat(10).trim()).join('\n\n');

    // ---- Opening and closing ----
    await t('the rail opens the window, Setup opens it on the description, Esc and X close it', async () => {
        await openTexts();
        ok(isOpen() && $p('textsDim').classList.contains('open') && !$p('panel').classList.contains('open'), 'the rail opens it over the dimmed page, the side window shut');
        const tabs = [...$p('txTabs').querySelectorAll('[data-tab]')].map(b => b.dataset.tab + ' ' + b.firstChild.textContent);
        ok(tabs.join('|') === 'campaign THIS CAMPAIGN|medals MEDALS|commanders COMMANDERS|intel INTELLIGENCE REPORTS', 'its four tabs, in the design page\'s words', tabs);
        ok(/^\d+ texts · [\d,]+ words · English$/.test($p('txTotal').textContent), 'the head counts the texts and their words', $p('txTotal').textContent);
        $p('txClose').click();
        ok(!isOpen() && !$p('textsDim').classList.contains('open') && M.S.tool === null, 'X closes it');
        await openTexts();
        clickTab('campaign');
        menuOpen();
        ok($p('txMenu').classList.contains('open'), 'ADD opens its list');
        winKey($p('txSearch'), 'Escape');
        ok(!$p('txMenu').classList.contains('open') && isOpen(), 'Esc shuts the ADD list first, the window stays');
        winKey($p('txSearch'), 'Escape');
        ok(!isOpen() && M.S.tool === null, 'a second Esc closes the window');
        await openTexts();
        tool('bases');
        ok(!isOpen() && $p('panel').classList.contains('open'), 'another tool of the rail closes it');
        tool('setup');
        const edit = body().querySelector('[data-act="editDescription"]');
        ok(edit, 'Setup has EDIT IN TEXTS on the description');
        if (edit) {
            edit.click();
            await until(() => isOpen(), 5000, 'EDIT IN TEXTS opened nothing');
            ok(selected() === 'description' && $p('txTitle').textContent === 'Description', 'on the description', selected());
        }
        ok(json() === baseline && M.model.depth() === 0, 'opening and closing it changed nothing');
    });

    // ---- What each tab lists ----
    await t('each tab lists what the campaign has and the game reads, and nothing else', async () => {
        await openTexts();
        const c = C(), T = c.texts || {}, w = c.wording || {}, opening = (c.story || {}).opening || {};
        const written = (s, p) => { const v = (opening[s.id] || {})[p]; return Array.isArray(v) ? v.length > 0 : !!v; };
        const want = {
            campaign: ['description', ...c.sides.filter(playable).flatMap(s => PARTS.map(p => `story:${s.id}:${p}`)),
                ...c.sides.filter(s => !playable(s)).flatMap(s => PARTS.filter(p => written(s, p)).map(p => `story:${s.id}:${p}`)),
                ...Object.keys(T).filter(k => !intelKeys.has(k)).map(k => 'text:' + k),
                ...((c.careerStarts || {}).starts || []).map((s, i) => s && s.firstOrder ? 'order:' + (s.id || i) : null).filter(Boolean),
                ...(c.cableTap && typeof c.cableTap === 'object' ? ['cableTap'] : [])],
            medals: [...W.awards.awards.map(a => 'award:' + a.id), ...(w.alliedAwards || []).map((x, i) => 'allied:' + (x.id || i)),
                ...W.awards.navies.map(n => 'cite:' + n.id), ...Object.keys(w.awardNavies || {}).filter(id => !modCite(id)).map(id => 'cite:' + id)],
            commanders: [...W.traits.traits.map(x => 'trait:' + x.id), ...W.navies.navies.map(n => 'navy:' + n.id), ...Object.keys(w.navies || {}).filter(id => !modNavy(id)).map(id => 'navy:' + id)],
            intel: W.intel.map(e => 'intel:' + e.key),
        };
        for (const [tab, ids] of Object.entries(want)) {
            clickTab(tab);
            const shown = rowIds(), missing = ids.filter(i => !shown.includes(i)), extra = shown.filter(i => !ids.includes(i));
            ok(!missing.length && !extra.length && shown.length === ids.length, `${tab}: a row for each, none other`, { missing: missing.slice(0, 8), extra: extra.slice(0, 8) });
            const count = $p('txTabs').querySelector(`[data-tab="${tab}"] small`).textContent;
            ok(count === String(ids.length), `${tab}: its tab counts them`, [count, ids.length]);
            const wrongDots = shown.filter(id => {
                const own = ownOf(item(id)), dot = rowOf(id).querySelector('i').className;
                return own === null ? !/^(blue|redc)$/.test(dot) : (dot === 'std') === own;
            });
            ok(!wrongDots.length, `${tab}: a filled dot for the campaign's own, a hollow one for the mod's (a briefing in its side's colour)`, wrongDots.slice(0, 6));
            ok(selected() === shown[0], `${tab}: its first text is shown`, [selected(), shown[0]]);
        }
        // (The fields hold what the campaign has, else the mod's words.)
        clickTab('campaign');
        clickRow('description');
        ok(tf('textarea[data-f="0"]').value === String(c.description || ''), 'the description\'s field holds the campaign\'s', JSON.stringify(tf('textarea[data-f="0"]').value.slice(0, 80)));
        const side = c.sides.find(playable);
        clickRow(`story:${side.id}:situation`);
        const paras = [].concat((opening[side.id] || {}).situation || []);
        ok(tf('textarea[data-f="0"]').value === paras.join('\n\n'), 'a briefing part holds its paragraphs, a blank line between', JSON.stringify(tf('textarea[data-f="0"]').value.slice(0, 80)));
        const k = Object.keys(T).find(x => !intelKeys.has(x));
        if (k) { clickRow('text:' + k); ok(tf('textarea[data-f="0"]').value === T[k], `the text ${k} holds the campaign's`); }
        clickTab('commanders');
        const trait = W.traits.traits.find(x => x.enemyText);
        clickRow('trait:' + trait.id);
        const ti = item('trait:' + trait.id);
        ok(fieldOf(ti, 'Name').value === trait.name && fieldOf(ti, 'What the player is told').value === trait.text && fieldOf(ti, 'Told of an enemy admiral').value === trait.enemyText,
           'a trait holds the mod\'s name and words', [fieldOf(ti, 'Name').value, trait.name]);
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled && $p('txState').textContent === 'the mod\'s text', 'the mod\'s: nothing to give back yet');
        clickTab('medals');
        const award = W.awards.awards.find(a => a.kind === 'personal');
        clickRow('award:' + award.id);
        const ai = item('award:' + award.id), usnLabel = (modNavy('usn') || {}).name;
        ok(fieldOf(ai, 'Promotion points').value === String(award.points), 'an award holds the mod\'s points', [fieldOf(ai, 'Promotion points').value, award.points]);
        const usnPair = pairOf(ai, usnLabel);
        ok(usnPair && usnPair.value === ((modCite('usn') || {}).names || {})[award.id], 'and the US Navy\'s name of it', usnPair && usnPair.value);
        clickTab('intel');
        const e = W.intel[0];
        clickRow('intel:' + e.key);
        ok(tf('textarea[data-f="0"]').value === e.text, 'a report holds the mod\'s sentence', [tf('textarea[data-f="0"]').value, e.text]);
        const chips = [...$p('txChips').querySelectorAll('[data-put]')].map(x => x.dataset.put);
        ok(chips.join() === e.names.map(n => `{${n}}`).join(), 'its names in braces, as the game fills them in', chips);
    });

    await t('the medals offer no word the game never reads', async () => {
        await openTexts();
        clickTab('medals');
        const deeds = M.texts.items().filter(i => i.tab === 'medals' && i.fields.some(f => /given for/i.test(f.label))).map(i => i.id);
        ok(!deeds.length, 'no "Given for": the game reads no award\'s deed (CampaignWording: the deed is reference text only)', deeds.slice(0, 6));
        const usn = (modCite('usn') || {}).names || {}, generic = (modCite('generic') || {}).names || {};
        const shadowed = W.awards.awards.filter(a => usn[a.id] && generic[a.id]);
        const offered = shadowed.filter(a => (item('award:' + a.id) || { fields: [] }).fields.some(f => f.label === 'Name')).map(a => a.id);
        ok(!offered.length, 'no Name for an award every navy names: the game never shows it (the host\'s check warns of one)', offered);
    });

    await t('a navy\'s ranks show the words the game uses in the campaign\'s year', async () => {
        await openTexts();
        clickTab('commanders');
        const wrong = [];
        for (const n of W.navies.navies) {
            const era = [].concat(n.eraRanks || []).find(x => x && year >= x.from && year <= x.to && x.ranks);
            if (!era) continue;
            clickRow('navy:' + n.id);
            for (const [k, v] of Object.entries(era.ranks)) {
                const short = k.endsWith('Short'), el = rank(short ? k.slice(0, -5) : k, short);
                if (!el || (el.value || el.placeholder) !== v) wrong.push(`${n.id} ${k}: ${el ? JSON.stringify(el.value || el.placeholder) : 'no field'}, the game "${v}"`);
            }
        }
        if (!W.navies.navies.some(n => [].concat(n.eraRanks || []).some(x => x && year >= x.from && year <= x.to))) return skip('ranks of an era', `no navy has its own ranks in ${year}`);
        ok(!wrong.length, `each rank of an era covering ${year} reads as the game names it then`, wrong);
    });

    // ---- Typing, and the file after each kind of edit ----
    await path('a long text typed through the browser, key on key, is one step and the reading view follows', async () => {
        await openTexts();
        clickTab('campaign');
        clickRow('description');
        const ta = tf('textarea[data-f="0"]');
        typeInto(ta, LONG, true);
        for (const ch of ' The end.') typeInto(ta, ch);
        ok(ta.value === LONG + ' The end.', 'the field holds what was typed', JSON.stringify(ta.value.slice(-40)));
    }, c => {
        ok(c.description === LONG + ' The end.', '"description" holds it as typed', JSON.stringify(String(c.description).slice(-40)));
        elsewhereAsLoaded('description', 'nothing else in the file changed');
        const n = (LONG + ' The end.').match(/\S+/g).length;
        ok(rowOf('description').querySelector('small').textContent === `${n.toLocaleString('en')} words`, 'its row counts the words as they come', rowOf('description').querySelector('small').textContent);
        ok($p('txCount').textContent.startsWith(`${n.toLocaleString('en')} words · 14 paragraphs`), 'the count line too', $p('txCount').textContent);
        ok($p('txPaper').textContent.includes('The end.'), 'the reading view follows the typing');
    });

    const side = C().sides.find(playable);
    await path('an opening briefing part is written as a list of paragraphs', async () => {
        await openTexts();
        clickTab('campaign');
        clickRow(`story:${side.id}:situation`);
        typeInto(tf('textarea[data-f="0"]'), 'First paragraph.\n\n   Second paragraph,\nits second line.  \n\n\n\n', true);
    }, c => {
        const v = c.story.opening[side.id].situation;
        ok(Array.isArray(v) && v.length === 2 && v[0] === 'First paragraph.' && v[1] === 'Second paragraph,\nits second line.', '"story" "opening" "<side>" "situation" is a list, one entry a paragraph, trimmed', v);
        const was = ((loaded.story || {}).opening || {})[side.id] || {};
        ok(JSON.stringify(c.story.opening[side.id].enemy) === JSON.stringify(was.enemy) && JSON.stringify(c.story.opening[side.id].intent) === JSON.stringify(was.intent), 'its other parts as they were');
        elsewhereAsLoaded('story', 'nothing else in the file changed');
        ok($p('txPaper').querySelectorAll('h5').length === 3 && /First paragraph\./.test($p('txPaper').textContent), 'the reading view shows the situation report with it');
    });

    await t('a briefing part emptied leaves no empty list or object behind', async () => {
        await openTexts();
        clickTab('campaign');
        for (const p of PARTS) { clickRow(`story:${side.id}:${p}`); clearField(tf('textarea[data-f="0"]')); leave(); }
        ok(!(((C().story || {}).opening || {})[side.id]), 'the side\'s opening is gone with its last part', ((C().story || {}).opening || {})[side.id]);
        noEmpties('no empty string, list or object left behind');
        typeInto((clickRow(`story:${side.id}:intent`), tf('textarea[data-f="0"]')), 'Only this.', true);
        ok(JSON.stringify(C().story.opening[side.id]) === '{"intent":["Only this."]}', 'one part written again is all the side holds', C().story.opening[side.id]);
    });

    // (Ctrl+A, Delete, then new words, without leaving the field: one step, whose undo must put the key back where it stood in the file.)
    for (const [label, rowId, key] of [['the description', 'description', 'description'], ['a played side\'s only written briefing part', null, 'story']]) {
        await t(`${label} emptied and written again in one go: undo gives back the exact file`, async () => {
            await openTexts();
            clickTab('campaign');
            let id = rowId;
            if (!id) {
                // (A side whose opening is the only thing under "story", one part only: emptying it takes "story" out of the file.)
                M.model.edit(C(), 'test', o => { o.story = { opening: { [side.id]: { situation: ['Only part.'] } } }; });
                id = `story:${side.id}:situation`;
            }
            if (!(key in C())) return skip(label, `the campaign has no "${key}"`);
            const at = Object.keys(C()).indexOf(key), before = json(), depth = M.model.depth();
            clickRow(id);
            const ta = tf('textarea[data-f="0"]');
            clearField(ta);
            ok(!(key in C()), `emptied, "${key}" leaves the file`);
            typeInto(ta, 'Written again.');
            leave();
            ok(Object.keys(C()).indexOf(key) >= 0 && M.model.depth() === depth + 1, 'written again, one step', [Object.keys(C()).indexOf(key), M.model.depth() - depth]);
            M.model.undo();
            ok(Object.keys(C()).indexOf(key) === at, `undone, "${key}" stands where it stood among the file's keys`, [Object.keys(C()).indexOf(key), at]);
            sameText(json(), before, 'undo gives back the exact file');
        });
    }

    const trait = W.traits.traits.find(x => x.enemyText);
    await path('a trait renamed in its form: only that field under "wording"', async () => {
        await openTexts();
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        const name = fieldOf(item('trait:' + trait.id), 'Name');
        typeInto(name, 'Bold', true);
        typeInto(name, 'e');
        typeInto(name, 'r');
    }, c => {
        sameText(JSON.stringify(c.wording), JSON.stringify({ traits: { [trait.id]: { name: 'Bolder' } } }), 'the file has "wording" "traits" "<id>" "name" and nothing more');
        elsewhereAsLoaded('wording', 'nothing else in the file changed');
        ok(rowOf('trait:' + trait.id).querySelector('span').textContent === 'Bolder' && rowOf('trait:' + trait.id).querySelector('i').className === '', 'its row takes the name and a filled dot');
        ok($p('txState').textContent === 'this campaign\'s own' && removeButton().textContent === 'USE THE MOD\'S TEXT' && !removeButton().disabled, 'it is the campaign\'s own now, and can be given back');
        ok($p('txPaper').textContent.includes('Bolder'), 'the reading view shows it');
    });

    const award = W.awards.awards.find(a => a.kind === 'personal');
    await path('an award\'s points and the US Navy\'s name of it, each a field of its own', async () => {
        await openTexts();
        clickTab('medals');
        clickRow('award:' + award.id);
        typeInto(fieldOf(item('award:' + award.id), 'Promotion points'), String(award.points + 7), true);
        leave();
        typeInto(pairOf(item('award:' + award.id), (modNavy('usn') || {}).name), 'Test Cross', true);
    }, async c => {
        sameText(JSON.stringify(c.wording), JSON.stringify({ awards: { [award.id]: { points: award.points + 7 } }, awardNavies: { usn: { names: { [award.id]: 'Test Cross' } } } }),
                 'the points a number under "awards", the name under "awardNavies" "usn" "names", nothing more');
        const answer = await gameCheck();
        ok(answer.ok && !texts(answer).some(x => /wording/.test(x)), 'the game\'s check takes it, without a word about it', texts(answer).filter(x => /wording/.test(x)));
    }, { steps: 2 });

    await t('USE THE MOD\'S TEXT, and words typed back to the mod\'s, leave nothing behind', async () => {
        await openTexts();
        const kinds = [
            ['commanders', 'trait:' + trait.id, it => { typeInto(fieldOf(it, 'Name'), 'Rash', true); leave(); typeInto(fieldOf(it, 'What the player is told'), 'Charges.', true); }],
            ['medals', 'award:' + award.id, it => { typeInto(fieldOf(it, 'Promotion points'), '3', true); leave(); typeInto(pairOf(it, (modNavy('usn') || {}).name), 'Test Cross', true); }],
            ['commanders', 'navy:usn', () => { typeInto(rank('flag1'), 'Test Commodore', true); leave(); typeInto(rank('captain', true), 'Cpt', true); }],
            ['intel', 'intel:' + W.intel[0].key, it => typeInto(fieldOf(it, 'Text'), W.intel[0].text + ' Again.', true)],
            ['medals', 'cite:usn', it => typeInto(fieldOf(it, 'Signed by'), 'Test Signatory', true)],
        ];
        for (const [tab, id, edit] of kinds) {
            clickTab(tab);
            clickRow(id);
            edit(item(id));
            leave();
            ok(json() !== baseline && removeButton().textContent === 'USE THE MOD\'S TEXT' && !removeButton().disabled, `${id}: reworded, it can be given back`);
            const depth = M.model.depth();
            removeButton().click();
            sameText(json(), baseline, `${id}: USE THE MOD'S TEXT gives back the file as it loaded, no "wording" or "texts" key left`);
            ok(M.model.depth() === depth + 1 && removeButton().disabled && rowOf(id).querySelector('i').className === 'std', `${id}: one step, the row hollow again`);
            while (M.model.undo()) { /* the next kind from the file as it loaded */ }
        }
        // (The mod's words typed back: the campaign's are taken out, there is nothing to keep.)
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        const name = fieldOf(item('trait:' + trait.id), 'Name');
        typeInto(name, 'Rash', true);
        typeInto(name, trait.name, true);
        sameText(json(), baseline, 'a trait\'s name typed back to the mod\'s leaves no "wording"');
        clickTab('intel');
        clickRow('intel:' + W.intel[0].key);
        typeInto(tf('textarea[data-f="0"]'), W.intel[0].text + ' x', true);
        typeInto(tf('textarea[data-f="0"]'), W.intel[0].text, true);
        sameText(json(), baseline, 'a report\'s sentence typed back to the mod\'s leaves no "texts" key');
        clearField(tf('textarea[data-f="0"]'));
        sameText(json(), baseline, 'and emptied, the same: the mod\'s sentence is read');
    });

    // ---- Adding and removing ----
    await t('ADD and REMOVE only where the game allows them', async () => {
        await openTexts();
        clickTab('intel');
        ok($p('txAddButton').disabled && $p('txAddButton').textContent === 'THE GAME DECIDES WHAT IS REPORTED', 'Intelligence reports: no ADD', $p('txAddButton').textContent);
        clickRow('intel:' + W.intel[0].key);
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'a report is reworded only, never removed');
        clickTab('campaign');
        const fixed = rowIds().filter(id => id === 'description' || /^story:|^order:/.test(id) || id === 'cableTap').filter(id => !item(id).removable);
        const shownRemove = fixed.filter(id => { clickRow(id); return removeButton().style.display !== 'none'; });
        ok(fixed.length > 0 && !shownRemove.length, 'the description, a played side\'s briefing, a first order and the cable tap: no REMOVE', shownRemove);
        const have = new Set(Object.keys(C().texts || {})), offered = menuOpen();
        const wantKeys = W.textKeys.filter(k => !have.has(k.key)).map(k => 'text:' + k.key);
        ok(offered.join() === wantKeys.join(), 'ADD lists the texts the game reads that the campaign has not written, and only those', { offered: offered.slice(0, 6), want: wantKeys.slice(0, 6) });
        winKey($p('txSearch'), 'Escape');
        clickTab('medals');
        clickRow('award:' + award.id);
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'an award of the mod\'s: reworded or given back, not removed');
        const modAllied = W.awards.awards.find(a => a.kind === 'allied');
        clickRow('award:' + modAllied.id);
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'an allied award of the mod\'s: the same');
        clickRow('cite:usn');
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'a navy\'s citation wording of the mod\'s: the same');
        const medalsAdd = menuOpen();
        ok(medalsAdd[0] === 'allied' && medalsAdd.slice(1).every(x => x.startsWith('cite:') && !modCite(x.slice(5))), 'Medals: ADD an allied award, or the wording of a navy that has none', medalsAdd);
        winKey($p('txSearch'), 'Escape');
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'a trait: reworded only');
        clickRow('navy:usn');
        ok(removeButton().textContent === 'USE THE MOD\'S TEXT' && removeButton().disabled, 'a navy of the mod\'s: reworded only');
        ok(menuOpen().join() === 'navy', 'Commanders: ADD a navy, nothing else');
        winKey($p('txSearch'), 'Escape');
        ok(json() === baseline, 'looking changed nothing');
    });

    await t('a text the game reads: ADD writes nothing until typed, typing adds its key, REMOVE takes it out', async () => {
        await openTexts();
        clickTab('campaign');
        let offered = menuOpen();
        winKey($p('txSearch'), 'Escape');
        if (!offered.length) {
            // (The shipped campaigns write every text the game reads: one is given back to the mod first, and so offered again.)
            const given = W.textKeys.map(x => x.key).filter(x => typeof (C().texts || {})[x] === 'string').pop();
            clickRow('text:' + given);
            ok(removeButton().textContent === 'REMOVE' && !removeButton().disabled, `a written text (${given}) can be removed`);
            removeButton().click();
            ok(!(given in (C().texts || {})) && M.model.depth() === 1 && !rowOf('text:' + given), 'REMOVE takes its key out, one step, and its row');
            offered = menuOpen();
            ok(offered.join() === 'text:' + given, 'then ADD offers it again, and only it', offered);
        } else menuOpen();
        const k = offered[0].slice(5), start = json(), startTexts = Object.keys(JSON.parse(start).texts || {}), depth = M.model.depth();
        pick(offered[0]);
        ok(selected() === 'text:' + k && F.document.activeElement === tf('textarea[data-f="0"]'), 'the new text is shown, its field ready to type in', selected());
        ok(json() === start && M.model.depth() === depth, 'nothing is written until something is typed');
        typeInto(tf('textarea[data-f="0"]'), 'Our own words for it.');
        ok(C().texts[k] === 'Our own words for it.' && M.model.depth() === depth + 1, `typing writes "texts" "${k}", one step`, (C().texts || {})[k]);
        elsewhereAsLoaded('texts', 'nothing else in the file changed');
        ok(JSON.stringify(Object.keys(C().texts).filter(x => x !== k)) === JSON.stringify(startTexts), 'the other texts as they were');
        ok(removeButton().textContent === 'REMOVE' && !removeButton().disabled, 'it can be removed');
        leave();
        const written = json();
        removeButton().click();
        sameText(json(), start, 'REMOVE takes the key out again: the file as it was before ADD (no empty "texts" left)');
        ok(!rowOf('text:' + k), 'and its row goes');
        M.model.undo();
        sameText(json(), written, 'undo puts it back exactly');
        M.model.redo();
        sameText(json(), start, 'redo takes it out again');
        noEmpties('no empty string or object left behind');
    });

    await t('an allied award: ADD and REMOVE, its ribbon as the game reads it, its points left to the mod', async () => {
        await openTexts();
        clickTab('medals');
        const had = new Set(M.texts.items().map(i => i.id));
        menuOpen();
        pick('allied');
        const added = M.texts.items().find(i => i.allied !== undefined && !had.has(i.id));
        ok(isOpen() && added && M.model.depth() === 1 && selected() === added.id, 'ADD adds one, as one step, and shows it');
        const id = added.id, it = () => item(id), own = () => C().wording.alliedAwards[it().allied];
        ok(C().wording.alliedAwards.length === 1 && Object.keys(C().wording).join() === 'alliedAwards', 'written under "wording" "alliedAwards" only', C().wording);
        ok(!('deed' in own()), 'with no "deed": the game reads none', own());
        noEmpties('no empty string, list or object in it');
        ok(removeButton().textContent === 'REMOVE' && !removeButton().disabled, 'this campaign\'s own: it can be removed');
        const ribbon = () => fieldOf(it(), 'Ribbon, left to right'), points = () => fieldOf(it(), 'Promotion points');
        const generic = (W.awards.awards.find(a => a.id === 'allied_generic') || {}).points;
        ok(points().placeholder === String(generic), 'the points field shows allied_generic\'s points as its placeholder', [points().placeholder, generic]);
        clearField(points());
        ok(own().points === undefined && !it().problems().length, 'left empty, the points are no problem and leave no key', [own(), it().problems()]);
        let answer = await gameCheck();
        ok(answer.ok, 'the game takes it without points', answer.errors);
        leave();
        typeInto(ribbon(), '#abc red #12345', true);
        ok(it().problems().includes('Each ribbon colour is #RRGGBB.') && rowOf(id).classList.contains('bad'), 'a short or named colour is marked', it().problems());
        answer = await gameCheck();
        ok(!answer.ok, 'as the game refuses it', answer.errors);
        typeInto(ribbon(), '5A6A7A #FFD8D0BE #5A6A7A', true);
        ok(!it().problems().length, 'six or eight digits, with or without "#", are no problem', it().problems());
        answer = await gameCheck();
        ok(answer.ok, 'as the game takes them', answer.errors);
        const stripes = [...$p('txPaper').querySelectorAll('.ribbon span')].map(s => F.getComputedStyle(s).backgroundColor);
        ok(stripes.length === 3 && stripes[0] === 'rgb(90, 106, 122)' && stripes[1] === 'rgb(216, 208, 190)', 'the preview reads them as the game does (#AARRGGBB)', stripes);
        leave();
        removeButton().click();
        sameText(json(), baseline, 'REMOVE takes it out: no "wording" left');
        ok(!item(id), 'and it leaves the list');
    });

    await t('ADD a navy, give it what the game needs, its own citation wording; REMOVE takes each out', async () => {
        await openTexts();
        clickTab('commanders');
        menuOpen();
        pick('navy');
        const id = Object.keys((C().wording || {}).navies || {}).find(k => !modNavy(k));
        ok(id && M.model.depth() === 1 && selected() === 'navy:' + id, 'ADD adds a navy as one step and shows it', id);
        const it = () => item('navy:' + id);
        ok(it().removable && removeButton().textContent === 'REMOVE' && !removeButton().disabled, 'the campaign\'s own: REMOVE');
        ok(it().problems().some(p => /needs/.test(p)), 'what it still needs is said', it().problems());
        let answer = await gameCheck();
        ok(!answer.ok && texts(answer).some(x => x.includes(id)), 'and the game refuses it so', texts(answer).filter(x => x.includes(id)));
        const nation = (C().sides[0].nations || [])[0] || 'US';
        typeInto(fieldOf(it(), 'Nations'), nation, true); leave();
        typeInto(fieldOf(it(), 'First names, one a line'), 'Ivan\nPetr', true); leave();
        typeInto(fieldOf(it(), 'Family names, one a line'), 'Orlov\nVolkov', true); leave();
        const n = C().wording.navies[id];
        ok(JSON.stringify(n.nations) === JSON.stringify([nation]) && JSON.stringify(n.first) === '["Ivan","Petr"]' && JSON.stringify(n.last) === '["Orlov","Volkov"]', 'nations and names written as lists', n);
        ok(!it().problems().length, 'nothing more needed', it().problems());
        answer = await gameCheck();
        ok(answer.ok, 'the game takes the navy', answer.errors);
        noEmpties('no empty string, list or object in it');
        clickTab('medals');
        const offered = menuOpen();
        ok(offered.includes('cite:' + id), 'Medals: ADD offers its citation wording', offered);
        const before = json();
        pick('cite:' + id);
        ok(selected() === 'cite:' + id && JSON.stringify(Object.keys(C().wording.awardNavies[id])) === '["issuer"]', 'one step adds it, under "wording" "awardNavies"', C().wording.awardNavies);
        winKey(tf('input'), 'z', { ctrlKey: true });
        sameText(json(), before, 'Ctrl+Z in the window takes it back exactly');
        ok(!item('cite:' + id), 'and its row goes with it', M.texts.items().filter(i => i.id === 'cite:' + id).map(i => i.id));
        M.model.redo();
        clickTab('medals');
        ok(item('cite:' + id), 'redone, it is back');
        clickRow('cite:' + id);
        removeButton().click();
        sameText(json(), before, 'REMOVE takes the citation wording out');
        clickTab('commanders');
        clickRow('navy:' + id);
        removeButton().click();
        sameText(json(), baseline, 'REMOVE takes the navy out: no "wording" left');
        ok(!item('navy:' + id) && !item('cite:' + id), 'and neither is listed');
    });

    // ---- Intelligence reports ----
    const report = W.intel.find(e => e.key === 'intel.seaSurface') || W.intel.find(e => (e.names || []).length > 1);
    const mine = 'Seen at last: ' + report.names.map(n => `{${n}}`).join(' ') + '.';
    await path('an intelligence sentence reworded is written under "texts", and the game takes it', async () => {
        await openTexts();
        clickTab('intel');
        clickRow('intel:' + report.key);
        typeInto(tf('textarea[data-f="0"]'), mine, true);
    }, async c => {
        ok(c.texts[report.key] === mine, `"texts" "${report.key}" holds it`, c.texts[report.key]);
        elsewhereAsLoaded('texts', 'nothing else in the file changed');
        ok(JSON.stringify(Object.keys(c.texts).filter(k => k !== report.key)) === JSON.stringify(Object.keys(loaded.texts || {})), 'the other texts as they were');
        ok(!item('intel:' + report.key).problems().length, 'no problem with it');
        const paper = $p('txPaper').textContent;
        ok(paper.includes('Seen at last:') && !report.names.some(n => paper.includes(`{${n}}`)), 'the reading view fills its names in', paper);
        const answer = await gameCheck();
        ok(answer.ok, 'the game\'s check takes it', answer.errors);
    });

    await t('a sentence that drops a name or invents one is marked in the window and refused by the game', async () => {
        await openTexts();
        clickTab('intel');
        clickRow('intel:' + report.key);
        const ta = tf('textarea[data-f="0"]'), drop = report.names[0];
        typeInto(ta, report.text.replace(`{${drop}}`, 'some'), true);
        const it = item('intel:' + report.key);
        ok(it.problems().some(p => p.startsWith(`It drops {${drop}}`)) && rowOf(it.id).classList.contains('bad') && $p('txProblem').textContent.includes(`{${drop}}`), `dropping {${drop}} is marked`, it.problems());
        let answer = await gameCheck();
        ok(!answer.ok && (answer.errors || []).some(e => (e.text || '').includes(report.key)), 'the game\'s check refuses it, naming the report', (answer.errors || []).map(e => e.text));
        typeInto(ta, report.text + ' {nonsense}', true);
        ok(item(it.id).problems().some(p => p.includes('{nonsense}')), 'a name the game never fills in is marked', item(it.id).problems());
        answer = await gameCheck();
        ok(!answer.ok && (answer.errors || []).some(e => (e.text || '').includes(report.key)), 'and refused', (answer.errors || []).map(e => e.text));
        typeInto(ta, report.names.slice().reverse().map(n => `{${n}}`).join(', '), true);
        ok(!item(it.id).problems().length, 'every name kept, in any order: no problem');
        answer = await gameCheck();
        ok(answer.ok, 'and the game takes it', answer.errors);
    });

    // ---- Undo and redo ----
    await t('Ctrl+Z and Ctrl+Y in the window are the campaign\'s undo and give back the exact file', async () => {
        await openTexts();
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        const files = [json()];
        typeInto(fieldOf(item('trait:' + trait.id), 'Name'), 'One', true); leave(); files.push(json());
        typeInto(fieldOf(item('trait:' + trait.id), 'What the player is told'), 'Two.', true); files.push(json());
        clickTab('campaign');
        clickRow('description');
        typeInto(tf('textarea[data-f="0"]'), 'Three.', true); files.push(json());
        ok(M.model.depth() === 3 && new Set(files).size === 4, 'three fields, three steps', M.model.depth());
        const field = tf('textarea[data-f="0"]');
        for (let i = 2; i >= 0; i--) { winKey(F.document.activeElement && $p('texts').contains(F.document.activeElement) ? F.document.activeElement : field, 'z', { ctrlKey: true }); sameText(json(), files[i], `Ctrl+Z ${3 - i} gives back the file before step ${i + 1}`); }
        ok(tf('textarea[data-f="0"]').value === String(loaded.description || ''), 'the field shows what the file holds again', tf('textarea[data-f="0"]').value.slice(0, 60));
        ok(/^Undone: /.test(said()), 'the page says what it undid', said());
        for (let i = 1; i <= 3; i++) { winKey(tf('textarea[data-f="0"]'), 'y', { ctrlKey: true }); sameText(json(), files[i], `Ctrl+Y ${i} gives back the file after step ${i}`); }
        ok(tf('textarea[data-f="0"]').value === 'Three.', 'and the field follows', tf('textarea[data-f="0"]').value);
        leave();
        $p('undo').click();
        sameText(json(), files[2], 'the top strip\'s UNDO, the window open, the same');
        ok(tf('textarea[data-f="0"]').value === String(loaded.description || ''), 'and the window follows it');
    });

    // ---- Markup ----
    await t('markup typed in a name or a text is shown as written, never run', async () => {
        await openTexts();
        testEnv.xss = 0;
        const bad = n => `<img src="x" data-xss="${n}" onerror="parent.testEnv.xss=1">`;
        const live = () => F.document.querySelectorAll('[data-xss]').length;
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        typeInto(fieldOf(item('trait:' + trait.id), 'Name'), bad(1), true);
        leave();
        await settled(() => $p('txTitle').textContent === bad(1), 'the title');
        ok(!live() && rowOf('trait:' + trait.id).querySelector('span').textContent === bad(1) && $p('txTitle').textContent === bad(1) && $p('txPaper').textContent.includes(bad(1)), 'a trait\'s name: as written in the row, the title and the reading view',
           [live(), rowOf('trait:' + trait.id).querySelector('span').textContent, $p('txTitle').textContent]);
        menuOpen();
        pick('navy');
        const navy = Object.keys(C().wording.navies).find(k => !modNavy(k));
        typeInto(fieldOf(item('navy:' + navy), 'Navy'), bad(2), true);
        leave();
        await settled(() => $p('txTitle').textContent === bad(2), 'the title');
        ok(!live() && rowOf('navy:' + navy).querySelector('span').textContent === bad(2) && $p('txTitle').textContent === bad(2), 'a navy\'s name: as written in the row and the title', [live(), $p('txTitle').textContent]);
        clickTab('medals');
        menuOpen();
        pick('allied');
        const allied = M.texts.items().find(i => i.allied !== undefined);
        typeInto(fieldOf(allied, 'Name'), bad(3), true);
        leave();
        await settled(() => $p('txTitle').textContent === bad(3), 'the title');
        ok(!live() && $p('txTitle').textContent === bad(3) && $p('txPaper').textContent.includes(bad(3)), 'an allied award\'s name: as written', [live(), $p('txTitle').textContent]);
        clickTab('campaign');
        clickRow(`story:${side.id}:situation`);
        typeInto(tf('textarea[data-f="0"]'), bad(4), true);
        clickTab('intel');
        clickRow('intel:' + report.key);
        typeInto(tf('textarea[data-f="0"]'), bad(5) + ' ' + report.names.map(n => `{${n}}`).join(' '), true);
        ok(!live() && $p('txPaper').textContent.includes(bad(5)), 'a report: as written in the reading view');
        clickTab('campaign');
        clickRow(`story:${side.id}:situation`);
        ok(!live() && $p('txPaper').textContent.includes(bad(4)), 'a briefing paragraph: as written');
        await pause(300);
        ok(!testEnv.xss && !live(), 'no markup of it ever ran', testEnv.xss);
    });

    // ---- Speed ----
    await t(`a key in a long text and a tab switch within ${REDRAW_MS} ms`, async () => {
        await openTexts();
        clickTab('campaign');
        clickRow('description');
        const ta = tf('textarea[data-f="0"]');
        typeInto(ta, LONG + '\n\n' + LONG, true);
        const keys = [];
        for (let i = 0; i < 9; i++) { const a = F.performance.now(); typeInto(ta, 'x'); keys.push(F.performance.now() - a); }
        const order = ['medals', 'commanders', 'intel', 'campaign'], switches = [];
        for (let i = 0; i < 12; i++) { const a = F.performance.now(); clickTab(order[i % 4]); switches.push(F.performance.now() - a); }
        const median = l => l.sort((x, y) => x - y)[l.length >> 1], key = median(keys), sw = median(switches);
        R.measured[scene] = Object.assign(R.measured[scene] || {}, { textsKeyMs: key, textsTabMs: sw });
        ok(key <= REDRAW_MS, `a key in a text of ${(LONG.match(/\S+/g).length * 2).toLocaleString('en')} words within ${REDRAW_MS} ms`, `${key.toFixed(1)} ms`);
        ok(sw <= REDRAW_MS, `a tab switch within ${REDRAW_MS} ms`, `${sw.toFixed(1)} ms (the slowest ${Math.max(...switches).toFixed(1)} ms)`);
    });

    // ---- The intelligence preview with this campaign's places ----
    await t('an intelligence report reads with this campaign\'s places', async () => {
        await openTexts();
        clickTab('intel');
        const sides = C().sides, me = sides.find(playable), them = sides.find(s => s !== me);
        const port = (C().bases.filter(b => b.side === them.id).find(b => b.kind !== 'AirBase') || {}).name;
        clickRow('intel:intel.seaSurface');
        const paper = $p('txPaper').textContent;
        ok(paper.includes(port), 'a group at sea is off the enemy\'s own port', [port, paper]);
        if (!/Vladivostok/.test(port)) ok(!/Vladivostok/.test(paper), 'not off a port of another campaign', paper);
        ok(/For example/.test(paper), 'and the window says it is an example', paper);
    });

    // ---- A never-played side's briefing ----
    await t('an opening briefing for each side the player can play, none for a side never played', async () => {
        await openTexts();
        const sides = C().sides, never = sides.filter(s => !playable(s));
        ok(sides.filter(playable).every(s => PARTS.every(p => item(`story:${s.id}:${p}`) && item(`story:${s.id}:${p}`).fixed)), 'every playable side has its three parts',
           M.texts.items().filter(i => i.id.startsWith('story:')).map(i => i.id));
        if (!never.length) return skip('a side never played', 'every side of this campaign can be played');
        ok(never.every(s => !M.texts.items().some(i => i.id.startsWith(`story:${s.id}:`) && !(((C().story || {}).opening || {})[s.id] || {})[i.id.split(':')[2]])), 'a side the AI plays has none to write', never.map(s => s.id));
    });
    await t('a never-played side\'s briefing already in the file is listed as not read, and REMOVE takes it out', async () => {
        const ai = C().sides.find(s => !playable(s));
        if (!ai) return skip('a never-played side\'s briefing', 'every side of this campaign can be played');
        M.model.edit(C(), 'test', o => { o.story = Object.assign({}, o.story, { opening: Object.assign({}, (o.story || {}).opening, { [ai.id]: { situation: ['Never read.'] } }) }); });
        await openTexts();
        const it = item(`story:${ai.id}:situation`);
        ok(it && it.group === 'Not read by the game' && it.removable && !it.fixed, 'listed under "Not read by the game", removable', it && [it.group, it.removable, it.fixed]);
        ok(!item(`story:${ai.id}:enemy`), 'its empty parts are not offered');
        M.texts.select(it.id);
        const depth = M.model.depth();
        removeButton().click();
        ok(!(((C().story || {}).opening || {})[ai.id]) && M.model.depth() === depth + 1, 'REMOVE takes it out, one undo step', (C().story || {}).opening);
        ok(!item(it.id), 'and it leaves the list');
    });

    // ---- The admiral ranks the game reads ----
    let navy = null;
    await path('a navy\'s admiral and fleet admiral are reworded, and the game takes them', async () => {
        await openTexts();
        clickTab('commanders');
        navy = M.texts.items().find(i => i.id.startsWith('navy:') && !i.removable).navy;
        clickRow('navy:' + navy);
        const labels = [...$p('txFields').querySelectorAll('.pair.rank label')].map(l => l.textContent);
        ok(labels.includes('Admiral (if any)') && labels.includes('Fleet admiral (if any)') && labels.length === 6, 'six rank rows, the top two optional', labels);
        typeInto(rank('admiral'), 'Test Admiral', true);
        leave();
        typeInto(rank('fleet_admiral', true), 'T.F.Adm.', true);
    }, async c => {
        const ranks = c.wording.navies[navy].ranks;
        sameText(JSON.stringify(c.wording), JSON.stringify({ navies: { [navy]: { ranks: { admiral: 'Test Admiral', fleet_admiralShort: 'T.F.Adm.' } } } }), 'written as "admiral" and "fleet_admiralShort", nothing more');
        const answer = await gameCheck();
        ok(answer.ok && ranks, 'the game\'s check takes them', answer.errors);
    }, { steps: 2 });

    // ---- Saved and loaded again ----
    await t('saved and loaded again: the same campaign, and the window shows it as the campaign\'s own', async () => {
        await openTexts();
        clickTab('campaign');
        clickRow('description');
        typeInto(tf('textarea[data-f="0"]'), 'Saved description.\n\nIn two paragraphs.', true); leave();
        clickRow(`story:${side.id}:enemy`);
        typeInto(tf('textarea[data-f="0"]'), 'The enemy, saved.\n\nAnd again.', true); leave();
        const offered = menuOpen(), k = offered.length ? offered[0].slice(5) : null;
        if (k) { pick('text:' + k); typeInto(tf('textarea[data-f="0"]'), 'A saved text.'); leave(); } else winKey($p('txSearch'), 'Escape');
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        typeInto(fieldOf(item('trait:' + trait.id), 'Name'), 'Saved trait', true); leave();
        clickRow('navy:usn');
        typeInto(rank('flag1'), 'Saved Commodore', true); leave();
        clickTab('medals');
        clickRow('award:' + award.id);
        typeInto(fieldOf(item('award:' + award.id), 'Promotion points'), String(award.points + 1), true); leave();
        menuOpen();
        pick('allied');
        clickTab('intel');
        clickRow('intel:' + report.key);
        typeInto(tf('textarea[data-f="0"]'), mine, true); leave();
        const before = await gameCheck();
        ok(before.ok, 'the game\'s check takes all of it', before.errors);
        const edited = json();
        const answer = await M.S.save();
        ok(answer && answer.ok, 'it saves', answer && answer.errors);
        sameText(JSON.stringify(JSON.parse(await fileText(M.model.folder))), edited, 'campaign.json holds the campaign as the page had it');
        await openPage(M.model.folder);
        sameText(json(), edited, 'loaded again, the page holds the very campaign saved');
        await openTexts();
        const wantOwn = ['description', `story:${side.id}:enemy`, ...(k ? ['text:' + k] : []), 'trait:' + trait.id, 'navy:usn', 'award:' + award.id, 'intel:' + report.key];
        // (A briefing's dot is its side's colour: its field says it is written.)
        const notOwn = wantOwn.filter(id => { const it = item(id); if (!it) return true; clickTab(it.tab); clickRow(id); return it.look === 'briefing' ? !tf('textarea[data-f="0"]').value : rowOf(id).querySelector('i').className !== ''; });
        ok(!notOwn.length, 'each text written shows as the campaign\'s own', notOwn);
        clickTab('commanders');
        clickRow('trait:' + trait.id);
        ok(fieldOf(item('trait:' + trait.id), 'Name').value === 'Saved trait', 'the trait\'s field holds the saved name');
        clickTab('medals');
        ok(M.texts.items().some(i => i.allied !== undefined), 'the allied award is listed');
        ok(M.model.changes() === 0 && !M.model.canUndo(), 'nothing to save or undo');
    });
}

// ==== GROUPS-END ====

// ==== Supply, Patrol routes and Opening moves: only what the game reads, and clicks that don't fire on a pan ====
// A press on the globe that moves before it comes up is a pan: nothing of the campaign changes.
function panFrom(lat, lon) {
    const a = screenOf(lat, lon), map = $p('map');
    mouse(map, 'mousemove', a[0], a[1], 0);
    mouse(map, 'mousedown', a[0], a[1]);
    mouse(map, 'mousemove', a[0] + 30, a[1] + 20);
    mouse(map, 'mousemove', a[0] + 60, a[1] + 40);
    mouse(map, 'mouseup', a[0] + 60, a[1] + 40, 0);
    M.draw.paint();
}
async function seaTests() {
    const R = M.R, S = M.S;
    await t('rules: the merchant pool takes any share of 0 or more', () => {
        ok(R.merchantPoolRefused('1.2') === null && R.merchantPoolRefused('0') === null && R.merchantPoolRefused('0.5') === null, 'above 1 too (LaneFlow.StartShareOf takes it as given)');
        ok(R.merchantPoolRefused('-0.1') === 'The merchant pool is a number, 0 or more; 0 means the default.' && R.merchantPoolRefused('') && R.merchantPoolRefused('x'), 'below 0, empty or not a number is refused', R.merchantPoolRefused('-0.1'));
    });
    const sideNo = id => C().sides.findIndex(s => s.id === id);
    const depot = C().bases.find(b => b.depot);
    if (depot) await t('Supply: a depot offers only what the game reads', () => {
        tool('supply'); S.sideTab = sideNo(depot.side); M.S.openPanel();
        press(`[data-act="depot"][data-arg="${F.CSS.escape(depot.id)}"]`);
        ok(!q1('[data-key="depot.convoys"]') && !q1('[data-key="depot.escorts"]'), 'no Convoys or Escorts field (the game reads them only for an older save)');
        ok(q1('[data-key="depot.airlifts"]') && q1('[data-key="depot.production"]'), 'Airlifts and Production');
        const head = q1('.card.sel small').textContent, flights = depot.airlifts > 0 ? depot.airlifts : 1;
        ok(head.startsWith(`${flights} airlift flight${flights === 1 ? '' : 's'}${depot.airlifts > 0 ? '' : ' (game default)'} · production`), 'the head says the flights the game flies (Airlift.FlightsAt)', head);
        ok(!/convoys|escorts/.test(head), 'and nothing of convoys or escorts', head);
    });
    else skip('Supply: a depot', 'no depot');
    // (A base no one names made a depot with the old keys: "No longer a depot" takes them with it, or Validate refuses the base.)
    const plain = C().bases.find(b => !b.depot && b.kind !== 'AirBase' && !C().bases.some(x => x.supplyFrom === b.id) && !R.usedBy(b.id, b).some(u => /^(aircraftYards|yards)/.test(u)) && !(C().fleets || []).some(f => f.depot === b.id));
    if (plain) {
        // (The base made an old depot first; then the way off it: one step, which undo takes back to the old keys.)
        const offDepot = (name, act) => t(name, () => {
            M.model.edit(plain, 'test', o => { o.depot = true; o.convoys = 4; o.escorts = 2; });
            ok(R.depotInUse(plain) === null, `${name}: convoys and escorts hold no base a depot`, R.depotInUse(plain));
            const before = json(), depth = M.model.depth();
            act();
            ok(!plain.depot && !('convoys' in plain) && !('escorts' in plain), `${name}: no depot, no convoys, no escorts`, frozen(plain));
            ok(M.model.depth() === depth + 1, `${name}: one undo step`, M.model.depth() - depth);
            M.model.undo();
            sameText(json(), before, `${name}: undo gives back the old depot with its keys`);
        });
        await offDepot('Supply: No longer a depot takes its old convoys and escorts', () => {
            tool('supply'); S.sideTab = sideNo(plain.side); M.S.openPanel();
            press(`[data-act="depot"][data-arg="${F.CSS.escape(plain.id)}"]`);
            press('[data-act="undepot"]');
        });
        await offDepot('Bases: the Depot tick off takes its old convoys and escorts', () => { select('base', plain); press('[data-tick="depot"]'); });
    } else skip('No longer a depot', 'no base free to be made one');

    // ---- Landings: one group, one landing ----
    const invasions = C().invasions || [];
    const inv = invasions[0];
    if (inv) await t('rules: a group another landing names is refused (StateFactory.OpeningInvasions)', () => {
        ok(R.landingRefused(M.clone(inv), inv) === R.landingRefused(inv, inv) && !/already\.$/.test(R.landingRefused(inv, inv) || ''), 'a landing is not refused for its own groups', R.landingRefused(inv, inv));
        ok(R.landingRefused(M.clone(inv)) === `${inv.landing} is the landing group of another landing already.`, 'a second landing by the same group', R.landingRefused(M.clone(inv)));
        const second = invasions.find(o => o !== inv && o.landing !== inv.escort);
        const sameSide = second && inv.escort && (C().forces.find(f => f.name === second.landing) || {}).side === (C().forces.find(f => f.name === inv.escort) || {}).side;
        if (sameSide) ok(R.landingRefused(Object.assign(M.clone(second), { escort: inv.escort }), second) === `${inv.escort} escorts the landing by ${inv.landing} already.`, 'an escort another landing has', R.landingRefused(Object.assign(M.clone(second), { escort: inv.escort }), second));
        else skip('an escort another landing has', 'no second landing of the escort\'s side');
        tool('opening'); select('invasion', inv); M.S.openPanel();
        const offered = [...body().querySelectorAll('select[data-key="inv.escort"] option, select[data-key="inv.landing"] option')].map(o => o.value);
        const others = invasions.filter(o => o !== inv).flatMap(o => [o.landing, o.escort]).filter(n => n && n !== inv.landing && n !== inv.escort);
        ok(!others.some(n => offered.includes(n)), 'the picks leave out the groups other landings name', others.filter(n => offered.includes(n)));
    });
    else skip('landings', 'no landing');
    const escorted = invasions.find(i => i.escort);
    if (escorted) await t('rules: a landing\'s escort keeps a route only with a note (it joins the landing at the start)', () => {
        const f = C().forces.find(x => x.name === escorted.escort);
        ok(new RegExp(`^${reEsc(f.name)} escorts the landing by ${reEsc(escorted.landing)}: its ships join that landing at the start`).test(R.patrolForceNote(f) || ''), 'patrolForceNote', R.patrolForceNote(f));
        const free = C().forces.find(x => x.type === 'Surface' && !invasions.some(i => i.escort === x.name));
        ok(R.patrolForceNote(free) === null, 'none for a group no landing has as escort');
    });
    else skip('an escort\'s route', 'no escorted landing');

    // ---- Opening moves: a base for an open form, never for a landing chosen before it; a pan changes nothing ----
    const entry = (C().enemyLandings || []).findIndex(e => e.target && !e.beach);
    const enemyOf = side => C().bases.find(b => b.side !== side && b.id !== (inv || {}).target && !C().bases.some(o => o !== b && km([o.lat, o.lon], [b.lat, b.lon]) < 60));
    if (inv && entry >= 0) await t('Opening moves: a base clicked for an open enemy form never retargets the landing chosen before', () => {
        tool('opening'); select('invasion', inv); M.S.openPanel();
        press(`[data-act="entry"][data-arg="enemyLandings:${entry}"]`);
        ok(!S.selected, 'opening the form lets the landing go', S.selected && S.selected.kind);
        const before = json(), b = enemyOf(C().enemyLandings[entry].side);
        S.selected = { kind: 'invasion', ref: inv };      // (as if chosen again with the form open)
        ok(M.opening.openingBase(b), 'the base is taken');
        ok(json() === before && S.enemyForm.e.target === b.id, 'by the form, the landing untouched', [S.enemyForm.e.target, inv.target]);
    });
    else skip('Opening moves: an enemy form', 'no landing or no big landing at a base');
    const target = inv && enemyOf((C().forces.find(f => f.name === inv.landing) || {}).side);
    if (inv && target) {
        await t('Opening moves: a press near a base that pans changes nothing', () => {
            tool('opening'); select('invasion', inv); look(target.lat, target.lon, 40);
            const before = json();
            panFrom(target.lat, target.lon);
            ok(json() === before && inv.target !== target.id, 'the landing keeps its target', inv.target);
        });
        await path('Opening moves: a click on an enemy base retargets the chosen landing', () => { tool('opening'); select('invasion', inv); clickMap(target.lat, target.lon, 40); },
            j => ok(j.invasions[0].target === target.id || said(), 'it lands there now (or the page says why not)', [j.invasions[0].target, said()]));
    } else skip('Opening moves: the globe', 'no lone enemy base');

    // ---- Patrol routes: a press on a leg that pans puts no point there ----
    // ((Campaign editor 1.1, P1) A leg whose middle nothing else stands near: since 1.0.4 Hold the Gap's first route ends 60 km from the
    // middle of its first leg, so a press there grabs that point (a drag moves it, a click picks it), as it should.)
    const legClear = (r, i) => {
        const a = r.points[i], b = r.points[i + 1], mid = [(a[0] + b[0]) / 2, (cont(a[1]) + cont(b[1])) / 2];
        const near = [...(C().patrols || []).flatMap(p => p.points || []), ...C().bases.map(x => [x.lat, x.lon]), ...(C().forces || []).filter(f => f.at).map(f => f.at)];
        return near.every(p => km([p[0], cont(p[1])], mid) > 150);
    };
    let leg = 0;
    const route = (C().patrols || []).find(r => { for (let i = 0; i + 1 < (r.points || []).length; i++) if (legClear(r, i)) { leg = i; return true; } return false; });
    if (route) {
        const legMiddle = () => {
            const [a, b] = route.points.slice(leg, leg + 2);
            look((a[0] + b[0]) / 2, (cont(a[1]) + cont(b[1])) / 2, 12);
            const pa = screenOf(a[0], a[1]), pb = screenOf(b[0], b[1]), box = $p('map').getBoundingClientRect();
            if (!pa || !pb) throw new Error('the leg is round the back of the globe');
            return [(pa[0] + pb[0]) / 2, (pa[1] + pb[1]) / 2, box];
        };
        await t('Patrol routes: a press on a leg that pans adds no point', () => {
            tool('patrols'); select('patrol', route); M.draw.paint();
            const [x, y] = legMiddle(), map = $p('map'), before = json();
            mouse(map, 'mousemove', x, y, 0);
            mouse(map, 'mousedown', x, y);
            mouse(map, 'mousemove', x + 40, y + 30);
            mouse(map, 'mouseup', x + 40, y + 30, 0);
            ok(json() === before, 'the route is as it was', route.points.length);
        });
        const points = route.points.length;
        await path('Patrol routes: a click on a leg adds a point', () => {
            tool('patrols'); select('patrol', route); M.draw.paint();
            const [x, y] = legMiddle(), map = $p('map');
            mouse(map, 'mousemove', x, y, 0);
            mouse(map, 'mousedown', x, y);
            mouse(map, 'mouseup', x, y, 0);
        }, j => ok(j.patrols[C().patrols.indexOf(route)].points.length === points + 1, 'one point more', j.patrols[C().patrols.indexOf(route)].points.length));
    } else skip('Patrol routes: legs', 'no route with a leg clear of other things');
}

// ==== The sea's windows edited (packages 2 and 3): sectors, fleets, straits, crossings, supply, patrol routes, opening moves ====
// Every change is measured on the campaign and its sea regions together (the regions are their own file, under the same undo): it is one
// step, undo gives back both exactly, redo the very edit. Every refusal changes neither and says why in the page's words, which mirror
// the game's rules (rules.js names each).
const regionsNow = () => JSON.stringify(M.model.regions);
// The page's module as it is now: a reload (openPage) brings new instances, and a group's later tests must not reach into the old frame.
const live = name => new Proxy({}, { get: (_, k) => M[name][k], set: (_, k, v) => { M[name][k] = v; return true; } });
const both = () => JSON.stringify([M.model.C, M.model.regions]);
const MARKUP = '<img src=x onerror="window.__ran=1">Test<b>bold</b>';

async function pathOf(name, act, check, o = {}) {
    await t(name, async () => {
        const before = both(), depth = M.model.depth();
        M.S.say('');
        await act();
        const after = both();
        ok(after !== before, `${name}: changes the campaign or its sectors`, said() ? `the page said: ${said()}` : undefined);
        const [j, r] = JSON.parse(after);
        if (check) await check(j, r);
        const steps = M.model.depth() - depth, want = o.steps || 1;
        ok(steps === want, `${name}: ${want} undo step${want > 1 ? 's' : ''}`, `${steps} steps`);
        while (M.model.depth() > depth) M.model.undo();
        sameText(both(), before, `${name}: undo gives back the exact campaign and sectors`);
        for (let i = 0; i < steps; i++) M.model.redo();
        sameText(both(), after, `${name}: redo gives back the exact edit`);
    });
}
// The first item of a list the campaign does not have yet (a new campaign has none of these lists, East Asia 1985 no straits): the
// list is taken away first, as a step of its own that calm() takes back with the key in its place, then the page makes it again with
// its first item. Undo and redo of that one step must give back the very item: a list made afresh on redo would leave the item behind
// in the old one and save an empty list.
function withoutList(owner, key) {
    if (!owner || !(key in owner)) return;
    const was = owner[key], order = Object.keys(owner);
    M.model.run({ label: `Test: no ${key}`, do: () => { delete owner[key]; }, undo: () => {
        const now = Object.assign({}, owner);
        for (const k of Object.keys(owner)) delete owner[k];
        for (const k of order) if (k === key || k in now) owner[k] = k === key ? was : now[k];
        for (const k of Object.keys(now)) if (!(k in owner)) owner[k] = now[k];
    } });
}
// (owner: where the list lives in the campaign, from the campaign's text too: j => j.landWar.rail. The step that takes it away comes
// before the test's own, outside it, and calm() after the test takes it back.)
async function firstOf(name, owner, key, act, check) {
    withoutList(owner(C()), key);
    const none = !(key in owner(C()));
    await pathOf(name, act, j => {
        ok(none, `the campaign had no "${key}" before`);
        const list = owner(j)[key];
        ok(Array.isArray(list) && list.length === 1, `"${key}" made, holding the one item`, list);
        if (check) return check(j, list[0]);
    });
}
async function refusedOf(name, act, want) {
    await t(name, async () => {
        const before = both(), depth = M.model.depth();
        M.S.say('');
        let thrown = '';
        try { await act(); } catch (error) { thrown = error.message; }
        ok(both() === before && M.model.depth() === depth, `${name}: changes nothing`, both() === before ? `${M.model.depth() - depth} steps` : firstDifference(JSON.parse(both()), JSON.parse(before)));
        const text = thrown || said();
        ok(want instanceof RegExp ? want.test(text) : text === want, `${name}: says "${want}"`, `it said: "${text}"`);
    });
}
// The page's own question answered: a name typed (or left), then the answer at that place (0 the first). Returns what the window said
// against the name when its first answer could not be given. (A click on the globe takes the focus off the name box in a browser; a
// synthetic one doesn't, so the box is let go here as the click would.)
async function answer(name, at = 0) {
    await until(() => $p('dialog').classList.contains('open'), 10000, 'the page\'s question did not open');
    if (name != null) { const input = $p('dialogName'); input.value = name; input.dispatchEvent(new F.Event('input', { bubbles: true })); }
    const button = $p('dialog').querySelector(`[data-answer="${at}"]`), why = $p('dialogRefused') ? $p('dialogRefused').textContent : '';
    if (button.disabled) return why || 'disabled';
    button.click();
    await until(() => !$p('dialog').classList.contains('open'), 5000, 'the question did not close');
    for (let i = 0; i < 3; i++) await tick();
    if (F.document.activeElement && F.document.activeElement !== F.document.body) F.document.activeElement.blur();
    return '';
}
function mouseN(target, type, x, y, buttons, detail) {
    target.dispatchEvent(new F.MouseEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons, detail, view: F }));
}
// A point stored where it was clicked: within 0.02 degrees, its longitude on the theatre's own run (past 180 on a Pacific theatre).
// (A click lands on a whole pixel, as a mouse's does: at 20 pixels a degree that is up to 0.07 degrees of longitude at 33° N.)
const CLICK_DEG = 0.07;
// (A pixel is more degrees of longitude away from the equator.)
const at = (p, want, tol = 0.02) => !!p && Math.abs(p[0] - want[0]) < tol && Math.abs(p[1] - cont(want[1])) < tol / Math.max(0.2, Math.cos(want[0] * Math.PI / 180));
const square = (c, h) => [[c[0] - h, c[1] - h], [c[0] - h, c[1] + h], [c[0] + h, c[1] + h], [c[0] + h, c[1] - h]];
// Inside an area of a sector already drawn (the game gives a pixel in two areas to the first listed region: a new sector, listed last,
// gets none of it).
function inAnArea(lat, lon) {
    const inside = (poly) => {
        let yes = false;
        for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
            const yi = poly[i][0], xi = cont(poly[i][1]), yj = poly[j][0], xj = cont(poly[j][1]);
            if ((yi > lat) !== (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) yes = !yes;
        }
        return yes;
    };
    return M.R.regionList().some(r => (r.areas || []).some(inside));
}
// Open sea inside the theatre in a sector, far from bases and outside every area drawn: the middle of a square of side 2h all at sea.
function openSquare(h, prefer = []) {
    const R = M.R, isLand = M.maps.isLand, b = C().bounds;
    const fits = c => !!c && [[0, 0], [-1, -1], [-1, 1], [1, 1], [1, -1], [0, 1], [1, 0], [0, -1], [-1, 0]].every(([u, v]) => { const p = [c[0] + u * h, c[1] + v * h]; return R.insideBounds(p[0], p[1]) && !isLand(p[0], p[1]) && !inAnArea(p[0], p[1]); })
        && !C().bases.some(x => km([x.lat, x.lon], c) < 150) && !!M.maps.sectorAt(c[0], c[1]);
    for (const c of prefer) if (fits(c)) return c;
    for (let lat = Math.ceil(b.latMin) + 2; lat < b.latMax - 2; lat += 1.5)
        for (let lon = Math.ceil(b.lonMin) + 2; lon < b.lonMax - 2; lon += 1.5) if (fits([lat, lon])) return [lat, lon];
    return null;
}
// Land far from any sea: a square of side 2h all land.
function drySquare(h) {
    const isLand = M.maps.isLand, l = land();
    if (l.none) return null;
    for (let i = 0; i < l.n; i += 7) {
        const c = [l.centres[i * 2], l.centres[i * 2 + 1]];
        let dry = true;
        for (let u = -2; u <= 2 && dry; u++) for (let v = -2; v <= 2 && dry; v++) if (!isLand(c[0] + u * h, c[1] + v * h) || !M.R.insideBounds(c[0] + u * h, c[1] + v * h)) dry = false;
        if (dry) return c;
    }
    return null;
}
// Points for a new area or strait through the model (sectors' own functions), its name answered.
async function sketchThrough(mode, points, name) {
    M.S.seaMode = null;
    M.sea.setSeaMode(mode, '');
    for (const p of points) M.sea.sketchClick({ lat: p[0], lon: cont(p[1]) });
    const done = M.sea.sketchDone();
    if (mode !== 'area') await answer(name);
    await done;
}
// The same through the page: its button, a click on the globe for each point, Enter, the name in the page's question.
async function sketchByPointer(act, points, name, ppd = 20) {
    tool('sectors');
    press(`[data-act="${act}"]`);
    for (const p of points) clickMap(p[0], p[1], ppd);
    key('Enter');
    if (name != null) await answer(name);
}
function reshapeOn(kind, ref) {
    tool('sectors');
    M.S.select(kind, ref, false);
    M.S.openPanel();
    if (M.S.seaMode !== 'reshape') press('[data-act="reshape"]');
    M.draw.paint();
}
// The Check asked now, as the window's button does; the game's answer.
async function checkNow() {
    await until(() => !M.S.check.busy, 90000, 'a Check still running');
    await M.S.runCheck();
    await until(() => !M.S.check.busy, 90000, 'the Check did not come');
    return M.S.check.answer || { ok: false, errors: [{ text: M.S.check.error }], warnings: [] };
}
// Nothing a name brings runs: no element of it in the window, its words shown as words.
async function markupInert(where, label) {
    await pause(60);
    ok(F.__ran === undefined, `${label}: markup in a name does not run`);
    ok(!where.querySelector('img'), `${label}: no element of it in the window`);
    ok(where.textContent.includes(MARKUP), `${label}: its text shown as it is`, where.textContent.slice(0, 300));
}
const noteText = () => [...body().querySelectorAll('.note')].map(n => n.textContent);
const sideIndex = id => C().sides.findIndex(s => s.id === id);
const medianOf = (fn, n = 7) => { const all = []; for (let i = 0; i < n; i++) { const a = F.performance.now(); fn(); all.push(F.performance.now() - a); } return all.sort((x, y) => x - y)[n >> 1]; };
// A point carried on the globe, timed: each move and the frame it asks for. Esc then drops the carry: nothing changes.
function timedDrag(from) {
    const [x, y] = screenOf(from[0], from[1]), map = $p('map'), moves = [];
    mouse(map, 'mousemove', x, y, 0);
    mouse(map, 'mousedown', x, y);
    for (let i = 1; i <= 7; i++) {
        const a = F.performance.now();
        mouse(map, 'mousemove', x + i * 6, y + i * 3);
        M.draw.paint();
        moves.push(F.performance.now() - a);
    }
    key('Escape');
    mouse(map, 'mouseup', x + 42, y + 21, 0);
    M.draw.paint();
    return moves.sort((a, b) => a - b)[3];
}
function measure(k, v) { (R.measured[scene] = R.measured[scene] || {})[k] = v; }

// ---- Sea sectors ----
async function sectorsTests() {
    const R = live('R'), S = live('S');
    if (!M.model.regions) return skip('sectors', 'no sea regions in this campaign');
    const pacific = C().bounds.lonMax > 180;
    const c = openSquare(0.6);
    if (!c) return ok(false, 'a stretch of open sea to draw on', 'none found');
    const pts = square(c, 0.6), n0 = R.regionList().length;
    await pathOf('a sector drawn on the globe: clicks, Enter, its name', () => sketchByPointer('drawSector', pts, 'Test sea'), (j, r) => {
        const made = r.regions[r.regions.length - 1];
        ok(r.regions.length === n0 + 1 && made.id === 'test_sea' && made.name === 'Test sea' && made.areas.length === 1, 'the regions have it, last, with its id', made);
        ok(made.areas[0].length === 4 && made.areas[0].every((p, i) => at(p, pts[i], CLICK_DEG)), 'its points where they were clicked, on the theatre\'s run of longitude', made.areas[0]);
        ok(JSON.stringify(j) === baseline, 'the campaign itself is untouched (the regions are their own file)');
        ok(S.selected && S.selected.kind === 'sector' && S.selected.ref === M.model.regions.regions[n0], 'and it is chosen');
        ok(S.seaMode === null && S.sketch.length === 0, 'the drawing is over');
    });
    await pathOf('a sector closed with a double-click', async () => {
        tool('sectors'); press('[data-act="drawSector"]');
        for (const p of pts.slice(0, 3)) clickMap(p[0], p[1], 20);
        const [x, y] = screenOf(pts[2][0], pts[2][1]), map = $p('map');
        mouseN(map, 'mousedown', x, y, 1, 2);
        mouseN(map, 'mouseup', x, y, 0, 2);
        await answer('Double sea');
    }, (j, r) => ok(r.regions[n0].areas[0].length === 3 && r.regions[n0].id === 'double_sea', 'three points: the double-click\'s second press closes it, adding none', r.regions[n0]));
    await pathOf('a sector drawn through the model', () => sketchThrough('sector', pts, 'Model sea'),
        (j, r) => ok(r.regions[n0].id === 'model_sea' && r.regions[n0].areas[0].every((p, i) => at(p, pts[i])), 'it is there', r.regions[n0]));
    const first = R.regionList()[0], slug = R.slug(first.name);
    let want = slug;
    for (let k = 2; R.regionList().some(x => x.id === want); k++) want = `${slug}_${k}`;
    await pathOf('a sector named like another gets an id of its own', () => sketchThrough('sector', pts, first.name),
        (j, r) => ok(r.regions[n0].id === want && new Set(r.regions.map(x => x.id)).size === r.regions.length, 'ids once each (ValidateSectors: "used twice")', [r.regions[n0].id, want]));
    const target = R.regionList().find(r => R.fleetsHolding(r.id).length) || R.regionList()[0], targetAreas = target.areas.length;
    await pathOf(`one more area for ${target.name} (clicks, Enter)`, () => {
        tool('sectors'); M.S.select('sector', target, false); M.S.openPanel(); press('[data-act="addArea"]');
        for (const p of pts) clickMap(p[0], p[1], 20);
        key('Enter');
    }, (j, r) => { const x = r.regions.find(y => y.id === target.id); ok(x.areas.length === targetAreas + 1 && x.areas[x.areas.length - 1].every((p, i) => at(p, pts[i], CLICK_DEG)), 'one area more, where clicked', x.areas.length); });
    const twoAreas = R.regionList().find(r => (r.areas || []).length > 1), twoCount = twoAreas && twoAreas.areas.length;
    if (twoAreas) await pathOf(`an area of ${twoAreas.name} deleted (its ×)`, () => { tool('sectors'); M.S.select('sector', twoAreas, false); M.S.openPanel(); press('[data-act="deleteArea"][data-arg="1"]'); },
        (j, r) => ok(r.regions.find(x => x.id === twoAreas.id).areas.length === twoCount - 1, 'one area fewer'));
    else skip('an area deleted', 'no sector of two areas');
    await pathOf('a sector renamed in its window', () => { tool('sectors'); M.S.select('sector', target, false); M.S.openPanel(); setKey('sector.name', 'Renamed sea'); }, (j, r) => {
        ok(r.regions.find(x => x.id === target.id).name === 'Renamed sea', 'the regions have the new name, the same id');
        ok(JSON.stringify(j) === baseline, 'the campaign is untouched: its fleets name the sector by id');
        ok([...body().querySelectorAll('[data-act="sector"] .name')].some(n => n.textContent === 'Renamed sea'), 'its row says so');
    });

    // ---- What the game refuses ----
    await refusedOf('a sector renamed to nothing', () => { tool('sectors'); M.S.select('sector', target, false); M.S.openPanel(); setKey('sector.name', '  '); }, 'It needs a name.');
    await refusedOf('an area of two points', () => { tool('sectors'); press('[data-act="drawSector"]'); for (const p of pts.slice(0, 2)) clickMap(p[0], p[1], 20); key('Enter'); }, 'An area needs three points or more.');
    await t('a new sector\'s name the game would refuse; Cancel keeps the points, Esc drops them', async () => {
        tool('sectors');
        M.S.seaMode = null; M.sea.setSeaMode('sector', '');
        for (const p of pts.slice(0, 3)) M.sea.sketchClick({ lat: p[0], lon: cont(p[1]) });
        const before = both(), done = M.sea.sketchDone();
        ok(await answer('  ') === 'It needs a name.', 'an empty name: its button greyed, "It needs a name."', $p('dialogRefused').textContent);
        ok(await answer('***') === 'The name needs a letter or a digit for its id.', '"***": "The name needs a letter or a digit for its id."', $p('dialogRefused').textContent);
        await answer(null, 1);
        await done;
        ok(both() === before && S.seaMode === 'sector' && S.sketch.length === 3, 'Cancel: nothing made, the points kept for another try', [S.seaMode, S.sketch.length]);
        key('Escape');
        ok(S.seaMode === null && S.sketch.length === 0 && both() === before, 'Esc drops them');
    });
    const oneArea = R.regionList().find(r => (r.areas || []).length === 1);
    if (oneArea) await refusedOf('the only area of a sector deleted', () => { tool('sectors'); M.S.select('sector', oneArea, false); M.S.openPanel(); M.sea.sectors.click(null, { act: 'deleteArea', arg: '0' }); }, 'A sector keeps at least one area.');
    await t(`a sector more than the game's ${R.MOST_SECTORS}`, () => {
        const full = { name: M.model.regions.name, regions: Array.from({ length: R.MOST_SECTORS }, (_, i) => ({ id: `s${i}`, name: `S ${i}`, areas: [pts] })) };
        M.model.setRegions(full, 'test');
        tool('sectors');
        const tile = [...body().querySelectorAll('.tile')].find(x => x.textContent === 'Draw a sector');
        ok(tile && tile.classList.contains('off') && tile.title === `The game takes at most ${R.MOST_SECTORS} sectors` && !tile.dataset.act, 'Draw a sector is greyed, saying why (SectorMap.MostSectors)', tile && tile.outerHTML);
        ok(R.sectorName('One more').refused === `The game takes at most ${R.MOST_SECTORS} sectors.`, 'and a name for one more is refused');
    });
    await t('a point of a three-point area is kept', async () => {
        await sketchThrough('sector', pts.slice(0, 3), 'Three');
        reshapeOn('sector', R.regionList()[n0]);
        const before = both(), depth = M.model.depth();
        S.say('');
        M.sea.removePoint('0:0');
        ok(both() === before && M.model.depth() === depth, 'nothing taken out');
        ok(said() === 'It keeps at least 3 points.', 'says "It keeps at least 3 points."', said());
    });

    // ---- Reshaping on the globe ----
    const shaped = R.regionList().find(r => (r.areas[0] || []).length >= 4 && r.areas[0].every(p => R.insideBounds(p[0], p[1]))
        && Math.hypot(r.areas[0][1][0] - r.areas[0][0][0], cont(r.areas[0][1][1]) - cont(r.areas[0][0][1])) > 1.5);
    if (shaped) {
        const a0 = shaped.areas[0].map(p => [p[0], cont(p[1])]), p0 = a0[0], p1 = a0[1], d = Math.hypot(p1[0] - p0[0], p1[1] - p0[1]);
        const ppd = Math.max(M.Globe.smallest(), Math.min(40, 220 / d)), step = Math.max(0.5, 30 / ppd);
        const to = [R.insideBounds(p0[0] + step, p0[1] + step) ? p0[0] + step : p0[0] - step, R.insideBounds(p0[0], p0[1] + step) ? p0[1] + step : p0[1] - step];
        const mid = () => { look((p0[0] + p1[0]) / 2, (p0[1] + p1[1]) / 2, ppd); const a = screenOf(...p0), b = screenOf(...p1); return [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2]; };
        await pathOf(`a point of ${shaped.name} dragged (Reshape)`, () => { reshapeOn('sector', shaped); dragMap(p0, to, ppd); },
            (j, r) => { const q = r.regions.find(x => x.id === shaped.id).areas[0]; ok(at(q[0], to, 1.5 / ppd + 0.01) && q.length === a0.length, 'it stands where it was dropped, the others as they were', q[0]); });
        await pathOf('a click on an edge puts a point there', () => {
            reshapeOn('sector', shaped);
            const [x, y] = mid(), map = $p('map');
            mouse(map, 'mousemove', x, y, 0); mouse(map, 'mousedown', x, y); mouse(map, 'mouseup', x, y, 0);
        }, (j, r) => { const q = r.regions.find(x => x.id === shaped.id).areas[0]; ok(q.length === a0.length + 1 && at(q[1], [(p0[0] + p1[0]) / 2, (p0[1] + p1[1]) / 2], Math.max(0.1, d * 0.1)), 'a point more, second, on the edge', q.slice(0, 3)); });
        await t('a press on an edge that pans adds no point', () => {
            reshapeOn('sector', shaped);
            const [x, y] = mid(), map = $p('map'), before = both();
            mouse(map, 'mousemove', x, y, 0); mouse(map, 'mousedown', x, y); mouse(map, 'mousemove', x + 40, y + 30); mouse(map, 'mouseup', x + 40, y + 30, 0);
            ok(both() === before, 'the sector is as it was');
        });
        await pathOf('Delete on a point takes it out', () => {
            reshapeOn('sector', shaped); look(p0[0], p0[1], ppd);
            const [x, y] = screenOf(...p0);
            mouse($p('map'), 'mousemove', x, y, 0);
            key('Delete');
        }, (j, r) => { const q = r.regions.find(x => x.id === shaped.id).areas[0]; ok(q.length === a0.length - 1 && at(q[0], p1), 'one point fewer: the first', q[0]); });
        await t('speed: a sector\'s point dragged, and the redraw', () => {
            reshapeOn('sector', shaped); look(p0[0], p0[1], ppd);
            const move = timedDrag(p0);
            const b = C().bounds;
            look((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2, M.Globe.smallest());
            const whole = medianOf(M.draw.paint);
            measure('sectorPointMoveMs', move); measure('sectorsRedrawMs', whole);
            ok(move <= REDRAW_MS, `a point moved and its frame within ${REDRAW_MS} ms`, `${move.toFixed(1)} ms`);
            ok(whole <= REDRAW_MS, `the whole theatre redrawn with the sectors window and its points within ${REDRAW_MS} ms`, `${whole.toFixed(1)} ms`);
        });
    } else skip('reshaping on the globe', 'no sector with a long first edge');

    // ---- Deleting ----
    const held = R.regionList().find(r => R.fleetsHolding(r.id).length);
    if (held) {
        const holders = R.fleetsHolding(held.id).map(f => f.id);
        await pathOf(`${held.name} deleted with its fleets' hold on it`, async () => {
            tool('sectors'); M.S.select('sector', held, false); M.S.openPanel(); press('[data-act="deleteSector"]');
            await until(() => $p('dialog').classList.contains('open'), 5000, 'no question');
            ok($p('dialogBody').textContent.includes(`${held.name} is held by ${R.fleetsHolding(held.id).map(f => f.name).join(', ')}.`), 'the question names the fleets holding it', $p('dialogBody').textContent);
            await answer(null, 0);
        }, (j, r) => {
            ok(!r.regions.some(x => x.id === held.id), 'it is gone from the regions');
            ok(!j.fleets.some(f => (f.regions || []).includes(held.id) || (f.sectorNavies && held.id in f.sectorNavies)), 'and from every fleet', holders);
        });
        await refusedOf(`${held.name} deleted, the question cancelled`, async () => {
            tool('sectors'); M.S.select('sector', held, false); M.S.openPanel(); press('[data-act="deleteSector"]');
            await answer(null, 1);
        }, '');
    }
    await t('a sector no fleet holds is deleted without a question', async () => {
        await sketchThrough('sector', pts, 'Gone sea');
        const made = R.regionList()[n0], mid = both(), depth = M.model.depth();
        tool('sectors'); M.S.select('sector', made, false); M.S.openPanel(); press('[data-act="deleteSector"]');
        await tick(); await tick();
        ok(!$p('dialog').classList.contains('open') && !R.regionList().includes(made) && M.model.depth() === depth + 1, 'gone at once, one step');
        M.model.undo();
        sameText(both(), mid, 'undo brings it back exactly');
    });

    // ---- The game's fill, from the preview ----
    await t('the game\'s fill of a new sector arrives from the preview', async () => {
        await sketchThrough('sector', pts, 'Fill sea');
        await until(() => !S.preview.busy && M.maps.sea.byId.has('fill_sea'), 90000, 'the preview did not bring the new sector');
        const there = M.maps.sectorAt(c[0], c[1]);
        ok(there && there.id === 'fill_sea', 'its water is the new sector\'s, as the game fills it', there && there.id);
        ok(!S.preview.error, 'the game took it', S.preview.error);
        ok(M.maps.sea.sectors.map(s => s.id).join() === R.regionList().map(r => r.id).join(), 'the filled sectors are the regions, in their file\'s order');
        tool('check');
        ok((S.problems || []).some(p => p.text === 'The sea sectors are older than the campaign' && !p.stop), 'until saved, the bake on disk is older: a warning in the Check window', (S.problems || []).map(p => p.text));
        tool('sectors');
        const h = await host(`/api/sectors/preview?folder=${encodeURIComponent(M.model.folder)}`, { campaign: json(), regions: M.model.regions });
        ok(h.status === 200 && JSON.stringify(h.json.sectors) === JSON.stringify(M.maps.sea.sectors) && JSON.stringify(h.json.lines) === JSON.stringify(M.maps.sea.lines), 'the page shows the host\'s very fill', h.status);
    });
    // (Past the date line every stretch of sea lies in a sector's area already, and the first listed region has it: the sector holding it
    // there is deleted first, from its fleets too, and the new one drawn in its place.)
    if (pacific) await t('a sector past the date line: clicked on the globe, written past 180, filled on both sides of it', async () => {
        const holders = p => R.regionList().filter(r => (r.areas || []).some(a => { let yes = false; for (let i = 0, j = a.length - 1; i < a.length; j = i++) { const yi = a[i][0], xi = cont(a[i][1]), yj = a[j][0], xj = cont(a[j][1]); if ((yi > p[0]) !== (yj > p[0]) && p[1] < (xj - xi) * (p[0] - yi) / (yj - yi) + xi) yes = !yes; } return yes; }));
        let spot = null, owner = null;
        for (let lat = 56; lat > -40 && !spot; lat -= 2) {
            const sq = [[lat, 180], ...square([lat, 180], 0.6)];
            const own = holders(sq[0]);
            if (own.length === 1 && sq.every(p => !M.maps.isLand(p[0], p[1]) && R.insideBounds(p[0], p[1]) && holders(p).length === 1 && holders(p)[0] === own[0])) { spot = [lat, 180]; owner = own[0]; }
        }
        if (!spot) return skip('a sector past the date line', 'no stretch of sea there held by one sector alone');
        tool('sectors'); S.select('sector', owner, false); S.openPanel(); press('[data-act="deleteSector"]');
        if (R.fleetsHolding(owner.id).length) await answer(null, 0);
        ok(!R.regionList().includes(owner), `${owner.name}, which held it, is deleted`);
        const sq = square(spot, 0.6);
        ok(sq.some(p => p[1] < 180) && sq.some(p => p[1] > 180), 'the square straddles the date line', sq);
        await sketchByPointer('drawSector', sq, 'Dateline sea', 40);
        const made = R.regionList().find(r => r.id === 'dateline_sea');
        ok(made && made.areas[0].every((p, i) => at(p, sq[i], CLICK_DEG)) && made.areas[0].filter(p => p[1] > 180).length === 2, 'written on the theatre\'s run: two points past 180, none below -180', made && made.areas[0]);
        await until(() => !S.preview.busy && M.maps.sea.byId.has('dateline_sea'), 90000, 'the preview did not bring it');
        ok(!S.preview.error, 'the game fills it', S.preview.error);
        const w = M.maps.sectorAt(spot[0], 179.7), e = M.maps.sectorAt(spot[0], 180.3), e2 = M.maps.sectorAt(spot[0], cont(-179.7));
        ok(w && e && w.id === 'dateline_sea' && e.id === 'dateline_sea' && e2 === e, 'its water on both sides of 180, either way of writing it', [w && w.id, e && e.id, e2 && e2.id]);
        // (Not round the world: sea inside another sector's area, further along either way, is still that sector's.)
        for (const lon of [170, 190]) {
            const p = [spot[0], lon], own = holders(p), s = M.maps.sectorAt(p[0], p[1], true);
            if (own.length && s) ok(s.id === own[0].id, `at ${lon}: still ${own[0].name}`, s.id);
        }
    });
    const dry = drySquare(0.4);
    if (dry) await t('a sector with no sea of its own: the game refuses the fill, in its words', async () => {
        await sketchThrough('sector', square(dry, 0.3), 'Dry land');
        await until(() => !S.preview.busy && S.preview.error.includes('dry_land'), 90000, 'the preview did not refuse it');
        ok(S.preview.error.length > 0 && said() === S.preview.error, 'the page says the game\'s words', [S.preview.error, said()]);
        tool('sectors');
        ok(noteText().some(n => n === `The game can't fill the sectors as they are: ${S.preview.error}`), 'and the window too', noteText());
    });
    else skip('a sector with no sea', 'no dry square found');
    // (The game gives a pixel in two areas to the first listed region: a new one, last, drawn wholly inside another's area has no sea.)
    let inner = null;
    for (const r of R.regionList()) for (const a of r.areas || []) {
        if (inner) break;
        const m = [a.reduce((s, p) => s + p[0], 0) / a.length, a.reduce((s, p) => s + cont(p[1]), 0) / a.length];
        if (inAnArea(m[0], m[1]) && [[0, 0], [0.2, 0.2], [-0.2, -0.2], [0.2, -0.2], [-0.2, 0.2]].every(([u, v]) => inAnArea(m[0] + u, m[1] + v) && R.insideBounds(m[0] + u, m[1] + v))) inner = m;
    }
    if (inner) await t('a sector drawn inside another\'s area: the game refuses the fill, in its words', async () => {
        await sketchThrough('sector', square(inner, 0.2), 'Inner sea');
        await until(() => !S.preview.busy && S.preview.error.includes('inner_sea'), 90000, 'the preview did not refuse it');
        ok(said() === S.preview.error && /first listed sector/.test(S.preview.error), 'the page says the game\'s words', S.preview.error);
    });
    else skip('a sector inside another\'s area', 'none found');

    // ---- Markup in a name ----
    await t('markup in a sector\'s name stays text, in the window, the fleets\' cards and the place under the pointer', async () => {
        tool('sectors'); M.S.select('sector', target, false); M.S.openPanel(); setKey('sector.name', MARKUP);
        tool('sectors'); M.S.openPanel();
        await markupInert(body(), 'the sectors window');
        const holder = R.fleetsHolding(target.id)[0];
        if (holder) { M.S.sideTab = sideIndex(R.fleetSide(holder)); M.S.select('fleet', holder, false); M.S.openPanel(); await markupInert(body(), 'its fleet\'s card'); }
        await until(() => !S.preview.busy && M.maps.sea.byId.get(target.id) && M.maps.sea.byId.get(target.id).name === MARKUP, 90000, 'the preview did not bring the new name');
        const s = M.maps.sea.byId.get(target.id);
        let spot = null;
        for (const area of target.areas) for (const p of area) { const q = [p[0], cont(p[1])]; const k = M.maps.sectorAt(q[0], q[1], true); if (!spot && k && k.id === target.id) spot = q; }
        spot = spot || (s.lat != null && M.maps.sectorAt(s.lat, cont(s.lon), true) === s ? [s.lat, cont(s.lon)] : null);
        if (spot) {
            look(spot[0], spot[1], 20);
            const [x, y] = screenOf(...spot);
            M.S.say('');
            $p('where').className = '';
            mouse($p('map'), 'mousemove', x, y, 0);
            await markupInert($p('where'), 'the place under the pointer');
        } else skip('the place under the pointer', 'no point of its own sea found');
    });

    // ---- Save, reload ----
    // (Run after the shared file's test below, which points the copy at a file without this sector.)
    const savedSector = () => t('a new sector given to a fleet of each side, saved and reloaded: the same, the bake made again', async () => {
        await sketchThrough('sector', pts, 'Saved sea');
        for (const side of C().sides) {
            const f = (C().fleets || []).find(x => R.fleetSide(x) === side.id);
            if (!f) continue;
            tool('sectors'); S.sideTab = sideIndex(side.id); M.S.select('fleet', f, false); M.S.openPanel();
            press('[data-act="addSector"]'); setKey('fleet.addSector', 'saved_sea');
        }
        ok(!findings().some(x => x.startsWith('STOP')), 'the editor sees nothing that stops it', findings().filter(x => x.startsWith('STOP')));
        // (The preview a change asks for a second later says "Working out the sectors…" over the save's own words when it starts during
        // the save: waited for here, so that what the save says is what is measured.)
        await pause(1300);
        await until(() => !S.preview.busy, 90000, 'the preview did not finish');
        const answer2 = await M.S.save();
        ok(answer2 && answer2.ok && answer2.baked && answer2.baked.sectors === true, 'saved, and the sectors baked again', answer2 && (answer2.errors || answer2.baked));
        ok(/made .*the sea sectors again/.test(said()), 'the page says so', said());
        const savedC = json(), savedR = regionsNow(), file = (await host('/api/campaign?folder=' + encodeURIComponent(M.model.folder))).json;
        sameText(JSON.stringify(JSON.parse(file.json)), savedC, 'campaign.json holds the campaign as the page had it');
        ok(JSON.stringify(file.regions) === savedR, 'and its regions file the regions', firstDifference(file.regions, JSON.parse(savedR)));
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        ok(regionsNow() === savedR, 'and the very regions');
        const s = M.maps.sectorAt(c[0], c[1]);
        ok(!M.maps.sea.stale && s && s.id === 'saved_sea', 'the bake on disk is current and fills it', [M.maps.sea.stale, s && s.id]);
        ok(M.S.check.answer && M.S.check.answer.ok, 'the game\'s Check says it loads', M.S.check.answer && M.S.check.answer.errors);
    });
    await t('sectors shared with another campaign: the note, then a file of its own on saving, the other\'s untouched', async () => {
        const me = M.model.folder, other = await copyOf(sceneFrom, sceneShort + 'x');
        const theirs = (await host('/api/campaign?folder=' + encodeURIComponent(other))).json, otherFile = theirs.regionsFile, otherRegions = JSON.stringify(theirs.regions);
        const mine = JSON.parse(await fileText(me));
        mine.seaRegions = otherFile;
        const w = await host('/api/save?folder=' + encodeURIComponent(me), JSON.stringify(mine));
        ok(w.status === 200 && w.json && w.json.ok, 'the host writes the copy naming the other copy\'s file', w.text.slice(0, 300));
        await openPage(me);
        ok(M.model.sharedWith.includes(other) && M.model.regionsFile === otherFile, 'the page knows the file is shared', [M.model.sharedWith, M.model.regionsFile]);
        tool('sectors');
        const note = noteText().find(n => /shared with/.test(n));
        ok(note === `These sectors are shared with Test ${sceneShort}x ${runId}. On saving, this campaign gets its own: the others keep theirs.`, 'the window says so, naming the other', note);
        const r0 = R.regionList()[0];
        M.S.select('sector', r0, false); M.S.openPanel(); setKey('sector.name', 'Own sea');
        const a = await M.S.save();
        ok(a && a.ok && a.regionsFile === `sea_regions_${me}.json`, 'saved into a file of its own', a && (a.regionsFile || a.errors));
        ok(C().seaRegions === `sea_regions_${me}.json` && M.model.regionsFile === C().seaRegions && !M.model.sharedWith.length, 'the campaign names it now, and shares nothing', [C().seaRegions, M.model.sharedWith]);
        tool('sectors'); M.S.openPanel();
        ok(!noteText().some(n => /shared with/.test(n)), 'the note is gone');
        const after = (await host('/api/campaign?folder=' + encodeURIComponent(other))).json;
        ok(JSON.stringify(after.regions) === otherRegions && JSON.parse(after.json).seaRegions === otherFile && after.regionsFile === otherFile, 'the other campaign keeps its file and its sectors as they were');
        const back = (await host('/api/campaign?folder=' + encodeURIComponent(me))).json;
        ok(back.regionsFile === `sea_regions_${me}.json` && back.regions.regions[0].name === 'Own sea' && !back.sharedWith.length, 'the host has it so', [back.regionsFile, back.sharedWith]);
        const savedR = regionsNow();
        await openPage(me);
        ok(regionsNow() === savedR, 'reloaded: the same regions');
    });
    await savedSector();
}

// ---- Fleets and their sectors (the second half of the fleets group) ----
async function fleetSectorTests() {
    const R = live('R'), S = live('S');
    if (!M.model.regions) return skip('fleets: sectors', 'no sea regions');
    const side = C().sides.find(s => (C().fleets || []).filter(f => R.fleetSide(f) === s.id && (f.regions || []).length).length >= 2);
    if (!side) return skip('fleets: sectors', 'no side with two fleets');
    const own = () => C().fleets.filter(f => R.fleetSide(f) === side.id);
    const [fa, fb] = own().filter(f => (f.regions || []).length).sort((a, b) => b.regions.length - a.regions.length);
    const openFleet = f => { tool('sectors'); S.sideTab = sideIndex(side.id); S.select('fleet', f, false); S.openPanel(); };
    const nameOf = id => R.regionList().find(r => r.id === id).name;
    const leftOver = (n, what) => `${n} sector${n === 1 ? '' : 's'} ${what} of ${side.name}.`;
    const moved = fb.regions[0], n0 = C().fleets.length;
    await pathOf('a new fleet through its form', () => {
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]');
        setKey('form.name', 'Test fleet');
        press('[data-act="makeFleet"]');
    }, j => {
        const made = j.fleets[j.fleets.length - 1];
        ok(j.fleets.length === n0 + 1 && made.id === 'test_fleet' && made.name === 'Test fleet' && made.side === side.id && M.model.base(made.base).side === side.id && M.model.base(made.base).kind !== 'AirBase' && made.regions.length === 0, 'made, of its side, at one of its ports, with no sector yet', made);
        ok(S.selected && S.selected.ref === C().fleets[n0], 'and chosen');
        ok(said() === 'Test fleet made: give it its sectors with + sector.', 'the page says what is next', said());
        ok(findings().includes('STOP Test fleet has no sector'), 'until it has one, the editor sees the game\'s rule ("has no sector")', findings());
    });
    let slug = R.slug(fa.name), want = slug;
    for (let k = 2; C().fleets.some(f => f.id === want); k++) want = `${slug}_${k}`;
    await pathOf('a new fleet named like another gets an id of its own', () => {
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', fa.name); press('[data-act="makeFleet"]');
    }, j => ok(j.fleets[n0].id === want, 'its id', [j.fleets[n0].id, want]));
    await firstOf('the first fleet of a campaign with none', c => c, 'fleets', () => {
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', 'First fleet'); press('[data-act="makeFleet"]');
    }, (j, f) => ok(f.name === 'First fleet' && f.side === side.id, 'the fleet', f));
    await refusedOf('a new fleet with no name', () => {
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', '  ');
        const tile = [...body().querySelectorAll('.tile')].find(x => x.textContent === 'Make the fleet');
        ok(tile && tile.classList.contains('off') && tile.title === 'It needs a name.', 'Make the fleet is greyed, saying why', tile && tile.outerHTML);
        M.sea.sectors.click(null, { act: 'makeFleet' });
    }, 'It needs a name.');
    await refusedOf('a new fleet whose name makes no id', () => {
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', '***'); M.sea.sectors.click(null, { act: 'makeFleet' });
    }, 'The name needs a letter or a digit for its id.');
    const doomed = own().find(f => !R.fleetRemoveRefused(f) && (f.regions || []).length);
    if (doomed) await pathOf(`${doomed.name} deleted: its sectors in no fleet now`, () => { openFleet(doomed); press('[data-act="deleteFleet"]'); }, j => {
        ok(!j.fleets.some(x => x.id === doomed.id), 'it is gone');
        ok(said() === `${doomed.name} deleted: its sectors are in no fleet now.`, 'the page says so', said());
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel();
        ok(noteText().includes(leftOver(doomed.regions.length, 'in no fleet')), 'the left-over count says how many', noteText().filter(n => /fleet of/.test(n)));
    });
    await pathOf(`${nameOf(moved)} given to ${fa.name}, taken from ${fb.name} in the same step`, () => {
        openFleet(fa); press('[data-act="addSector"]');
        const option = [...q1('select[data-key="fleet.addSector"]').options].find(o => o.value === moved);
        ok(option && option.textContent === `${nameOf(moved)} (from ${fb.name})`, 'the pick says which fleet holds it now', option && option.textContent);
        setKey('fleet.addSector', moved);
    }, j => {
        ok(j.fleets.find(f => f.id === fa.id).regions.includes(moved) && !j.fleets.find(f => f.id === fb.id).regions.includes(moved), 'it changed hands');
        ok(said() === `${nameOf(moved)} went from ${fb.name} to ${fa.name}.`, 'the page says so', said());
        ok(!noteText().some(n => / fleet of /.test(n)), 'nothing left over', noteText());
    });
    await pathOf(`${nameOf(moved)} taken from ${fb.name} (its ×)`, () => { openFleet(fb); press(`[data-act="takeSector"][data-arg="${F.CSS.escape(moved)}"]`); }, j => {
        ok(!j.fleets.find(f => f.id === fb.id).regions.includes(moved), 'it is gone from the fleet');
        ok(noteText().includes(leftOver(1, 'in no fleet')), 'the left-over count: one in no fleet', noteText().filter(n => /fleet of/.test(n)));
        ok(findings().includes(`STOP ${nameOf(moved)}: in no fleet of ${side.name}`), 'the editor sees it, as the game\'s rule says', findings());
    });
    await t('a sector in two fleets of a side: the left-over count says so', () => {
        M.model.edit(fa, 'test', o => { o.regions = o.regions.concat([moved]); });
        openFleet(fa);
        ok(noteText().includes(leftOver(1, 'in more than one fleet')), 'one in more than one fleet', noteText().filter(n => /fleet of/.test(n)));
        ok(findings().includes(`STOP ${nameOf(moved)}: in 2 fleets of ${side.name}`), 'and the editor sees it', findings());
    });
    await refusedOf('a sector given to the fleet holding it', () => M.sea.giveSector(fa, fa.regions[0]), `${fa.name} holds ${nameOf(fa.regions[0])} already.`);
    await t('the host\'s Check says it in the game\'s words', async () => {
        openFleet(fb); press(`[data-act="takeSector"][data-arg="${F.CSS.escape(moved)}"]`);
        let a = await checkNow();
        ok(!a.ok && a.errors.some(e => e.text.endsWith(`sea region "${moved}" is in 0 fleets of ${side.id}; every region in exactly one a side.`)), 'a sector in no fleet: refused, in the loader\'s words', a.errors.map(e => e.text));
        tool('check');
        ok([...body().querySelectorAll('.problem.stop')].some(p => p.textContent.includes(`sea region "${moved}" is in 0 fleets`)), 'the Check window shows it');
        M.model.undo();
        tool('sectors'); S.sideTab = sideIndex(side.id); S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', 'Empty fleet'); press('[data-act="makeFleet"]');
        a = await checkNow();
        ok(!a.ok && a.errors.some(e => e.text.endsWith('fleet "empty_fleet" has no sector.')), 'a fleet with no sector: refused, in the loader\'s words', a.errors.map(e => e.text));
    });
    await t('a fleet\'s navy and a sector\'s own navy (the navies of its side\'s nations)', async () => {
        openFleet(fa);
        await until(() => { S.openPanel(); const s = q1('select[data-key="fleet.navy"]'); return s && s.options.length > 1; }, 30000, 'no navies came');
        const navy = otherOption('fleet.navy'), depth = M.model.depth();
        setKey('fleet.navy', navy);
        ok(fa.navy === navy && M.model.depth() === depth + 1, 'the fleet\'s navy, one step', fa.navy);
        const id = fa.regions[0];
        press(`[data-act="chip"][data-arg="${F.CSS.escape(id)}"]`);
        const other = [...q1('select[data-key="fleet.sectorNavy"]').options].map(o => o.value).find(v => v && v !== navy) || navy;
        setKey('fleet.sectorNavy', other);
        ok(fa.sectorNavies && fa.sectorNavies[id] === other, 'the sector\'s own navy', fa.sectorNavies);
        press(`[data-act="takeSector"][data-arg="${F.CSS.escape(id)}"]`);
        ok(!fa.sectorNavies || !(id in fa.sectorNavies), 'a sector taken away takes its navy with it', fa.sectorNavies);
    });
    await t('markup in a fleet\'s name stays text', async () => {
        openFleet(fa); setKey('fleet.name', MARKUP);
        openFleet(fa);
        await markupInert(body(), 'the fleet\'s card');
        tool('supply'); S.sideTab = sideIndex(side.id); S.openPanel();
        await markupInert(body(), 'the Supply window');
    });
    await t('a fleet renamed and a sector moved, saved and reloaded: the same', async () => {
        openFleet(fa); setKey('fleet.name', 'Saved fleet');
        openFleet(fa); press('[data-act="addSector"]'); setKey('fleet.addSector', moved);
        const a = await M.S.save();
        ok(a && a.ok, 'saved', a && a.errors);
        const savedC = json(), savedR = regionsNow();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        ok(regionsNow() === savedR, 'and regions');
    });
}

// ---- Straits ----
async function straitsTests() {
    const R = live('R'), S = live('S');
    const c = openSquare(0.6, C().bounds.lonMax > 180 ? [[33, 180], [30, 180]] : []);
    if (!c) return ok(false, 'a stretch of open sea to draw on', 'none found');
    const line = [[c[0] - 0.5, c[1] - 0.5], [c[0], c[1]], [c[0] + 0.5, c[1] + 0.5]], n0 = (C().straits || []).length;
    const listed = s => (C().straits || []).includes(s);
    await pathOf('a strait drawn on the globe: clicks, Enter, its name', () => sketchByPointer('drawStrait', line, 'Test strait'), (j, r) => {
        const s = j.straits[j.straits.length - 1];
        ok(j.straits.length === n0 + 1 && s.name === 'Test strait' && s.points.length === 3 && s.points.every((p, i) => at(p, line[i], CLICK_DEG)), 'the campaign has it, its points where clicked, on the theatre\'s run', s);
        ok(JSON.stringify(Object.keys(s)) === '["name","points"]', 'the game\'s two fields only (StraitDefinition)', Object.keys(s));
        ok(regionsNow() === baselineRegions, 'the regions file is untouched');
        ok(S.selected && S.selected.kind === 'strait' && S.selected.ref === C().straits[n0], 'and it is chosen');
    });
    await pathOf('a strait drawn through the model', () => sketchThrough('strait', line.slice(0, 2), 'Model strait'),
        j => ok(j.straits[n0].name === 'Model strait' && j.straits[n0].points.length === 2, 'two points', j.straits[n0]));
    await firstOf('the first strait of a campaign with none', c => c, 'straits', () => sketchThrough('strait', line.slice(0, 2), 'First strait'),
        (j, s) => ok(s.name === 'First strait' && s.points.length === 2, 'the strait', s));
    await refusedOf('a strait of one point', () => { tool('sectors'); press('[data-act="drawStrait"]'); clickMap(line[0][0], line[0][1], 20); key('Enter'); }, 'A strait needs two points or more.');
    await t('a strait\'s point clicked outside the map is not taken', () => {
        tool('sectors'); press('[data-act="drawStrait"]');
        const b = C().bounds, out = [b.latMax + 1.5, (b.lonMin + b.lonMax) / 2];
        S.say('');
        clickMap(out[0], out[1], 20);
        ok(S.sketch.length === 0 && said() === 'A strait lies inside the campaign\'s map.', 'refused: "A strait lies inside the campaign\'s map."', [S.sketch.length, said()]);
    });
    await t('a new strait with no name: refused in the question', async () => {
        M.S.seaMode = null; M.sea.setSeaMode('strait', '');
        for (const p of line) M.sea.sketchClick({ lat: p[0], lon: cont(p[1]) });
        const before = both(), done = M.sea.sketchDone();
        ok(await answer(' ') === 'It needs a name.', 'its button greyed: "It needs a name."', $p('dialogRefused').textContent);
        await answer(null, 1);
        await done;
        ok(both() === before, 'nothing made');
    });
    // (A campaign without straits gets one first: then each test below is that step and its own.)
    // (Of the campaign's own, the one whose points lie furthest apart, and a zoom a person can reach that sets them apart on the screen.)
    // (Apart on the screen: a degree of longitude is narrower away from the equator. Points no zoom sets 24 pixels apart can't be told
    // from each other by the pointer: then one of the test's own is drawn.)
    const gap = s => Math.min(...s.points.slice(1).map((p, i) => Math.hypot(p[0] - s.points[i][0], (cont(p[1]) - cont(s.points[i][1])) * Math.cos(p[0] * Math.PI / 180))));
    const best = n0 ? C().straits.map((s, i) => [gap(s), i]).sort((a, b) => b[0] - a[0])[0] : null;
    const made = !best || best[0] * 220 < 24, steps = made ? 2 : 1, si = made ? n0 : best[1];
    const ppdOf = s => Math.max(M.Globe.smallest(), Math.min(220, 40 / Math.max(gap(s), 0.01)));
    const strait = async () => { if (made) await sketchThrough('strait', line, 'Our strait'); return C().straits[si]; };
    await pathOf('a strait renamed in its window', async () => { const s = await strait(); tool('sectors'); S.select('strait', s, false); S.openPanel(); setKey('strait.name', 'Renamed strait'); },
        j => ok(j.straits[si].name === 'Renamed strait', 'renamed'), { steps });
    await refusedOf('a strait renamed to nothing', async () => { const s = await strait(); tool('sectors'); S.select('strait', s, false); S.openPanel(); S.say(''); const b = both(); setKey('strait.name', ' '); if (both() !== b) throw new Error('it changed'); if (made) { M.model.undo(); } }, 'It needs a name.');
    await pathOf('a strait\'s point dragged (Reshape)', async () => {
        const s = await strait(), ppd = ppdOf(s), k = 25 / ppd, p = [s.points[0][0], cont(s.points[0][1])], to = [p[0] + (R.insideBounds(p[0] + k, p[1]) ? k : -k), p[1] + (R.insideBounds(p[0], p[1] + k) ? k : -k)];
        reshapeOn('strait', s);
        dragMap(p, to, ppd);
        ok(at(C().straits[si].points[0], to, 3 / ppd + 0.01), 'it stands where it was dropped', [C().straits[si].points[0], to]);
    }, null, { steps });
    await t('a strait\'s point dragged outside the map, or a strait\'s last two points', async () => {
        const s = await strait();
        reshapeOn('strait', s);
        const before = both(), depth = M.model.depth(), b = C().bounds;
        S.say('');
        M.sea.movePoint('0:0', b.latMax + 2, (b.lonMin + b.lonMax) / 2);
        ok(both() === before && M.model.depth() === depth && said() === 'A strait lies inside the campaign\'s map.', 'moved outside: refused, "A strait lies inside the campaign\'s map."', said());
        const two = (C().straits || []).find(x => x.points.length === 2) || (await sketchThrough('strait', line.slice(0, 2), 'Two'), C().straits[C().straits.length - 1]);
        reshapeOn('strait', two);
        const b2 = both(), d2 = M.model.depth();
        S.say('');
        M.sea.removePoint('0:0');
        ok(both() === b2 && M.model.depth() === d2 && said() === 'It keeps at least 2 points.', 'a point of two taken out: refused, "It keeps at least 2 points."', said());
    });
    const firstLen = made ? line.length : C().straits[si].points.length;
    await pathOf('a click on a strait\'s line puts a point there', async () => {
        const s = await strait(), p0 = [s.points[0][0], cont(s.points[0][1])], p1 = [s.points[1][0], cont(s.points[1][1])];
        reshapeOn('strait', s);
        look((p0[0] + p1[0]) / 2, (p0[1] + p1[1]) / 2, ppdOf(s));
        const a = screenOf(...p0), e = screenOf(...p1), x = (a[0] + e[0]) / 2, y = (a[1] + e[1]) / 2, map = $p('map');
        mouse(map, 'mousemove', x, y, 0); mouse(map, 'mousedown', x, y); mouse(map, 'mouseup', x, y, 0);
    }, j => ok(j.straits[si].points.length === firstLen + 1, 'a point more', [j.straits[si].points.length, firstLen]), { steps });
    await t('a strait deleted (its button): one step, undone exactly', async () => {
        const s = await strait(), mid = both(), depth = M.model.depth();
        tool('sectors'); S.select('strait', s, false); S.openPanel(); press('[data-act="deleteStrait"]');
        ok(!(C().straits || []).includes(s) && M.model.depth() === depth + 1 && !S.selected, 'gone, one step, let go');
        const gone = both();
        M.model.undo();
        sameText(both(), mid, 'undo gives it back');
        M.model.redo();
        sameText(both(), gone, 'redo takes it again');
    });
    await t('markup in a strait\'s name stays text', async () => {
        const s = await strait(); tool('sectors'); S.select('strait', s, false); S.openPanel(); setKey('strait.name', MARKUP);
        S.openPanel();
        await markupInert(body(), 'the sectors window');
    });
    await t('a new strait goes to the game\'s fill: the preview takes it', async () => {
        await sketchThrough('strait', line, 'Filled strait');
        await pause(1300);
        await until(() => !S.preview.busy, 90000, 'the preview did not answer');
        ok(!S.preview.error, 'the game fills the sectors with it', S.preview.error);
        const h = await host(`/api/sectors/preview?folder=${encodeURIComponent(M.model.folder)}`, { campaign: json(), regions: M.model.regions });
        ok(h.status === 200 && JSON.stringify(h.json.lines) === JSON.stringify(M.maps.sea.lines) && JSON.stringify(h.json.sectors) === JSON.stringify(M.maps.sea.sectors), 'the page shows the host\'s fill of the campaign with it', h.status);
    });
    await t('a strait drawn, saved and reloaded: the same, the bakes made again', async () => {
        await sketchThrough('strait', line, 'Saved strait');
        const a = await M.S.save();
        ok(a && a.ok && a.baked && a.baked.sectors === true && (!C().landWar || a.baked.land === true), 'saved; the sectors (and the land map) baked again', a && (a.errors || a.baked));
        const savedC = json();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        ok(!M.maps.sea.stale && !land().stale, 'with current bakes');
        ok(listed(C().straits[C().straits.length - 1]) && C().straits[C().straits.length - 1].name === 'Saved strait', 'the strait is there');
    });
}

// ---- Rail sea crossings ----
async function crossingsTests() {
    const L = live('L'), R = live('R'), S = live('S');
    if (!C().landWar || land().none) return skip('crossings', 'no land war');
    const ppd = 50;
    const stations = L.nodes().filter(n => !n.bend && L.nodePlace(n));
    const lonely = n => stations.every(o => o === n || km(L.nodePlace(o), L.nodePlace(n)) > 45);
    const joined = (a, b) => L.crossingOf(a.id, b.id) || L.links().some(l => l.includes(a.id) && l.includes(b.id));
    const free = stations.filter(lonely);
    let a = null, b = null;
    for (const x of free) { b = free.find(y => y !== x && !joined(x, y) && km(L.nodePlace(x), L.nodePlace(y)) > 80); if (b) { a = x; break; } }
    if (!a) return skip('crossings', 'no two lone stations');
    const clickNode = n => { const p = L.nodePlace(n); clickMap(p[0], p[1], ppd); };
    const n0 = L.crossings().length;
    const startCrossing = () => { tool('rail'); if (S.landMode !== 'crossing') press('[data-act="crossing"]'); };
    await pathOf(`a crossing made: ${a.name} and ${b.name} clicked, its kind and name`, () => {
        startCrossing(); clickNode(a);
        ok(S.crossFrom === a && said() === `From ${a.name}: now click the station at the other end.`, 'the first station taken', said());
        clickNode(b);
        ok(S.crossForm && S.crossForm.name === `${a.name} – ${b.name} ferry` && S.crossForm.kind === 'ferry', 'the form opens: a ferry, named by its ends', S.crossForm);
        setKey('cross.kind', 'tunnel');
        ok(S.crossForm.name === `${a.name} – ${b.name} tunnel`, 'the name offered follows the kind', S.crossForm.name);
        setKey('cross.name', 'Test crossing');
        press('[data-act="makeCrossing"]');
    }, j => {
        const x = j.landWar.rail.crossings[j.landWar.rail.crossings.length - 1];
        ok(j.landWar.rail.crossings.length === n0 + 1 && JSON.stringify(x) === JSON.stringify({ a: a.id, b: b.id, kind: 'tunnel', name: 'Test crossing' }), 'the game\'s four fields (RailCrossingDefinition)', x);
        ok(!S.crossForm && !S.landMode, 'the form and the mode are done');
    });
    for (const kind of R.crossingKinds())
        await pathOf(`a crossing of the kind ${kind}, through the window's form`, () => {
            tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'ferry', name: `${a.name} – ${b.name} ferry` }; S.openPanel();
            setKey('cross.kind', kind); press('[data-act="makeCrossing"]');
        }, j => ok(j.landWar.rail.crossings[n0].kind === kind && j.landWar.rail.crossings[n0].name === `${a.name} – ${b.name} ${kind}`, kind, j.landWar.rail.crossings[n0]));
    await firstOf('the first crossing of a campaign with none', c => c.landWar.rail, 'crossings', () => {
        tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'ferry', name: 'First crossing' }; S.openPanel(); press('[data-act="makeCrossing"]');
    }, (j, x) => ok(JSON.stringify(x) === JSON.stringify({ a: a.id, b: b.id, kind: 'ferry', name: 'First crossing' }), 'the crossing', x));
    await refusedOf('a crossing from a station to itself', () => { startCrossing(); clickNode(a); clickNode(a); }, 'A crossing joins two different stations.');
    await refusedOf('a crossing clicked away from any station', () => { startCrossing(); const s = seaPoint(); clickMap(s[0], s[1], ppd); }, 'Click a station: a crossing joins two.');
    const ex = L.crossings()[0], ea = ex && L.node(ex.a), eb = ex && L.node(ex.b);
    if (ex && lonely(ea) && lonely(eb)) await refusedOf(`a second crossing between ${ea.name} and ${eb.name}`, () => { startCrossing(); clickNode(ea); clickNode(eb); }, `${ea.name} and ${eb.name} are already joined by ${ex.name}.`);
    else if (ex) ok(R.crossingRefused(ea, eb) === `${ea.name} and ${eb.name} are already joined by ${ex.name}.`, 'crossingRefused: joined by a crossing already');
    else skip('a second crossing', 'none');
    const link = L.links().find(l => { const x = L.node(l[0]), y = L.node(l[1]); return x && y && !x.bend && !y.bend && lonely(x) && lonely(y); });
    if (link) await refusedOf('a crossing between two stations joined by track', () => { startCrossing(); clickNode(L.node(link[0])); clickNode(L.node(link[1])); }, `${L.node(link[0]).name} and ${L.node(link[1]).name} are already joined by track.`);
    else { const l = L.links()[0]; ok(!l || R.crossingRefused(L.node(l[0]), L.node(l[1])) === `${L.node(l[0]).name} and ${L.node(l[1]).name} are already joined by track.`, 'crossingRefused: joined by track'); }
    await refusedOf('a crossing with no name', () => { tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'bridge', name: 'x' }; S.openPanel(); setKey('cross.name', '  '); press('[data-act="makeCrossing"]'); }, 'It needs a name.');
    await refusedOf('a crossing of a kind the game doesn\'t know', () => {
        tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'ferry', name: 'Canal' }; S.openPanel();
        const s = q1('[data-key="cross.kind"]'); s.append(new F.Option('canal', 'canal')); setKey('cross.kind', 'canal'); press('[data-act="makeCrossing"]');
    }, `A crossing is a ${R.crossingKinds().join(', ')}.`);
    if (ex) {
        await pathOf(`the crossing ${ex.name} deleted (its ×)`, () => { tool('rail'); S.openPanel(); press('[data-act="deleteCrossing"][data-arg="0"]'); },
            j => ok(!j.landWar.rail.crossings.some(x => x.name === ex.name && x.a === ex.a), 'it is gone'));
        await pathOf(`an end of ${ex.name} given a new id: the crossing follows`, () => { tool('rail'); S.select('node', ea, false); S.openPanel(); setKey('n.id', 'test_end'); },
            j => ok(j.landWar.rail.crossings.some(x => x.name === ex.name && (x.a === 'test_end' || x.b === 'test_end')), 'it names the new id', j.landWar.rail.crossings));
    } else skip('a crossing deleted', 'none');
    await t('markup in a crossing\'s name stays text', async () => {
        tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'ferry', name: 'x' }; S.openPanel(); setKey('cross.name', MARKUP); press('[data-act="makeCrossing"]');
        S.openPanel();
        await markupInert(body(), 'the Railways window');
    });
    await t('a crossing made, checked by the game, saved and reloaded: the same', async () => {
        tool('rail'); S.crossForm = { a: a.id, b: b.id, kind: 'causeway', name: 'Saved crossing' }; S.openPanel(); press('[data-act="makeCrossing"]');
        const c = await checkNow();
        ok(c.ok, 'the game\'s Check takes it', c.errors);
        const answer2 = await M.S.save();
        ok(answer2 && answer2.ok, 'saved', answer2 && answer2.errors);
        const savedC = json();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        ok(L.crossingOf(a.id, b.id) && L.crossingOf(a.id, b.id).name === 'Saved crossing' && !land().stale, 'the crossing is there, the land map current');
    });
}

// ---- Supply ----
async function supplyTests() {
    const R = live('R'), S = live('S');
    const depots = C().bases.filter(b => b.depot);
    if (!depots.length) return skip('supply', 'no depots');
    const side = (C().sides.find(s => depots.filter(d => d.side === s.id).length >= 2) || C().sides.find(s => depots.some(d => d.side === s.id))).id;
    const mine = depots.filter(d => d.side === side), d = mine[0], d2 = mine[1];
    const open = depot => { tool('supply'); S.sideTab = sideIndex(side); S.supplyAt = depot || null; S.supplyAdd = null; S.makingDepot = false; S.openPanel(); };
    const plain = uniqueName(C().bases, b => b.side === side && !b.depot && b.supplyFrom !== d.id && b.kind !== 'AirBase');
    await pathOf('a base made a depot (its pick)', () => { open(); press('[data-act="makeDepot"]'); setKey('supply.makeDepot', plain.id); }, j => {
        ok(j.bases.find(b => b.id === plain.id).depot === true, 'it is a depot');
        ok(S.supplyAt === plain && q1('.card.sel b').textContent === plain.name, 'and its card opens');
    });
    await t('a depot\'s card opens and closes by its head', () => {
        open(); press(`[data-act="depot"][data-arg="${F.CSS.escape(d.id)}"]`);
        ok(S.supplyAt === d && q1('[data-key="depot.airlifts"]'), 'open: its fields');
        press(`.card.sel [data-act="depot"]`);
        ok(S.supplyAt === null && !q1('[data-key="depot.airlifts"]'), 'closed again');
    });
    await pathOf(`${d.name}'s airlifts`, () => { open(d); setKey('depot.airlifts', '3'); }, j => {
        ok(j.bases.find(b => b.id === d.id).airlifts === 3, 'three flights');
        ok(q1('.card.sel small').textContent.startsWith('3 airlift flights · production'), 'the head says what the game flies', q1('.card.sel small').textContent);
    });
    if (d.production) await pathOf(`${d.name}'s production to 0 (the game's own: the key left out)`, () => { open(d); setKey('depot.production', '0'); }, j => ok(!('production' in j.bases.find(b => b.id === d.id)), 'no key', j.bases.find(b => b.id === d.id)));
    await pathOf(`${d.name}'s production of 0.5`, () => { open(d); setKey('depot.production', '0.5'); }, j => ok(j.bases.find(b => b.id === d.id).production === 0.5, 'a share'));
    for (const [k, v, want] of [['airlifts', '-1', 'That is a whole number, 0 or more.'], ['airlifts', '1.5', 'That is a whole number, 0 or more.'], ['airlifts', '', 'That is a whole number, 0 or more.'],
        ['production', '-1', 'Production is a number, 0 or more.'], ['production', 'x', 'Production is a number, 0 or more.']])
        await refusedOf(`${k} of "${v}"`, () => { open(d); setKey('depot.' + k, v); }, want);
    await pathOf(`${plain.name} fed from ${d.name} (+ feeds)`, () => { open(d); press('[data-act="addFeeds"]'); setKey('depot.feeds', plain.id); }, j => {
        ok(j.bases.find(b => b.id === plain.id).supplyFrom === d.id, 'its supplyFrom');
        ok([...q1('.card.sel').querySelectorAll('.chip')].some(c => c.textContent.startsWith(plain.name)), 'a chip on the depot\'s card');
    });
    await refusedOf(`${d.name} fed from itself`, () => { open(d); press('[data-act="addFeeds"]'); q1('[data-key="depot.feeds"]').append(new F.Option('x', d.id)); setKey('depot.feeds', d.id); }, 'A base is supplied from a depot.');
    const fed = C().bases.find(b => b.supplyFrom === d.id);
    if (fed) await pathOf(`${fed.name} no longer fed from ${d.name} (its ×)`, () => { open(d); press(`[data-act="unfeed"][data-arg="${F.CSS.escape(fed.id)}"]`); }, j => ok(!('supplyFrom' in j.bases.find(b => b.id === fed.id)), 'from the nearest depot'));
    else skip('a base no longer fed', 'none fed');
    if (d2) {
        await pathOf(`${d.name} tops up ${d2.name}`, () => { open(d); press('[data-act="addTopsUp"]'); setKey('depot.topsUp', d2.id); }, j => ok(JSON.stringify(j.bases.find(b => b.id === d.id).topsUp) === JSON.stringify([d2.id]), 'topsUp', j.bases.find(b => b.id === d.id).topsUp));
        await t(`${d.name} no longer tops up ${d2.name} (its ×): the key goes when empty`, () => {
            open(d); press('[data-act="addTopsUp"]'); setKey('depot.topsUp', d2.id);
            const mid = both(), depth = M.model.depth();
            press(`[data-act="untop"][data-arg="${F.CSS.escape(d2.id)}"]`);
            ok(!('topsUp' in d) && M.model.depth() === depth + 1, 'no topsUp, one step', frozen(d));
            M.model.undo();
            sameText(both(), mid, 'undo gives it back');
        });
        await refusedOf(`${d.name} tops up ${d2.name} twice`, () => {
            M.model.edit(d, 'test', o => { o.topsUp = [d2.id]; });
            const before = both();
            open(d); press('[data-act="addTopsUp"]'); q1('[data-key="depot.topsUp"]').append(new F.Option('x', d2.id)); setKey('depot.topsUp', d2.id);
            if (both() !== before) throw new Error('it changed');
            M.model.undo();
        }, `${d.name} tops up ${d2.name} already.`);
    } else skip('tops up', 'one depot a side');
    await refusedOf(`${d.name} tops itself up`, () => { open(d); press('[data-act="addTopsUp"]'); q1('[data-key="depot.topsUp"]').append(new F.Option('x', d.id)); setKey('depot.topsUp', d.id); }, 'A depot can\'t top itself up.');
    const enemyDepot = depots.find(x => x.side !== side);
    if (enemyDepot) await refusedOf(`${d.name} tops up the other side's ${enemyDepot.name}`, () => { open(d); press('[data-act="addTopsUp"]'); q1('[data-key="depot.topsUp"]').append(new F.Option('x', enemyDepot.id)); setKey('depot.topsUp', enemyDepot.id); }, 'A depot tops up another depot of its side.');
    const sideObj = C().sides[sideIndex(side)];
    await pathOf('a merchant pool of 1.2', () => { open(); setKey('side.merchantPool', '1.2'); }, j => ok(j.sides[sideIndex(side)].merchantPool === 1.2, '1.2'));
    if (sideObj.merchantPool) await pathOf('a merchant pool of 0: the game\'s default, the key left out', () => { open(); setKey('side.merchantPool', '0'); }, j => ok(!('merchantPool' in j.sides[sideIndex(side)]), 'no key'));
    await refusedOf('a merchant pool of -1', () => { open(); setKey('side.merchantPool', '-1'); }, 'The merchant pool is a number, 0 or more; 0 means the default.');
    const busy = depots.find(x => R.depotInUse(x));
    if (busy) await refusedOf(`${busy.name}, a working depot, no longer a depot`, () => { open(busy); M.sea.supply.click(null, { act: 'undepot' }); }, R.depotInUse(busy));

    // ---- The game's lanes ----
    const lanesHere = () => S.lanes.list && S.lanes.key === S.lanes.now && !S.lanes.busy;
    await t('the game\'s sea lanes arrive, the host\'s own, and follow a change', async () => {
        open(d);
        await until(lanesHere, 120000, 'the lanes did not come');
        S.openPanel();
        ok(noteText().includes('The lines on the globe are the game\'s own sea lanes, round the land.'), 'the window says what the lines are', noteText());
        const ask = () => host(`/api/lanes?folder=${encodeURIComponent(M.model.folder)}`, { campaign: json(), regions: M.model.regions });
        let h = await ask();
        ok(h.status === 200 && JSON.stringify(h.json.lanes) === JSON.stringify(S.lanes.list) && JSON.stringify(h.json.unreached) === JSON.stringify(S.lanes.unreached), 'the page holds the host\'s very lanes', h.status);
        ok(S.lanes.list.every(l => ['trunk', 'feeder', 'topUp', 'plain'].includes(l.kind) && l.points.length >= 4), 'each of a kind the game has, with its points');
        const cut = S.lanes.unreached.filter(u => u.side === side), head = [...body().querySelectorAll('h4')].find(x => /^Not reached by sea/.test(x.textContent));
        ok(cut.length ? head && head.textContent === `Not reached by sea · ${cut.length}` : !head, 'what the chain leaves unsupplied is listed, in the game\'s words', [cut.length, head && head.textContent]);
        press('[data-act="addFeeds"]'); setKey('depot.feeds', plain.id);
        await until(lanesHere, 120000, 'the lanes did not come again');
        h = await ask();
        ok(JSON.stringify(h.json.lanes) === JSON.stringify(S.lanes.list), 'after the change, the host\'s lanes for it');
        ok(S.lanes.list.some(l => l.to === plain.id) || S.lanes.unreached.some(u => u.to === plain.id), `${plain.name} has its lane, or is said to be out of reach`);
        tool('supply');
        const b = C().bounds;
        look((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2, M.Globe.smallest());
        const whole = medianOf(M.draw.paint);
        measure('supplyLanesRedrawMs', whole);
        ok(whole <= REDRAW_MS, `the whole theatre redrawn with the lanes within ${REDRAW_MS} ms`, `${whole.toFixed(1)} ms`);
    });
    await t('a host that can\'t route them (501): straight lines, and the window says why', async () => {
        const real = F.fetch;
        let asked = 0;
        F.fetch = (u, o) => String(u).startsWith('/api/lanes') ? (asked++, Promise.resolve(new F.Response(JSON.stringify({ error: 'This host needs a running campaign for the lanes.' }), { status: 501, headers: { 'Content-Type': 'application/json' } }))) : real.call(F, u, o);
        try {
            M.model.edit(plain, 'test', o => { o.supplyFrom = d.id; });
            await until(() => S.lanes.status === 501 && !S.lanes.busy, 60000, 'no 501 came');
            open(d);
            ok(noteText().includes('The game\'s own routes can\'t be shown here (This host needs a running campaign for the lanes.): the lines go straight from depot to base.'), 'the window says why, in the host\'s words', noteText());
            ok(S.lanes.list === null && !S.lanes.unreached.length, 'no lanes held: the globe draws straight lines');
            const n = asked;
            M.model.edit(plain, 'test', o => { delete o.supplyFrom; });
            await pause(2500);
            ok(asked === n, 'not asked again until the campaign opens again', [n, asked]);
            const whole = medianOf(M.draw.paint);
            measure('supplyStraightRedrawMs', whole);
            ok(whole <= REDRAW_MS, `redrawn with straight lines within ${REDRAW_MS} ms`, `${whole.toFixed(1)} ms`);
        } finally { F.fetch = real; }
        await openPage(M.model.folder);
    });
    // (The page was opened again above: what it holds now, by id.)
    const dId = d.id, plainId = plain.id;
    await t('markup in a depot\'s name stays text', async () => {
        const d = M.model.base(dId);
        M.model.edit(d, 'test', o => { o.name = MARKUP; });
        open(d);
        await markupInert(body(), 'the Supply window');
    });
    await t('a base made a depot, its numbers, the merchant pool, saved and reloaded: the same', async () => {
        const plain = M.model.base(plainId);
        open(); press('[data-act="makeDepot"]'); setKey('supply.makeDepot', plain.id);
        open(plain); setKey('depot.airlifts', '2'); setKey('depot.production', '0.7');
        open(); setKey('side.merchantPool', '0.8');
        const a = await M.S.save();
        ok(a && a.ok, 'saved: the game takes it', a && a.errors);
        const savedC = json();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        const b = M.model.base(plain.id);
        ok(b.depot === true && b.airlifts === 2 && b.production === 0.7 && C().sides[sideIndex(side)].merchantPool === 0.8, 'its numbers', frozen(b));
    });
}

// ---- Patrol routes ----
async function patrolsTests() {
    const R = live('R'), S = live('S');
    const c = openSquare(0.6, C().bounds.lonMax > 180 ? [[33, 180]] : []);
    if (!c) return ok(false, 'a stretch of open sea', 'none found');
    const pts = square(c, 0.6).slice(0, 3), routes = () => C().patrols || [], n0 = routes().length;
    const free = uniqueName(C().forces, f => f.type === 'Surface' && !f.at && !routes().some(r => r.force === f.name) && !R.patrolForceNote(f) && !/[<>]/.test(f.name))
        || uniqueName(C().forces, f => f.type === 'Surface' && !routes().some(r => r.force === f.name) && !R.patrolForceNote(f));
    if (!free) return skip('patrols', 'no group of ships without a route');
    await pathOf(`a new route of ${free.name}: chosen in the window, its points clicked, Enter`, () => {
        tool('patrols'); press('[data-act="newRoute"]');
        ok(S.routeMode === 'pick' && q1('select[data-key="route.force"]'), 'New route asks for the group');
        setKey('route.force', free.name);
        ok(S.routeMode === 'points', 'then its points');
        for (const p of pts) clickMap(p[0], p[1], 20);
        ok(noteText().some(n => n.startsWith(`${free.name}: 3 points.`)), 'the window counts them', noteText());
        key('Enter');
    }, j => {
        const r = j.patrols[j.patrols.length - 1];
        ok(j.patrols.length === n0 + 1 && JSON.stringify(Object.keys(r)) === '["force","points"]' && r.force === free.name && r.points.length === 3 && r.points.every((p, i) => at(p, pts[i], CLICK_DEG)), 'the route: its group, its points where clicked', r);
        ok(S.selected && S.selected.kind === 'patrol' && S.selected.ref === routes()[n0] && !S.routeMode, 'chosen, the drawing over');
        ok(said() === `${free.name} patrols 3 points in a loop.`, 'the page says so', said());
    });
    const atSea = uniqueName(C().forces, f => f.type === 'Surface' && f.at && !routes().some(r => r.force === f.name) && !C().forces.some(o => o !== f && o.at && km(o.at, f.at) < 30) && !C().bases.some(b => km([b.lat, b.lon], f.at) < 30));
    if (atSea) await pathOf(`a new route of ${atSea.name}: clicked at sea on the globe`, () => {
        tool('patrols'); press('[data-act="newRoute"]');
        clickMap(atSea.at[0], atSea.at[1], 30);
        ok(S.routeMode === 'points' && S.route && S.route.force === atSea.name, 'the group clicked is the route\'s', S.route);
        clickMap(pts[0][0], pts[0][1], 20);
        key('Enter');
    }, j => ok(j.patrols[n0].force === atSea.name && j.patrols[n0].points.length === 1, 'one point is a route (the game\'s least)', j.patrols[n0]));
    else skip('a route from a group clicked at sea', 'no lone group at sea');
    await firstOf('the first route of a campaign with none', c => c, 'patrols', () => {
        tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', free.name);
        for (const p of pts) clickMap(p[0], p[1], 20);
        key('Enter');
    }, (j, r) => ok(r.force === free.name && r.points.length === 3, 'the route', r));
    const routed = routes().find(r => (r.points || []).length >= 2 && C().forces.some(f => f.name === r.force) && r.points.every(p => R.insideBounds(p[0], p[1])));
    if (routed) await t(`${routed.force}, which has a route, opens it`, () => {
        const before = both();
        tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', routed.force);
        ok(both() === before && S.selected && S.selected.ref === routed && !S.routeMode && said() === `${routed.force} has a route already: here it is.`, 'its route chosen, nothing new', said());
    });
    const notShips = C().forces.find(f => f.type !== 'Surface');
    if (notShips) await refusedOf(`${notShips.name} (${notShips.type}) given a route`, () => { tool('patrols'); press('[data-act="newRoute"]'); M.patrols.chooseForce(notShips); }, `${notShips.name} is not a group of ships: only ships patrol.`);
    await t('a route\'s point outside the map, Backspace, Enter with no points, Esc', () => {
        tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', free.name);
        const b = C().bounds, before = both();
        S.say('');
        clickMap(b.latMax + 1.5, (b.lonMin + b.lonMax) / 2, 20);
        ok(S.route.points.length === 0 && said() === R.OUTSIDE, `outside the map: "${R.OUTSIDE}"`, said());
        S.say('');
        key('Enter');
        ok(said() === 'Click at least one point on the sea first.' && both() === before, 'Enter with none: "Click at least one point on the sea first."', said());
        clickMap(pts[0][0], pts[0][1], 20); clickMap(pts[1][0], pts[1][1], 20);
        key('Backspace');
        ok(S.route.points.length === 1, 'Backspace takes the last point back', S.route.points.length);
        key('Escape');
        ok(!S.routeMode && !S.route && both() === before, 'Esc drops the route');
    });
    await t('the only point of a route, or one dragged outside the map', async () => {
        tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', free.name); clickMap(pts[0][0], pts[0][1], 20); key('Enter');
        const before = both(), depth = M.model.depth(), b = C().bounds;
        S.say('');
        M.patrols.removeRoutePoint(0);
        ok(both() === before && M.model.depth() === depth && said() === 'A route keeps at least one point.', '"A route keeps at least one point."', said());
        S.say('');
        M.patrols.moveRoutePoint(0, b.latMax + 2, (b.lonMin + b.lonMax) / 2);
        ok(both() === before && said() === R.OUTSIDE, `"${R.OUTSIDE}"`, said());
    });
    if (routed) {
        // (As loaded: the route itself changes under the tests.)
        const i = routes().indexOf(routed), p0 = [routed.points[0][0], cont(routed.points[0][1])], count = routed.points.length, wasHold = !!routed.hold;
        const to = [p0[0] + (R.insideBounds(p0[0] + 0.5, p0[1]) ? 0.5 : -0.5), p0[1] + (R.insideBounds(p0[0], p0[1] + 0.5) ? 0.5 : -0.5)];
        await pathOf(`a point of ${routed.force}'s route dragged`, () => { tool('patrols'); select('patrol', routed); M.draw.paint(); dragMap(p0, to, 30); },
            j => ok(at(j.patrols[i].points[0], to, CLICK_DEG) && j.patrols[i].points.length === count, 'it stands where it was dropped', j.patrols[i].points[0]));
        await pathOf('Delete on a route\'s point takes it out', () => {
            tool('patrols'); select('patrol', routed); look(p0[0], p0[1], 30);
            const [x, y] = screenOf(...p0);
            mouse($p('map'), 'mousemove', x, y, 0);
            key('Delete');
        }, j => ok(j.patrols[i].points.length === count - 1, 'one point fewer'));
        await pathOf(`${routed.force}'s route a bastion (the tick)`, () => { tool('patrols'); select('patrol', routed); S.openPanel(); press('[data-tick="hold"]'); },
            j => ok(wasHold ? !('hold' in j.patrols[i]) : j.patrols[i].hold === true, 'hold flips, left out when off'));
        await pathOf(`${routed.force}'s route deleted`, () => { tool('patrols'); select('patrol', routed); S.openPanel(); press('[data-act="deleteRoute"]'); }, j => ok(!j.patrols.some(r => r.force === routed.force), 'gone'));
        await t('speed: a route\'s point dragged', () => {
            tool('patrols'); select('patrol', routed); look(p0[0], p0[1], 30);
            const move = timedDrag(p0);
            measure('routePointMoveMs', move);
            ok(move <= REDRAW_MS, `a point moved and its frame within ${REDRAW_MS} ms`, `${move.toFixed(1)} ms`);
        });
        await t('markup in a patrolling group\'s name stays text', async () => {
            const f = C().forces.find(x => x.name === routed.force);
            select('force', f); setKey('name', MARKUP);
            ok(routes()[i].force === MARKUP, 'the route follows the name');
            tool('patrols'); select('patrol', routes()[i]); S.openPanel();
            await markupInert(body(), 'the Patrol routes window');
        });
    } else skip('a route\'s points', 'no route of two points');
    await t('a route made, saved and reloaded: the same', async () => {
        tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', free.name);
        for (const p of pts) clickMap(p[0], p[1], 20);
        key('Enter');
        S.openPanel(); press('[data-tick="hold"]');
        const a = await M.S.save();
        ok(a && a.ok, 'saved: the game takes it', a && a.errors);
        const savedC = json();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        const r = routes().find(x => x.force === free.name);
        ok(r && r.hold === true && r.points.length === 3 && r.points.every((p, k) => at(p, pts[k], CLICK_DEG)), 'the route, where it was', r);
    });
}

// ---- Opening moves ----
async function openingTests() {
    const R = live('R'), S = live('S');
    const lone = b => !C().bases.some(o => o !== b && km([o.lat, o.lon], [b.lat, b.lon]) < 60) && !C().forces.some(f => f.at && km(f.at, [b.lat, b.lon]) < 25);
    const taken = () => new Set((C().invasions || []).flatMap(i => [i.landing, i.escort]));
    const freeAtSea = s => C().forces.filter(f => f.side === s && f.type === 'Surface' && f.at && !taken().has(f.name)).sort((a, b) => String(a.name).localeCompare(String(b.name)));
    const ls = C().sides.find(s => freeAtSea(s.id).length >= 2) || C().sides.find(s => freeAtSea(s.id).length);
    const invasions = () => C().invasions || [], n0 = invasions().length;
    if (ls) {
        const [g, escort] = freeAtSea(ls.id);
        const tgt = C().bases.filter(b => b.side !== ls.id && lone(b) && !R.landingRefused({ landing: g.name, troops: [], target: b.id, sailHours: 0 })).sort((a, b) => b.lat - a.lat)[0];
        const troops = C().forces.find(f => f.side === ls.id && f.type === 'Ground');
        if (tgt) await pathOf(`a new landing by ${g.name}: its target clicked on the globe`, () => {
            tool('opening'); press('[data-act="newLanding"]'); setKey('lf.side', ls.id); setKey('lf.landing', g.name);
            if (escort) setKey('lf.escort', escort.name);
            clickMap(tgt.lat, tgt.lon, 40);
            ok(S.landingForm && S.landingForm.target === tgt.id, 'the base clicked is its target', S.landingForm && S.landingForm.target);
            if (troops) { press('[data-act="addTroops"]'); setKey('lf.troops', troops.name); }
            setKey('lf.sailHours', '12');
            press('[data-act="makeLanding"]');
        }, j => {
            const want = { landing: g.name, troops: troops ? [troops.name] : [] };
            if (escort) want.escort = escort.name;
            want.target = tgt.id; want.sailHours = 12;
            ok(j.invasions.length === n0 + 1 && JSON.stringify(j.invasions[n0]) === JSON.stringify(want), 'the game\'s fields, in the campaigns\' order (InvasionDefinition)', j.invasions[n0]);
            ok(said() === `${g.name} lands at ${tgt.name} in 12 h.` && S.selected && S.selected.ref === invasions()[n0], 'chosen; the page says so', said());
        });
        else skip('a new landing', 'no lone enemy base');
        if (tgt) await firstOf('the first landing of a campaign with none', c => c, 'invasions', () => {
            tool('opening'); press('[data-act="newLanding"]'); setKey('lf.side', ls.id); setKey('lf.landing', g.name);
            clickMap(tgt.lat, tgt.lon, 40);
            press('[data-act="makeLanding"]');
        }, (j, i) => ok(i.landing === g.name && i.target === tgt.id, 'the landing', i));
        await refusedOf('a new landing with no target', () => { tool('opening'); press('[data-act="newLanding"]'); setKey('lf.side', ls.id); setKey('lf.landing', g.name); M.opening.opening.click(null, { act: 'makeLanding' }); }, 'Choose the base it lands at.');
        await refusedOf('a new landing in -1 hours', () => { tool('opening'); press('[data-act="newLanding"]'); setKey('lf.sailHours', '-1'); if (S.landingForm.sailHours !== 0) throw new Error('the form took it'); }, 'It lands in a number of hours, 0 or more.');
    } else skip('a new landing', 'no free group at sea');
    const inv = invasions()[0];
    if (inv) {
        const lf = C().forces.find(f => f.name === inv.landing);
        const choose = () => { tool('opening'); select('invasion', inv); S.openPanel(); };
        await pathOf(`the landing by ${inv.landing}: its hours`, () => { choose(); setKey('inv.sailHours', '5'); }, j => ok(j.invasions[0].sailHours === 5, '5 h'));
        if (inv.escort) await pathOf(`the landing by ${inv.landing}: no escort`, () => { choose(); setKey('inv.escort', ''); }, j => ok(!('escort' in j.invasions[0]), 'the key left out'));
        await refusedOf(`the landing by ${inv.landing} in -1 hours`, () => { choose(); setKey('inv.sailHours', '-1'); }, 'It lands in a number of hours, 0 or more.');
        const ownBase = C().bases.find(b => b.side === lf.side);
        await refusedOf(`the landing by ${inv.landing} at its own side's base`, () => { choose(); q1('[data-key="inv.target"]').append(new F.Option('x', ownBase.id)); setKey('inv.target', ownBase.id); },
            `${ownBase.name} belongs to ${M.model.sideName(lf.side)}: a landing goes for an enemy base.`);
        const inPort = C().forces.find(f => f.side === lf.side && f.type === 'Surface' && !f.at && !taken().has(f.name));
        if (inPort) await refusedOf(`a group in port made the landing group`, () => { choose(); q1('[data-key="inv.landing"]').append(new F.Option('x', inPort.name)); setKey('inv.landing', inPort.name); },
            `${inPort.name} is in port: a landing under way starts at sea (put it to sea in Naval and air forces).`);
        const second = invasions()[1];
        if (second && C().forces.find(f => f.name === second.landing).side === lf.side) await refusedOf('another landing\'s group made this one\'s', () => { choose(); q1('[data-key="inv.landing"]').append(new F.Option('x', second.landing)); setKey('inv.landing', second.landing); },
            `${second.landing} is the landing group of another landing already.`);
        await pathOf(`the landing by ${inv.landing} deleted`, () => { choose(); press('[data-act="deleteLanding"]'); }, j => ok(!(j.invasions || []).some(i => i.landing === inv.landing), 'gone'));
    } else skip('a landing under way', 'none');

    // ---- Bases taken before the start ----
    const capturable = C().sides.flatMap(s => C().bases.filter(b => b.side !== s.id && lone(b) && !R.captureRefused(b, s.id)).map(b => [b, s.id]));
    if (capturable.length) {
        const [b, by] = capturable[0], group = R.baseGroup(b).map(x => x.id);
        await pathOf(`${b.name} taken before the start, clicked on the globe`, () => {
            tool('opening'); press('[data-act="addCaptured"]'); clickMap(b.lat, b.lon, 40);
            ok(S.captureForm && S.captureForm.base === b.id && S.captureForm.side === by, 'the form has it, and the other side', S.captureForm);
            setKey('cf.side', by);
            press('[data-act="capture"]');
        }, j => {
            const nations = C().sides.find(s => s.id === by).nations;
            ok(group.every(id => { const x = j.bases.find(y => y.id === id); return x.side === by && x.captured === true && nations.includes(x.nation); }), 'it and its port\'s airfields: the other side\'s, captured, under a nation of it', group);
        });
        await t(`${b.name} given back by its ×: exactly as it was`, () => {
            tool('opening'); press('[data-act="addCaptured"]'); setKey('cf.base', b.id); press('[data-act="capture"]');
            const depth = M.model.depth();
            press(`[data-act="giveBack"][data-arg="${F.CSS.escape(b.id)}"]`);
            sameText(json(), baseline, 'the campaign as it loaded');
            ok(M.model.depth() === depth + 1, 'one step');
        });
    } else skip('a base taken before the start', 'none free');
    const already = C().bases.find(b => b.captured);
    if (already) {
        await refusedOf(`${already.name}, taken already, taken again`, () => { tool('opening'); press('[data-act="addCaptured"]'); q1('[data-key="cf.base"]').append(new F.Option('x', already.id)); setKey('cf.base', already.id); M.opening.opening.click(null, { act: 'capture' }); }, `${already.name} is taken at the start already.`);
        await refusedOf(`${already.name}, taken in the file, given back`, () => { tool('opening'); M.opening.opening.click(null, { act: 'giveBack', arg: already.id }); }, 'Who held it before is not known here: undo, or set its side in Bases.');
    }
    const ownTaken = C().bases.find(b => !b.captured);
    await refusedOf(`${ownTaken.name} taken by its own side`, () => {
        tool('opening'); press('[data-act="addCaptured"]'); setKey('cf.base', ownTaken.id);
        q1('[data-key="cf.side"]').append(new F.Option('x', ownTaken.side)); setKey('cf.side', ownTaken.side); M.opening.opening.click(null, { act: 'capture' });
    }, `${ownTaken.name} belongs to ${M.model.sideName(ownTaken.side)} already: choose an enemy base.`);
    const heldBase = C().bases.find(b => !b.captured && R.sideHeld(b));
    if (heldBase) await refusedOf(`${heldBase.name}, which others name, taken`, () => { tool('opening'); press('[data-act="addCaptured"]'); setKey('cf.base', heldBase.id); M.opening.opening.click(null, { act: 'capture' }); }, /is named by .+: move those first\.$/);

    // ---- What the enemy may try ----
    const es = ((C().enemyLandings || [])[0] || (C().enemyDistractions || [])[0] || { side: C().sides[1].id }).side, def = R.defenderOf(es);
    const enemy = (list, open) => { tool('opening'); press(`[data-act="newEnemy"][data-arg="${list}"]`); setKey('e.side', es); if (open) open(); };
    const keep = () => { const k = q1('[data-enemy-keep]'); if (k.dataset.act) k.click(); else M.opening.opening.click(null, { act: 'keepEnemy' }); };
    const last = (j, list) => j[list][j[list].length - 1];
    const bigAt = C().bases.find(b => b.side === def && !R.enemyLandingWhy({ side: es, target: b.id }));
    const nE = (C().enemyLandings || []).length, nD = (C().enemyDistractions || []).length;
    if (bigAt) await pathOf(`a new big landing at ${bigAt.name}, from a port, once`, () => enemy('enemyLandings', () => {
        setKey('e.target', bigAt.id); typeKey('e.name', 'Test landing'); press('[data-tick="once"]');
        const port = C().bases.find(b => b.side === es && b.kind !== 'AirBase');
        press('[data-act="addFrom"]'); setKey('e.from', port.id);
        keep();
    }), j => {
        const port = C().bases.find(b => b.side === es && b.kind !== 'AirBase');
        ok(j.enemyLandings.length === nE + 1 && JSON.stringify(last(j, 'enemyLandings')) === JSON.stringify({ side: es, name: 'Test landing', target: bigAt.id, once: 'his', from: [port.id] }), 'the game\'s fields, in their order', last(j, 'enemyLandings'));
    });
    else skip('a big landing at a base', 'no base the game would take');
    const regions = R.landRegions();
    let beachAt = null, beachRegion = null;
    for (const r of regions) {
        if (beachAt) break;
        for (let i = 0; i < land().n && !beachAt; i += 3) {
            const p = [land().centres[i * 2], land().centres[i * 2 + 1]];
            if (R.regionContains(r, p[0], p[1]) && R.insideBounds(p[0], p[1]) && !R.inSparedHome(def, null, p[0], p[1]) && !C().bases.some(b => km([b.lat, b.lon], p) < 40)) { beachAt = p; beachRegion = r; }
        }
    }
    if (beachAt) await pathOf(`a new big landing on a beach in ${beachRegion.name}, clicked on the globe`, () => enemy('enemyLandings', () => {
        setKey('e.target', ''); press('[data-tick="beach"]'); typeKey('e.beach.name', 'Test beach'); setKey('e.beach.name', 'Test beach'); setKey('e.beach.region', beachRegion.id);
        press('[data-act="pickPlace"][data-arg="beach"]');
        clickMap(beachAt[0], beachAt[1], 40);
        ok(S.enemyForm.e.beach.lat != null && !S.openPick, 'the beach is where clicked', S.enemyForm.e.beach);
        keep();
    }), j => {
        const e = last(j, 'enemyLandings');
        ok(e.side === es && !('target' in e) && e.beach.name === 'Test beach' && e.beach.region === beachRegion.id && at([e.beach.lat, e.beach.lon], beachAt) && JSON.stringify(Object.keys(e.beach)) === '["name","region","lat","lon"]', 'a beach: name, region and place', e);
    });
    else skip('a big landing on a beach', 'no land region with room');
    const minor = C().bases.find(b => b.side === def && R.minorPlace(b) && !R.distractionWhy({ side: es, kind: 'landing', target: b.id, homeland: R.inSparedHome(def, b) || undefined }));
    if (minor) await pathOf(`a new small landing at ${minor.name}`, () => enemy('enemyDistractions', () => { setKey('e.target', minor.id); keep(); }), j => {
        const want = { side: es, kind: 'landing', target: minor.id };
        if (R.inSparedHome(def, minor)) want.homeland = true;
        ok(j.enemyDistractions.length === nD + 1 && JSON.stringify(last(j, 'enemyDistractions')) === JSON.stringify(want), 'its fields, "homeland" worked out as the game checks it', last(j, 'enemyDistractions'));
    });
    else skip('a small landing', 'no minor place');
    const decoy = C().bases.find(b => b.side === def && !R.distractionWhy({ side: es, kind: 'feint', target: b.id }));
    if (decoy) await pathOf(`a new feint at ${decoy.name}`, () => enemy('enemyDistractions', () => { setKey('e.kind', 'feint'); setKey('e.target', decoy.id); typeKey('e.name', 'Test feint'); keep(); }),
        j => ok(JSON.stringify(last(j, 'enemyDistractions')) === JSON.stringify({ side: es, kind: 'feint', name: 'Test feint', target: decoy.id }), 'a decoy target only', last(j, 'enemyDistractions')));
    if (bigAt) await firstOf('the first big landing of a campaign with none', c => c, 'enemyLandings', () => enemy('enemyLandings', () => { setKey('e.target', bigAt.id); keep(); }),
        (j, e) => ok(e.side === es && e.target === bigAt.id, 'the landing', e));
    if (decoy) await firstOf('the first feint of a campaign with none', c => c, 'enemyDistractions', () => enemy('enemyDistractions', () => { setKey('e.kind', 'feint'); setKey('e.target', decoy.id); keep(); }),
        (j, e) => ok(e.kind === 'feint' && e.target === decoy.id, 'the feint', e));
    const sea = openSquare(0.3);
    if (sea) await pathOf('a new demonstration, its place clicked at sea, weekly', () => enemy('enemyDistractions', () => {
        setKey('e.kind', 'demonstration'); press('[data-act="pickPlace"][data-arg="point"]'); clickMap(sea[0], sea[1], 30); press('[data-tick="weekly"]'); keep();
    }), j => { const e = last(j, 'enemyDistractions'); ok(e.side === es && e.kind === 'demonstration' && at(e.point, sea) && e.weekly === true && JSON.stringify(Object.keys(e)) === '["side","kind","point","weekly"]', 'a point at sea, weekly', e); });
    // (Each refused with the reason the game would leave it out for, in the page's words; the button greyed with it.)
    const leftOut = async (name, list, fill, want) => refusedOf(name, () => {
        enemy(list, fill);
        const k = q1('[data-enemy-keep]');
        if (k.dataset.act || !k.classList.contains('off') || k.title !== want) throw new Error(`the button: ${k.outerHTML}`);
        if (q1('[data-enemy-why]').textContent !== `The game would leave it out: ${want}`) throw new Error(q1('[data-enemy-why]').textContent);
        M.opening.opening.click(null, { act: 'keepEnemy' });
    }, want);
    await leftOut('a big landing with neither target nor beach', 'enemyLandings', () => setKey('e.target', ''), 'It needs a target base or a beach.');
    if (bigAt) await leftOut('an opening retry with no landing under way there', 'enemyLandings', () => { setKey('e.target', bigAt.id); press('[data-tick="opening"]'); },
        `An opening landing's retry needs a landing of ${M.model.sideName(es)}'s under way on its target.`);
    await leftOut('a feint with no target', 'enemyDistractions', () => { setKey('e.kind', 'feint'); setKey('e.target', ''); }, 'A feint turns back from a target base: it needs one, and nothing else.');
    await leftOut('a demonstration with no place', 'enemyDistractions', () => setKey('e.kind', 'demonstration'), 'A demonstration shows itself off a coast: click its place at sea, inside the campaign\'s map.');
    const bigPlace = C().bases.find(b => b.side === def && !R.minorPlace(b));
    if (bigPlace) await leftOut(`a small landing at ${bigPlace.name}, no minor place`, 'enemyDistractions', () => { q1('[data-key="e.target"]').append(new F.Option('x', bigPlace.id)); setKey('e.target', bigPlace.id); },
        `${bigPlace.name} is no minor place: a small landing takes a port that is no depot or yard, or an airfield with no port.`);
    await refusedOf('a demonstration\'s place clicked outside the map', () => {
        enemy('enemyDistractions', () => setKey('e.kind', 'demonstration'));
        press('[data-act="pickPlace"][data-arg="point"]');
        const b = C().bounds;
        clickMap(b.latMax + 1.5, (b.lonMin + b.lonMax) / 2, 20);
        if (S.enemyForm.e.point) throw new Error('the point was taken');
    }, R.OUTSIDE);
    const e0 = (C().enemyLandings || [])[0], e0Once = !!(e0 && e0.once);
    if (e0) {
        await pathOf(`${R.entryName(e0)} edited: once flipped, the changes kept`, () => { tool('opening'); press('[data-act="entry"][data-arg="enemyLandings:0"]'); press('[data-tick="once"]'); keep(); },
            j => ok(e0Once ? !('once' in j.enemyLandings[0]) : j.enemyLandings[0].once === 'his', 'once flips'));
        await pathOf(`${R.entryName(e0)} deleted`, () => { tool('opening'); press('[data-act="entry"][data-arg="enemyLandings:0"]'); press('[data-act="deleteEnemy"]'); },
            j => ok((j.enemyLandings || []).length === nE - 1, 'one fewer'));
    }
    // ---- What the game would drop: marked with the host's reason ----
    const k0 = (C().enemyLandings || []).findIndex(e => e.target && M.model.base(e.target));
    if (k0 >= 0) await t('an entry the game would now leave out is marked with its reason', async () => {
        const e = C().enemyLandings[k0], b = M.model.base(e.target);
        M.model.edit(b, 'test', o => { o.notObjectiveFor = (o.notObjectiveFor || []).concat([e.side]); });
        const a = await checkNow(), dropped = R.droppedEntries(a.warnings), key2 = 'enemyLandings:' + R.entryName(e);
        ok(dropped[key2] && dropped[key2].some(w => w.includes('notObjectiveFor')), 'the host\'s Check leaves it out, saying why', (a.warnings || []).map(w => w.text).filter(w => /entry/.test(w)));
        tool('opening'); S.openPanel();
        const row = q1(`[data-act="entry"][data-arg="enemyLandings:${k0}"]`), name = row.querySelector('.name'), note = row.nextElementSibling;
        ok(/e07a6e/.test(name.getAttribute('style') || ''), 'its row is red');
        ok(note && note.classList.contains('note') && /^The game leaves (it|part of it) out: /.test(note.textContent) && note.textContent.includes('notObjectiveFor'), 'with the game\'s reason under it', note && note.textContent);
        const marked = [...body().querySelectorAll('[data-act="entry"] .name')].filter(n => /e07a6e/.test(n.getAttribute('style') || '')).length;
        ok(marked === Object.keys(dropped).length, 'every entry the Check names, and no other', [marked, Object.keys(dropped)]);
    });
    await t('markup in an entry\'s name stays text', async () => {
        if (!decoy) return skip('markup in an entry', 'no feint target');
        enemy('enemyDistractions', () => { setKey('e.kind', 'feint'); setKey('e.target', decoy.id); typeKey('e.name', MARKUP); keep(); });
        tool('opening'); S.openPanel();
        await markupInert(body(), 'the Opening moves window');
    });
    await t('opening moves made, saved and reloaded: the same, and the game takes them', async () => {
        if (minor) enemy('enemyDistractions', () => { setKey('e.target', minor.id); typeKey('e.name', 'Saved landing'); keep(); });
        if (capturable.length) { tool('opening'); press('[data-act="addCaptured"]'); setKey('cf.base', capturable[0][0].id); setKey('cf.side', capturable[0][1]); press('[data-act="capture"]'); }
        if (inv) { tool('opening'); select('invasion', inv); S.openPanel(); setKey('inv.sailHours', '7'); }
        const a = await M.S.save();
        ok(a && a.ok, 'saved: the game takes it', a && a.errors);
        ok(!R.droppedEntries(a.warnings)['enemyDistractions:Saved landing'], 'and keeps the new entry');
        const savedC = json();
        await openPage(M.model.folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
    });
}

// ==== The campaign's setup: who plays a side, its nations and countries, the theatre's edges, as the game's loader takes them ====
async function campaignTests() {
    const R = M.R, sides = () => C().sides;
    const played = () => sides().findIndex(s => R.playable(s)), unplayed = () => sides().findIndex(s => !R.playable(s));
    const playedSelect = i => q1(`select[data-key="side.${i}.played"]`);
    // (A refusal through the window: nothing changes, no step, the page says why and the choice shows what the side still is.)
    const refusedChoice = (i, v, want, name) => {
        const before = json(), depth = M.model.depth(), was = playedSelect(i).value;
        M.S.say('');
        setKey(`side.${i}.played`, v);
        ok(json() === before && M.model.depth() === depth, `${name}: changes nothing`);
        ok(want.test(said()), `${name}: says why`, `it said: "${said()}"`);
        ok(playedSelect(i).value === was, `${name}: the choice still shows ${was}`, playedSelect(i).value);
    };
    if (played() < 0 || unplayed() < 0) skip('who plays a side', 'this campaign has no side the AI only plays');
    else {
        await t('a side Career starts are offered to stays played', () => {
            tool('setup');
            const p = played(), o = unplayed(), mine = sides()[p];
            setKey(`side.${o}.played`, 'player');
            ok(R.playable(sides()[o]), 'the other side can be made played', said());
            const starts = ((C().careerStarts || {}).starts || []).filter(s => R.careerStartFits(s, sides()) && s.nations.every(n => mine.nations.includes(n)));
            if (!starts.length) return skip('Career starts', 'none for the played side');
            refusedChoice(p, 'ai', /stays played: .*the Career start/, 'made the AI\'s only');
        });
        await t('a side with a war plan stays played', () => {
            tool('setup');
            const o = unplayed(), theirs = sides()[o], target = C().bases.find(b => b.side !== theirs.id);
            setKey(`side.${o}.played`, 'player');
            M.model.set(C(), 'warPlan', [...(C().warPlan || []), { side: theirs.id, target: target.id, hours: 0, days: 1 }], 'Test: a war plan');
            refusedChoice(o, 'ai', /stays played: its war plan/, 'made the AI\'s only');
        });
    }

    // ---- Nations: the loader ties a nation to its side for a force's own nation, aircraft yards, group templates and Career starts ----
    let free = null;
    for (const [i, s] of sides().entries())
        for (const n of s.nations || [])
            if (!free && !R.nationRemoveRefused(s, n) && C().bases.some(b => b.side === s.id && b.nation === n)) free = [i, n];
    if (!free) skip('a nation only bases fly goes', 'every nation with bases is tied to its side by the loader');
    else await path(`a nation only bases and land units fly goes (${free[1]})`, () => { tool('setup'); press(`[data-act="unNation"][data-arg="${free[0]}|${free[1]}"]`); },
        j => ok(!j.sides[free[0]].nations.includes(free[1]), 'it left the side', j.sides[free[0]].nations));
    const start = ((C().careerStarts || {}).starts || []).find(s => R.careerStartFits(s, sides()));
    if (start) {
        const s = sides().find(x => x.nations.includes(start.nations[0]));
        ok(/stays: .*the Career start/.test(R.nationRemoveRefused(s, start.nations[0]) || '') || /stays: .* and \d+ more/.test(R.nationRemoveRefused(s, start.nations[0]) || ''),
            'a nation a Career start is offered to stays', R.nationRemoveRefused(s, start.nations[0]));
    }

    // ---- Countries: their own land war settings go with them ----
    const given = C().landNations || {}, country = Object.keys(given).find(c => given[c] !== R.NEUTRAL && !R.countryRemoveRefused(c));
    if (!country || !C().landWar) skip('a country made neutral', 'no country on land a side can give up');
    else {
        const side = M.model.sideOf(given[country]);
        M.model.edit(C().landWar, 'Test: settings of the country\'s', o => { o.countries = o.countries || {}; o.countries[country] = { nation: side.nations[0], tempo: 30 }; });
        let question = '';
        await path(`a country made neutral takes its land war settings with it (${country})`, async () => {
            const going = M.campaign.takeCountry(country);
            await until(() => $p('dialog').classList.contains('open'), 5000, 'no question about its settings');
            question = $p('dialog').textContent;
            await answer(null, 0);
            await going;
        }, j => {
            ok(!j.landNations[country] || j.landNations[country] === R.NEUTRAL, 'it is neutral', j.landNations[country]);
            ok(!(j.landWar.countries || {})[country], 'its land war settings are gone', (j.landWar.countries || {})[country]);
            ok(/tempo/.test(question), 'the question named the settings that go', question);
        });
    }

    // ---- Land units: a template of the side's nations, else of the country's game nation ----
    await t('a land unit takes the country\'s nation when its side\'s have no template', () => {
        const country2 = Object.keys(given).find(c => given[c] !== R.NEUTRAL);
        if (!country2) return skip('the country\'s nation', 'no country on land');
        M.model.set(C(), 'divisionTemplates', R.starterTemplates('Testland'), 'Test: only Testland\'s templates');
        M.model.edit(C().landWar, 'Test: Testland', o => { o.countries = o.countries || {}; o.countries[country2] = { nation: 'Testland' }; });
        const d = { side: given[country2], nation: sides()[0].nations[0], type: 'armour' };
        R.fitTemplate(d, country2);
        ok(d.nation === 'Testland' && d.type === 'armour', 'it is a Testland armour', d);
        const e = { side: given[country2], nation: sides()[0].nations[0], type: 'armour' };
        R.fitTemplate(e);
        ok(e.nation === sides()[0].nations[0], 'without the country it keeps its nation', e);
    });

    // ---- A new base takes the country's game nation ----
    const l = land(), named = Object.entries((C().landWar || {}).countries || {}).map(([c, v]) => [c, v && v.nation])
        .find(([c, n]) => n && n !== c && sides().some(s => s.id === given[c] && s.nations.includes(n)));
    let hex = -1;
    if (named && !l.none) for (let i = 0; i < l.n && hex < 0; i++) if (l.countries[l.country[i]] === named[0] && l.owner[i] === M.model.sideNo(given[named[0]])) hex = i;
    if (hex < 0) skip('a new base takes the country\'s game nation', 'no country with a game nation of another name');
    else await path(`a new port in ${named[0]} flies ${named[1]}'s flag`, () => { const [lat, lon] = hexAt(hex); M.bases.placeBase('Port', { lat, lon }); },
        j => ok(j.bases[j.bases.length - 1].nation === named[1], `its nation is ${named[1]}`, j.bases[j.bases.length - 1].nation));

    // ---- Nations and countries added bring starting templates when the side has none ----
    const nationsList = M.S.nations || [], s0 = sides()[0], hasT = n => (C().divisionTemplates || []).some(t => t.nation === n);
    const extra = nationsList.find(n => !sides().some(s => s.nations.includes(n)) && !hasT(n));
    const s0Land = Object.values(given).includes(s0.id);
    if (!extra || !s0Land) skip('a nation added to a side with land', 'no nation of the game\'s to add, or the side has no land');
    else await path(`a nation added to a side with land gets starting templates (${extra})`, () => {
        tool('setup');
        M.S.setupAdd = { side: 0, what: 'nation' }; M.S.setupQuery = extra; M.S.openPanel();
        press(`[data-act="pickNation"][data-arg="0|${extra}"]`);
    }, j => {
        ok(j.sides[0].nations.includes(extra), 'it joined the side');
        ok(j.divisionTemplates.filter(t => t.nation === extra).map(t => t.type).join() === 'infantry,mechanised,armour,marines,airborne', 'with its five templates', j.divisionTemplates.filter(t => t.nation === extra));
    });

    // ---- A war at sea: no land map to make ----
    await t('a campaign with no country on land waits for no land map', () => {
        const look = { ...looks(), landMissing: true }, says = () => M.R.problems(look).some(p => p.text === 'The land map has not been made yet');
        ok(says(), 'with countries on land, the missing map is said');
        M.model.set(C(), 'landNations', undefined, 'Test: no countries on land');
        ok(!says(), 'with none, nothing is said: the game plays a war at sea');
    });

    // ---- The theatre's edges typed ----
    const b = frozen(C().bounds);
    if (b.lonMax > 180) await path('an east edge past 180 typed as degrees west', () => { tool('setup'); setKey('b.lonMax', String(b.lonMax + 1 - 360)); },
        j => ok(j.bounds.lonMax === b.lonMax + 1 && j.bounds.lonMin === b.lonMin, 'it is written past 180, the west edge kept', j.bounds));
    else await refused('an east edge typed west of the west edge', () => { tool('setup'); setKey('b.lonMax', String(b.lonMin - 10)); }, 'The east edge lies east of the west edge');
}

// ==== Setup and a new campaign: the theatre drawn by the pointer, every field, nations and countries, the land map made again ====
// The game's errors for a campaign, as one text: an edit the game takes leaves them as they were (a shipped campaign may carry its own).
const errorsOf = a => (a.errors || []).map(e => e.text).sort().join('\n');
// A theatre's edge (or a new box, from a point away from every edge) carried by the pointer while the theatre is drawn: hover, press,
// move, release.
function theatreDrag(from, to) {
    const a = screenOf(from[0], from[1]), b = screenOf(to[0], to[1]), map = $p('map');
    if (!a || !b) throw new Error('A point of the drag is round the back of the globe.');
    mouse(map, 'mousemove', a[0], a[1], 0);
    mouse(map, 'mousedown', a[0], a[1]);
    mouse(map, 'mousemove', (a[0] + b[0]) / 2, (a[1] + b[1]) / 2);
    mouse(map, 'mousemove', b[0], b[1]);
    mouse(map, 'mouseup', b[0], b[1], 0);
    M.draw.paint();
}
// The same, timed: each move and the frame it asks for (the middle of seven). Esc then ends the drawing: nothing is taken.
function timedTheatreDrag(from) {
    const [x, y] = screenOf(from[0], from[1]), map = $p('map'), moves = [];
    mouse(map, 'mousemove', x, y, 0);
    mouse(map, 'mousedown', x, y);
    for (let i = 1; i <= 7; i++) {
        const a = F.performance.now();
        mouse(map, 'mousemove', x + i * 8, y + i * 5);
        M.draw.paint();
        moves.push(F.performance.now() - a);
    }
    key('Escape');
    mouse(map, 'mouseup', x + 56, y + 35, 0);
    M.draw.paint();
    return moves.sort((a, b) => a - b)[3];
}
// The theatre in view whole: centred, as many pixels a degree as fit it in the globe's frame.
function lookAtTheatre(b) {
    const box = $p('map').getBoundingClientRect();
    look((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2, Math.min(box.width * 0.7 / (b.lonMax - b.lonMin), box.height * 0.7 / (b.latMax - b.latMin)));
}
// The search box of a window's nations or countries, typed into.
function searchFor(where, v) {
    const el = where.querySelector('[data-setupsearch]');
    if (!el) throw new Error('No search box for nations or countries.');
    el.value = v;
    el.dispatchEvent(new F.Event('input', { bubbles: true }));
}

async function setupTests() {
    const R = M.R, b0 = frozen(C().bounds), sides0 = frozen(C().sides), midLat = (b0.latMin + b0.latMax) / 2;
    const errors0 = errorsOf(await checkNow());
    // (What the game reads, after the edit: its loader takes the campaign as it took it before.)
    const loads = async what => {
        const a = await checkNow();
        ok(errorsOf(a) === errors0, `${what}: the game loads it as before (its loader and Validate)`, (a.errors || []).map(e => e.text).filter(e => !errors0.includes(e)).slice(0, 4));
    };
    const viaWindow = (key, v) => () => { tool('setup'); setKey(key, v); };
    // (The window's own change(), as a control of it would call it, without the page's markup: "through the model".)
    const viaModel = (key, v) => () => { tool('setup'); if (!M.campaign.setup.change({ dataset: { key }, value: v })) throw new Error(`The window takes no ${key}.`); };

    // ---- The campaign's own fields, through the page's controls and through the window's change() ----
    const day = new Date(Date.parse(C().start) + 864e5).toISOString().slice(0, 16), stars = C().stars === 3 ? '4' : '3';
    const weather = C().weather === 'pacific' ? 'atlantic' : 'pacific';
    for (const [how, via] of [['its control', viaWindow], ['the window\'s change()', viaModel]]) {
        await path(`the name, by ${how}`, via('name', 'Test campaign name'), async j => { ok(j.name === 'Test campaign name', 'the name', j.name); await loads('a name'); });
        await path(`the start, a day later, by ${how}`, via('start', day), async j => { ok(j.start === day + ':00Z', 'written in UTC, as the game reads it', j.start); await loads('a start'); });
        await path(`the stars, by ${how}`, via('stars', stars), async j => { ok(j.stars === +stars, 'a number', j.stars); await loads('the stars'); });
        await path(`the weather, by ${how}`, via('weather', weather), async j => { ok(j.weather === weather, 'the weather', j.weather); await loads('the weather'); });
        await path(`the side's starting points, by ${how}`, via('side.0.startingPoints', String((sides0[0].startingPoints || 0) + 5)),
            async j => { ok(j.sides[0].startingPoints === (sides0[0].startingPoints || 0) + 5, 'a whole number', j.sides[0].startingPoints); await loads('starting points'); });
        await path(`a side renamed, by ${how}`, via('side.1.name', 'Test side'), async j => { ok(j.sides[1].name === 'Test side' && j.sides[1].id === sides0[1].id, 'its name, the same id', j.sides[1]); await loads('a side\'s name'); });
        await path(`the north edge a degree further, by ${how}`, via('b.latMax', String(Math.min(90, b0.latMax + 1))),
            async j => { ok(j.bounds.latMax === Math.min(90, b0.latMax + 1) && j.bounds.latMin === b0.latMin && j.bounds.lonMin === b0.lonMin && j.bounds.lonMax === b0.lonMax, 'that edge only', j.bounds); await loads('the north edge'); });
    }
    const maps = (() => { tool('setup'); return otherOption('mapNames'); })();
    if (maps) await path('the map names', viaWindow('mapNames', maps), async j => { ok(j.mapNames === maps, 'a theatre of the mod\'s', j.mapNames); await loads('the map names'); });
    for (const k of ['fogOfWar', 'enemyAirlifts']) {
        const was = !!C()[k];
        await path(`the ${k} tick`, () => { tool('setup'); press(`[data-tick="${k}"]`); }, async j => { ok(j[k] === !was, `${k} ${!was}`, j[k]); await loads(k); });
    }
    for (const [k, v] of [['hq', 'Test headquarters'], ['command', 'Test command'], ['newspaper', 'Test Gazette']])
        await path(`the side's ${k}`, viaWindow(`side.0.${k}`, v), async j => { ok(j.sides[0][k] === v, k, j.sides[0][k]); await loads(k); });
    const hq = sides0.findIndex(s => s.hq);
    if (hq >= 0) await path('a headquarters emptied: the game\'s own', viaWindow(`side.${hq}.hq`, ' '), j => ok(!('hq' in j.sides[hq]), 'left out of the file', j.sides[hq]));
    for (const [edge, v] of [['latMin', b0.latMin - 1], ['lonMin', b0.lonMin - 1], ['lonMax', b0.lonMax + 1]])
        await path(`the ${edge} edge a degree further out`, viaWindow(`b.${edge}`, String(v)), async j => { ok(j.bounds[edge] === v, `${edge} ${v}`, j.bounds); await loads(`the ${edge} edge`); });
    await path('the theatre through setBounds', () => { const no = M.campaign.setBounds({ ...C().bounds, lonMax: b0.lonMax + 0.5 }, false); if (no) throw new Error(no); },
        j => ok(j.bounds.lonMax === b0.lonMax + 0.5, 'the east edge', j.bounds));
    await path('where it opens: what the page looks at now', () => { tool('setup'); look(midLat, (b0.lonMin + b0.lonMax) / 2 + 1, 20); press('[data-act="useView"]'); }, j => {
        const v = M.Globe.view;
        ok(j.view && j.view.lat === Math.round(v.lat * 10) / 10 && j.view.lon === Math.round(cont(v.lon) * 10) / 10, 'its centre, on the theatre\'s run of longitude', j.view);
    });
    if (C().view) await path('where it opens: the whole theatre', () => { tool('setup'); press('[data-act="frameTheatre"]'); }, j => ok(!('view' in j), 'no "view": the game frames the theatre', j.view));
    else await t('Whole theatre is greyed when the campaign has no view', () => { tool('setup'); const tile = q1('.tile.off'); ok(tile && tile.textContent === 'Whole theatre', 'greyed, "It does already"', tile && tile.outerHTML); });

    // ---- Who plays each side ----
    for (const [i, s] of sides0.entries()) {
        const v = R.playable(s) ? 'ai' : 'player', no = R.playedRefused(C().sides[i], v);
        if (no) await refused(`${s.name} made ${v === 'ai' ? 'the AI\'s only' : 'played'}`, viaWindow(`side.${i}.played`, v), no);
        else await path(`${s.name} played by ${v === 'ai' ? 'the AI only' : 'the player'}`, viaWindow(`side.${i}.played`, v), async j => {
            ok(v === 'ai' ? j.sides[i].aiOnly === true : !('aiOnly' in j.sides[i]) && !('comingSoon' in j.sides[i]), 'the game\'s flag', j.sides[i]);
            await loads('who plays');
        });
    }
    await t('no side played: refused', () => {
        tool('setup');
        // (Each side the page lets go to the AI goes; the last played one is then refused, in the game's words.)
        for (const [i, s] of C().sides.entries()) if (R.playable(s) && !R.playedRefused(s, 'ai') && C().sides.filter(x => R.playable(x)).length > 1) setKey(`side.${i}.played`, 'ai');
        const last = C().sides.findIndex(s => R.playable(s)), want = 'One side at least is played: the game starts no campaign with none.';
        if (R.playedRefused(C().sides[last], 'ai') !== want) return skip('no side played', 'the last played side is kept by its war plan or Career starts first');
        const before = json();
        M.S.say('');
        setKey(`side.${last}.played`, 'ai');
        ok(json() === before && said() === want, `"${want}"`, said());
    });

    // ---- What the window refuses, in its words ----
    await refused('the name emptied', viaWindow('name', '  '), 'It needs a name.');
    await refused('a name with a ;', viaWindow('name', 'Test; name'), R.campaignNameRefused('Test; name'));
    await refused('no start', viaWindow('start', ''), 'Give it a start date.');
    await refused('a start in 1850', viaWindow('start', '1850-06-01T00:00'), 'The war starts in 1900 or later.');
    await refused('a side with no name', viaWindow('side.0.name', ' '), 'It needs a name.');
    await refused('a side named as the other', viaWindow('side.1.name', sides0[0].name.toUpperCase()), 'The two sides need different names.');
    await refused('starting points of -1', viaWindow('side.0.startingPoints', '-1'), 'That is a whole number, 0 or more.');
    await refused('starting points of 2.5', viaWindow('side.0.startingPoints', '2.5'), 'That is a whole number, 0 or more.');
    await refused('an edge that is no number', viaWindow('b.latMax', ''), 'Each edge is a number of degrees.');
    await refused('a north edge past the pole', viaWindow('b.latMax', '95'), 'The theatre can\'t reach past a pole.');
    await refused('a theatre 1 degree tall', viaWindow('b.latMin', String(b0.latMax - 1)), 'The theatre is at least 3 degrees each way.');
    await refused('a theatre that leaves bases outside', viaWindow('b.latMax', String(b0.latMin + 3.5)), /would fall outside the theatre: move (it|them) first\.|hex grid is centred at .*never moves/);

    // ---- The theatre drawn by the pointer ----
    await path('the east edge dragged a degree on the globe', () => {
        tool('setup'); press('[data-act="drawTheatre"]');
        ok(M.S.theatreDraw && M.S.theatreDraw.for === 'setup' && q1('[data-act="drawTheatre"]').textContent === 'DONE DRAWING', 'drawing: the button says DONE DRAWING');
        look(midLat, b0.lonMax, 20);
        theatreDrag([midLat, b0.lonMax], [midLat, b0.lonMax + 1]);
    }, async j => {
        ok(j.bounds.lonMax === b0.lonMax + 1 && j.bounds.lonMin === b0.lonMin && j.bounds.latMin === b0.latMin && j.bounds.latMax === b0.latMax, 'that edge only, on a whole half degree', j.bounds);
        ok(q1('.note') && q1('[data-key="b.lonMax"]').value === String(b0.lonMax + 1), 'the window\'s East field follows', q1('[data-key="b.lonMax"]').value);
        await loads('the theatre drawn');
    });
    await path('the south edge dragged a degree and a half south', () => {
        tool('setup'); press('[data-act="drawTheatre"]');
        const lon = (b0.lonMin + b0.lonMax) / 2;
        look(b0.latMin, lon, 20);
        theatreDrag([b0.latMin, lon], [b0.latMin - 1.5, lon]);
    }, async j => { ok(j.bounds.latMin === b0.latMin - 1.5 && j.bounds.latMax === b0.latMax, 'the south edge', j.bounds); await loads('the south edge drawn'); });
    await refused('a theatre dragged narrower than 3 degrees', () => {
        tool('setup'); press('[data-act="drawTheatre"]');
        lookAtTheatre(b0);
        theatreDrag([midLat, b0.lonMax], [midLat, b0.lonMin + 1]);
        ok(JSON.stringify(M.S.theatreDraw.box) === JSON.stringify(C().bounds), 'the box springs back', M.S.theatreDraw.box);
    }, 'The theatre is at least 3 degrees each way: drag a larger one.');
    await refused('a theatre dragged off the bases', () => {
        tool('setup'); press('[data-act="drawTheatre"]');
        lookAtTheatre(b0);
        theatreDrag([b0.latMax, (b0.lonMin + b0.lonMax) / 2], [b0.latMin + 3.5, (b0.lonMin + b0.lonMax) / 2]);
    }, /would fall outside the theatre: move (it|them) first\.|hex grid is centred at .*never moves/);
    await t('speed: the theatre\'s edge dragged', () => {
        tool('setup'); press('[data-act="drawTheatre"]');
        look(midLat, b0.lonMax, 20);
        const before = json(), move = timedTheatreDrag([midLat, b0.lonMax]);
        measure('theatreDragMs', move);
        ok(move <= REDRAW_MS, `an edge moved and its frame within ${REDRAW_MS} ms`, `${move.toFixed(1)} ms`);
        ok(json() === before && !M.S.theatreDraw, 'Esc: the drawing ends, nothing is taken');
    });

    // ---- Nations ----
    const nations = M.S.nations || [], given = C().landNations || {};
    const extra = nations.find(n => !C().sides.some(s => (s.nations || []).includes(n)) && n !== 'Unknown');
    if (!extra) skip('a nation added', 'every nation of the game\'s is a side\'s');
    else await path(`a nation added through its chip and search (${extra})`, () => {
        tool('setup'); press('[data-act="addNation"][data-arg="0"]');
        searchFor(body(), extra);
        // (A row matches by its words or by the other names it is searched by.)
        const low = extra.replace(/_/g, ' ').toLowerCase();
        ok([...body().querySelectorAll('[data-act="pickNation"]')].every(r => r.textContent.toLowerCase().includes(low) || M.kit.nationAliases(r.dataset.arg.split('|')[1]).toLowerCase().includes(low)), 'the search shows what matches');
        press(`[data-act="pickNation"][data-arg="0|${extra}"]`);
    }, async j => {
        ok(j.sides[0].nations[j.sides[0].nations.length - 1] === extra, 'the side has it, last', j.sides[0].nations);
        await loads('a nation added');
    });
    // (The search box takes the focus as the picker opens; a nation is found by its common names.)
    await t('the nation search: focused on opening, found by common names', () => {
        tool('setup'); press('[data-act="addNation"][data-arg="0"]');
        const box = q1('[data-setupsearch]');
        ok(box && F.document.activeElement === box, 'the search box has the focus', F.document.activeElement && F.document.activeElement.outerHTML.slice(0, 80));
        const findable = [['USSR', 'Soviet'], ['Soviet Union', 'Soviet'], ['USA', 'US'], ['United States', 'US'], ['East Germany', 'DDR'], ['United Kingdom', 'UK']]
            .filter(([, n]) => (M.S.nations || []).includes(n) && !(C().sides[0].nations || []).includes(n));
        if (!findable.length) return skip('a nation found by its common name', 'the side has every nation of the list');
        for (const [words, n] of findable) {
            searchFor(body(), words);
            ok(q1(`[data-act="pickNation"][data-arg="0|${n}"]`), `"${words}" finds ${n}`, [...body().querySelectorAll('[data-act="pickNation"]')].map(r => r.dataset.arg));
        }
    });
    if (Object.keys(given).length) await t('the country search: focused once the countries come', async () => {
        tool('setup'); press('[data-act="addCountry"][data-arg="0"]');
        await until(() => q1('[data-setupsearch]'), 10000, 'no search box for countries');
        await pause(30);
        ok(F.document.activeElement === q1('[data-setupsearch]'), 'the search box has the focus', F.document.activeElement && F.document.activeElement.outerHTML.slice(0, 80));
    });
    let freeNation = null;
    for (const [i, s] of C().sides.entries()) for (const n of s.nations || []) if (!freeNation && s.nations.length > 1 && !R.nationRemoveRefused(s, n)) freeNation = [i, n];
    if (!freeNation) skip('a nation taken out', 'the loader ties every nation to its side');
    else await path(`a nation taken out by its × (${freeNation[1]})`, () => { tool('setup'); press(`[data-act="unNation"][data-arg="${freeNation[0]}|${freeNation[1]}"]`); },
        async j => { ok(!j.sides[freeNation[0]].nations.includes(freeNation[1]), 'it left the side', j.sides[freeNation[0]].nations); await loads('a nation taken out'); });
    let tied = null;
    for (const [i, s] of C().sides.entries()) for (const n of s.nations || []) if (!tied && R.nationRemoveRefused(s, n)) tied = [i, n, R.nationRemoveRefused(s, n)];
    if (tied) await refused(`a nation the loader ties to its side taken out (${tied[1]})`, () => { tool('setup'); press(`[data-act="unNation"][data-arg="${tied[0]}|${tied[1]}"]`); }, tied[2]);
    else skip('a nation the loader ties', 'none');
    await refused('a nation the game hasn\'t', () => { tool('setup'); M.campaign.setup.click(null, { act: 'pickNation', arg: '0|Atlantis' }); }, 'Atlantis is none of the game\'s nations.');

    // ---- Countries on land ----
    if (!Object.keys(given).length) skip('countries', 'no country on land');
    else {
        await M.campaign.askCountries();
        const list = M.campaign.countries.list || [];
        ok(list.length > 100, 'the host lists the land map\'s countries', list.length);
        const free = list.find(c => !given[c] || given[c] === R.NEUTRAL), s0 = C().sides[0];
        if (free) await path(`a country given to ${s0.name} through its chip and search (${free})`, async () => {
            tool('setup'); press('[data-act="addCountry"][data-arg="0"]');
            await until(() => q1('[data-setupsearch]'), 10000, 'no search box for countries');
            searchFor(body(), free);
            press(`[data-act="pickCountry"][data-arg="0|${F.CSS.escape(free)}"]`);
        }, async j => {
            ok(j.landNations[free] === s0.id, 'it is the side\'s', j.landNations[free]);
            ok(said().endsWith('Saving makes the land map again.'), 'the page says the land map is made again on saving', said());
            await loads('a country given');
        });
        // (The country with least on it, so that the question, if any, is about what goes.)
        const l = land(), on = c => C().bases.filter(b => { const x = M.maps.cellAt(b.lat, cont(b.lon)); return x >= 0 && l.countries[l.country[x]] === c; }).length
            + M.L.nodes().filter(n => n.country === c).length + M.model.index().divisions.filter(d => d.at && (() => { const x = M.maps.cellAt(d.at[0], cont(d.at[1])); return x >= 0 && l.countries[l.country[x]] === c; })()).length;
        const going = Object.keys(given).filter(c => given[c] !== R.NEUTRAL && !R.countryRemoveRefused(c)).sort((a, b) => on(a) - on(b))[0];
        if (going) {
            const i = sideIndex(given[going]);
            await path(`a country made neutral by its × (${going})`, async () => {
                tool('setup'); press(`[data-act="unCountry"][data-arg="${i}|${F.CSS.escape(going)}"]`);
                await pause(40);
                if ($p('dialog').classList.contains('open')) await answer(null, 0);
                await pause(20);
            }, async j => {
                ok(!j.landNations[going] || j.landNations[going] === R.NEUTRAL, 'neutral: left out, or "neutral" when a station names it', j.landNations[going]);
                ok(!((j.landWar || {}).countries || {})[going], 'its own land war settings went with it');
                await loads('a country made neutral');
            });
        } else skip('a country made neutral', 'every country is needed by the land war');
        const needed = Object.keys(given).find(c => R.countryRemoveRefused(c));
        if (needed) await refused(`a country the land war needs made neutral (${needed})`, () => { tool('setup'); press(`[data-act="unCountry"][data-arg="${sideIndex(given[needed])}|${F.CSS.escape(needed)}"]`); }, R.countryRemoveRefused(needed));
        else skip('a country the land war needs', 'no pool or war end names a country');
        const theirs = Object.keys(given).find(c => given[c] === C().sides[1].id);
        if (theirs) await refused('a country of the other side', () => { tool('setup'); M.campaign.setup.click(null, { act: 'pickCountry', arg: `0|${theirs}` }); }, `${theirs} belongs to ${C().sides[1].name}: take it from them first.`);
        await refused('a country the land map hasn\'t', () => { tool('setup'); M.campaign.setup.click(null, { act: 'pickCountry', arg: '0|Atlantis' }); }, 'Atlantis is no country of the land map\'s.');
    }

    // ---- Markup in a name ----
    await t('markup in the campaign\'s and a side\'s names stays text', async () => {
        tool('setup'); setKey('name', MARKUP); setKey('side.0.name', MARKUP + ' side');
        ok(C().name === MARKUP && C().sides[0].name === MARKUP + ' side', 'both taken as they are');
        await pause(60);
        ok(F.__ran === undefined, 'markup in a name does not run');
        ok(!body().querySelector('img') && !$p('title').querySelector('img'), 'no element of it in the window or the title');
        ok($p('title').textContent === MARKUP && q1('[data-key="name"]').value === MARKUP && q1('[data-key="side.0.name"]').value === MARKUP + ' side', 'its text shown as it is', $p('title').textContent);
    });

    // ---- The land map made again on SAVE: when the theatre or a country changed, and only then (LandMap.CampaignInputsHash) ----
    await t('the land map is made again on saving when the theatre or a country changed, and only then', async () => {
        if (!Object.keys(given).length) return skip('the land map on saving', 'no country on land');
        const copy = await copyOf(sceneFrom, sceneShort + 'land');
        await openPage(copy);
        await M.campaign.askCountries();
        const saveNow = async what => { const a = await M.S.save(); ok(a && a.ok, `${what}: saved`, a && a.errors); return a || {}; };
        // (A copy's bake made by another version of the mod is made again by the first save: the rest is measured from it.)
        await saveNow('as copied');
        const landOf = async () => (await host('/api/land?folder=' + encodeURIComponent(copy))).json;
        let a = await saveNow('nothing changed');
        ok(a.baked && a.baked.land === false, 'nothing changed: the land map is not made again', a.baked);
        tool('setup'); setKey('name', 'Test land save'); setKey('side.0.startingPoints', '7'); press('[data-tick="fogOfWar"]');
        a = await saveNow('a name, points, fog of war');
        ok(a.baked && a.baked.land === false, 'a name, points and fog of war: not made again', a.baked);
        const list = M.campaign.countries.list || [], free = list.find(c => !(C().landNations || {})[c]);
        tool('setup'); press('[data-act="addCountry"][data-arg="0"]');
        await until(() => q1('[data-setupsearch]'), 10000, 'no search box for countries');
        searchFor(body(), free); press(`[data-act="pickCountry"][data-arg="0|${F.CSS.escape(free)}"]`);
        a = await saveNow(`${free} given to a side`);
        ok(a.baked && a.baked.land === true, `a country given (${free}): the land map made again`, a.baked);
        let l = await landOf();
        ok(l && !l.none && !l.stale, 'it matches the campaign now', l && { none: l.none, stale: l.stale });
        tool('setup'); setKey('b.lonMax', String(C().bounds.lonMax + 1));
        a = await saveNow('the east edge a degree further');
        ok(a.baked && a.baked.land === true, 'the theatre changed: the land map made again', a.baked);
        l = await landOf();
        ok(l && !l.stale && M.maps.land.stamp > 0 && !M.maps.land.none, 'the host\'s and the page\'s land map both the new one', l && l.stale);
        tool('setup'); setKey('side.1.name', 'Test other side');
        a = await saveNow('a side renamed');
        ok(a.baked && a.baked.land === false, 'a side renamed: not made again', a.baked);
        await openPage(sceneCopy);
    });
}

// ---- A new campaign on an empty map ----
const newBody = () => $p('newBody');
const nq = sel => newBody().querySelector(sel);
function nType(k, v) {
    const el = nq(`[data-nk="${k}"]`);
    if (!el) throw new Error(`No field ${k} in the new campaign's window.`);
    el.value = v;
    el.dispatchEvent(new F.Event('input', { bubbles: true }));
}
function nPress(sel) { const el = nq(sel); if (!el) throw new Error(`Nothing ${sel} in the new campaign's window.`); el.click(); }
async function nPick(what, i, v) {
    nPress(`[data-act="add${what}"][data-arg="${i}"]`);
    if (what === 'Country') await until(() => M.campaign.countries.list && nq('[data-setupsearch]'), 30000, 'the countries did not come');
    searchFor(newBody(), v);
    nPress(`[data-act="pick${what}"][data-arg="${i}|${F.CSS.escape(v)}"]`);
}
// What the window says it still needs: under the form, and as CREATE's tooltip, the button greyed.
function newRefuses(want, label) {
    const b = nq('[data-act="create"]'), text = nq('.refused').textContent;
    ok(text === want && b.disabled && b.title === want, `${label}: "${want}", CREATE greyed with it`, { said: text, disabled: b.disabled, title: b.title });
}
async function openNewWindow() {
    if (!$p('campaigns').classList.contains('open')) $p('who').click();
    const tile = $p('campaignsBody').querySelector('[data-act="newEmpty"]');
    if (!tile) throw new Error('No "New, on an empty map" in the Campaigns window.');
    tile.click();
    // (Work not saved is asked about first: a test leaves none, but a question is answered rather than waited out.)
    await pause(30);
    if (!M.S.newForm && $p('dialog').classList.contains('open')) { ok(false, 'the new campaign\'s window opens without a question: nothing is unsaved', $p('dialog').textContent); await answer(null, 0); }
    await until(() => $p('newWin').classList.contains('open') && M.S.newForm, 10000, 'the new campaign\'s window did not open');
}
// The page leaving for another campaign of its own accord (CREATE): the frame comes back with it, or the window's refusal is the failure.
async function pageMovesOn(act, what) {
    const old = F;
    let settled = false;
    testEnv.leaving = true;
    const ready = new Promise((done, failed) => { testEnv.frameReady = w => done(w); testEnv.frameFailed = t => failed(new Error(t)); });
    // (The page writes its campaign into its address as "?folder=…", which frame.html's <base href="/"> turns into the real page's
    // address; the page's own "location.search = …" would then leave the frame for the real page and the person's storage. The frame's
    // address is put back on frame.html first: the page goes where it means to go, inside the frame.)
    F.history.replaceState(null, '', '/tests/frame.html' + F.location.search);
    act();
    const stuck = until(() => settled || (old.M && old.M.S.newForm && old.M.S.newForm.error), 180000, `${what}: the page did not move on`)
        .then(() => { if (!settled) throw new Error(`${what}: ${old.M.S.newForm.error}`); });
    try { F = await Promise.race([ready, stuck]); } finally { settled = true; }
    testEnv.leaving = false;
    testEnv.frameFailed = t => testEnv.pageErrors.push(t);
    M = F.M;
    await until(() => M.model.C && M.S.landReady && !$p('loading') && M.R.allUnits().length > 0, 120000, `${what}: the campaign did not load whole`);
    await until(() => (M.S.check.answer || M.S.check.error) && !M.S.check.busy, 60000, `${what}: the first Check did not come`);
    baseline = json();
    baselineRegions = JSON.stringify(M.model.regions);
}
// A change made through the page on the campaign as it stands (the steps of one test build on each other): one undo step, undo gives
// back the exact campaign and sectors, redo the exact edit, and it stays done.
async function step(name, act, check, o = {}) {
    const before = both(), depth = M.model.depth();
    M.S.say('');
    await act();
    const after = both();
    ok(after !== before, `${name}: changes the campaign or its sectors`, said() ? `the page said: ${said()}` : undefined);
    if (check) await check(...JSON.parse(after));
    const steps = M.model.depth() - depth, want = o.steps || 1;
    ok(steps === want, `${name}: ${want} undo step${want > 1 ? 's' : ''}`, `${steps} steps`);
    while (M.model.depth() > depth) M.model.undo();
    sameText(both(), before, `${name}: undo gives back the exact campaign and sectors`);
    for (let i = 0; i < steps; i++) M.model.redo();
    sameText(both(), after, `${name}: redo gives back the exact edit`);
}
// Open sea inside the theatre: the middle of a square of side 2h all at sea, away from the bases, the areas drawn and the places given.
function seaSpot(h, away = []) {
    const b = C().bounds, isLand = M.maps.isLand;
    const fits = c => [[0, 0], [-1, -1], [-1, 1], [1, 1], [1, -1], [0, 1], [1, 0], [0, -1], [-1, 0]].every(([u, v]) => { const p = [c[0] + u * h, c[1] + v * h]; return M.R.insideBounds(p[0], p[1]) && !isLand(p[0], p[1]) && !inAnArea(p[0], p[1]); })
        && !C().bases.some(x => km([x.lat, x.lon], c) < 60) && !away.some(p => km(p, c) < 3 * h * 111);
    for (let lat = b.latMin + h + 0.25; lat < b.latMax - h; lat += 0.25)
        for (let lon = b.lonMin + h + 0.25; lon < b.lonMax - h; lon += 0.25) if (fits([lat, lon])) return [lat, lon];
    return null;
}

async function newTests() {
    const small = scene === 'Hold the Gap';
    // (One new campaign a scene: a small one where the North Sea meets the Skagerrak, and one across the date line, Chukotka against Alaska.
    // A country's nation, as the host gives it: MakeDraft's names.)
    const plan = small
        ? { tag: 'small', box: { latMin: 57, latMax: 61, lonMin: 5, lonMax: 13 }, ppd: 30,
            sides: [{ name: 'Test North', nations: ['Norway'], countries: ['Norway'] }, { name: 'Test East', nations: ['Sweden'], countries: ['Sweden'] }], templates: ['Norway', 'Sweden'] }
        : { tag: 'dateline', box: { latMin: 58, latMax: 66, lonMin: 172, lonMax: 196 }, ppd: 14,
            sides: [{ name: 'Test Alaska', nations: ['US'], countries: ['United States'] }, { name: 'Test Chukotka', nations: ['Soviet'], countries: ['USSR'] }], templates: ['US', 'Soviet'] };
    const name = `Test new ${runId} ${plan.tag}`, folder = M.R.slug(name), box = plan.box;
    const corner = (lat, lon) => [lat, lon], mid = [(box.latMin + box.latMax) / 2, (box.lonMin + box.lonMax) / 2];

    // ---- (The start screen: the page opened with no campaign named, as the Campaign menu's PLAY opens it) ----
    if (small) await t('the start screen: the campaign list, NEW first, nothing open; NEW works from it', async () => {
        await openStartScreen();
        try {
            ok(!M.model.C && $p('campaigns').classList.contains('open'), 'no campaign open, the campaign list shown');
            const first = $p('campaignsBody').querySelector('.tile');
            ok(first && first.dataset.act === 'newEmpty', 'NEW first', first && first.outerHTML.slice(0, 120));
            ok(![...$p('campaignsBody').querySelectorAll('h4')].some(h => h.textContent === 'This campaign'), 'no "This campaign" with none open');
            ok($p('campaignsBody').querySelector(`[data-open="${HOLD_THE_GAP}"]`), 'the mod\'s campaigns listed');
            ok($p('title').textContent === 'No campaign open' && $p('save').disabled && $p('save').title === 'No campaign is open', 'the strip: nothing open, SAVE greyed', [$p('title').textContent, $p('save').title]);
            // (The tools that need a campaign greyed, saying why; a click on one opens nothing.)
            const railButtons = [...$p('rail').querySelectorAll('button')];
            ok(railButtons.length > 10 && railButtons.every(b => b.classList.contains('off')) && ['notesButton', 'layersButton', 'checkStat'].every(id => $p(id).classList.contains('off') && $p(id).title === 'Open or make a campaign first'),
                'the rail\'s tools, NOTES, LAYERS and CHECK greyed: "Open or make a campaign first"', ['notesButton', 'layersButton', 'checkStat'].map(id => $p(id).title));
            const setupButton = $p('rail').querySelector('[data-tool="setup"]'), sb = setupButton.getBoundingClientRect();
            mouse(setupButton, 'mousemove', sb.left + 5, sb.top + 5, 0);
            ok($p('tip').textContent.includes('Open or make a campaign first'), 'its tip says why', $p('tip').textContent);
            setupButton.click(); $p('layersButton').click();
            ok(!M.S.tool && !$p('panel').classList.contains('open') && !$p('layersButton').classList.contains('on'), 'a click opens nothing');
            ok(!/Reading the campaign/.test(F.document.body.textContent), 'no "Reading the campaign…" on the start screen');
            M.draw.paint();
            // NEW from the start screen: "Tables from" the nearest start until chosen.
            await openNewWindow();
            const sel = nq('[data-nk="tablesFrom"]'), shipped = M.S.campaigns.filter(c => !c.mine && c.loads !== false);
            ok(sel && [...sel.options].map(o => o.textContent).join('|') === shipped.map(c => String(c.name || c.folder).replace(/^DCM /, '')).concat(['None, empty']).join('|'),
                'Tables from: the mod\'s campaigns by name, then None', sel && [...sel.options].map(o => o.textContent));
            ok(sel.value === PACIFIC, 'the one nearest 1985-06-01: East Asia 1985', sel.value);
            const note = () => [...newBody().querySelectorAll('.note.sub')].map(n => n.innerHTML);
            ok(note().includes('Its shop, ranks and prices for your nations as of 1985, copied;<br>set shipyards in Tables once you have bases.'), 'the grey line under it, of its year, two lines', note());
            nType('start', '1972-07-10T00:00');
            ok(nq('[data-nk="tablesFrom"]').value === HOLD_THE_GAP, 'a start in July 1972: Hold the Gap, the nearest', nq('[data-nk="tablesFrom"]').value);
            ok(note().includes('Its shop, ranks and prices for your nations as of 1972, copied;<br>set shipyards in Tables once you have bases.'), 'the grey line follows: 1972', note());
            nType('tablesFrom', '');
            ok(note().includes('Nothing copied: the shop, ranks and prices<br>start empty in Tables.'), 'None: nothing copied', note());
            nType('tablesFrom', 'pacific_1985_red_tide');
            nType('start', '1972-07-12T00:00');
            ok(M.S.newForm.tablesFrom === 'pacific_1985_red_tide', 'chosen by hand: it stays when the start changes', M.S.newForm.tablesFrom);
            // (In this window too: the search box has the focus; "USSR" finds Soviet.)
            nPress('[data-act="addNation"][data-arg="0"]');
            ok(F.document.activeElement === nq('[data-setupsearch]'), 'the nation search has the focus', F.document.activeElement && F.document.activeElement.outerHTML.slice(0, 80));
            searchFor(newBody(), 'USSR');
            ok(nq('[data-act="pickNation"][data-arg="0|Soviet"]'), '"USSR" finds Soviet');
            searchFor(newBody(), 'United States');
            ok(nq('[data-act="pickNation"][data-arg="0|US"]'), '"United States" finds US');
            // The theatre drawn on the globe with nothing open.
            nPress('[data-act="draw"]');
            look(59, 9, 30);
            theatreDrag([57, 5], [61, 13]);
            ok(JSON.stringify(M.S.newForm.box) === JSON.stringify({ latMin: 57, latMax: 61, lonMin: 5, lonMax: 13 }), 'a theatre dragged out with no campaign open', M.S.newForm.box);
            // (After DONE the box stays on the globe: its outline's colour on the overlay at the middle of its north edge.)
            nPress('[data-act="doneDrawing"]');
            look(59, 9, 30);
            const edge = screenOf(61, 9), over = $p('over'), k = over.width / over.getBoundingClientRect().width, ob = over.getBoundingClientRect();
            const px = over.getContext('2d').getImageData(Math.round((edge[0] - ob.left) * k) - 3, Math.round((edge[1] - ob.top) * k) - 3, 7, 7).data;
            let lit = false;
            for (let i = 0; i < px.length; i += 4) if (px[i] > 180 && px[i + 1] > 120 && px[i + 2] < 110 && px[i + 3] > 100) lit = true;
            ok(!M.S.theatreDraw && M.S.newForm.box && lit, 'DONE: the drawn theatre still shown on the globe', { drawing: !!M.S.theatreDraw });
            key('Escape');
            ok(!M.S.newForm, 'Esc: the window closes');
            await openNewWindow();
            nPress('[data-act="draw"]');
            key('Escape');
            ok(M.S.newForm && !M.S.newForm.drawing, 'Esc: the drawing ends');
            key('Escape');
            ok(!M.S.newForm && !$p('newWin').classList.contains('open') && $p('campaigns').classList.contains('open'), 'Esc again: the window closes, the campaign list again');
        } finally {
            await openPage(sceneCopy);
        }
    });

    // ---- The window's refusals, in the order a person fills it ----
    await t('the new campaign\'s window: what it still needs, in its words', async () => {
        await openNewWindow();
        newRefuses('It needs a name.', 'nothing typed');
        nType('name', 'Test; new'); newRefuses(M.R.campaignNameRefused('Test; new'), 'a name with a ;');
        nType('name', '***'); newRefuses('The name needs a letter or a digit for its folder.', 'a name of no letters');
        nType('name', 'My campaigns'); newRefuses('The folder can\'t have "campaigns" in it: the game would lose its maps.', 'a folder with "campaigns"');
        nType('name', 'x'.repeat(41)); newRefuses('The folder is longer than 40 letters: make the name shorter.', 'a name of 41 letters');
        nType('name', 'Atlantic 1972 Hold the Gap'); newRefuses('A campaign already has the folder atlantic_1972_hold_the_gap: choose another name.', 'a folder taken');
        nType('name', name);
        ok(nq('.field .value').textContent === folder, 'the folder it makes is shown', nq('.field .value').textContent);
        nType('start', ''); newRefuses('Give it a start date.', 'no start');
        nType('start', '1850-06-01T00:00'); newRefuses('The war starts in 1900 or later.', 'a start in 1850');
        nType('start', '1985-06-01T06:00'); newRefuses('Name both sides.', 'no side named');
        nType('side.0', 'Test side'); nType('side.1', 'TEST SIDE'); newRefuses('The two sides need different names.', 'two sides of one name');
        nType('side.1', 'Test other'); newRefuses('Test side needs a nation: the game\'s flags for its ships, aircraft and bases.', 'a side with no nation');
        await nPick('Nation', 0, plan.sides[0].nations[0]);
        ok(nq('.chips .chip') && nq('.chips .chip').textContent.includes(plan.sides[0].nations[0]), 'the nation\'s chip');
        newRefuses('Test other needs a nation: the game\'s flags for its ships, aircraft and bases.', 'the other side with no nation');
        await nPick('Nation', 1, plan.sides[1].nations[0]);
        newRefuses('Draw the theatre on the globe.', 'no theatre');
        // (A country is one side's: given to the other, the first gives it up.)
        await nPick('Country', 0, plan.sides[0].countries[0]);
        await nPick('Country', 1, plan.sides[0].countries[0]);
        ok(!M.S.newForm.sides[0].countries.length && M.S.newForm.sides[1].countries.join() === plan.sides[0].countries[0], 'a country given to the other side leaves the first', M.S.newForm.sides.map(s => s.countries));
        nPress(`[data-act="unCountry"][data-arg="1|${F.CSS.escape(plan.sides[0].countries[0])}"]`);
        ok(!M.S.newForm.sides[1].countries.length, 'its × takes it out');
        nPress(`[data-act="unNation"][data-arg="1|${plan.sides[1].nations[0]}"]`);
        newRefuses('Test other needs a nation: the game\'s flags for its ships, aircraft and bases.', 'a nation taken out by its ×');
        await nPick('Nation', 1, plan.sides[1].nations[0]);
        for (const [arg, want] of [['1', [false, true]], ['both', [true, true]], ['0', [true, false]]]) {
            nPress(`[data-act="played"][data-arg="${arg}"]`);
            ok(JSON.stringify(M.S.newForm.played) === JSON.stringify(want) && nq(`[data-act="played"][data-arg="${arg}"]`).classList.contains('on'), `played by: ${arg}`, M.S.newForm.played);
        }
        // (Neither side played can't be chosen here: one of the three tiles is always on. The host's refusal of it is tested below.)
        nType('side.0', MARKUP);
        await markupInert(newBody(), 'the new campaign\'s window');
        nType('side.0', 'Test side');
        // The theatre: drawn on the globe, the window stepped aside; a box under 3 degrees springs back.
        nPress('[data-act="draw"]');
        ok($p('newWin').classList.contains('aside') && M.S.theatreDraw && M.S.theatreDraw.for === 'new', 'drawing: the window steps aside');
        ok(nq('[data-act="doneDrawing"]').disabled, 'DONE greyed until there is a theatre');
        look(mid[0], mid[1], 40);
        M.S.say('');
        theatreDrag([mid[0] - 0.5, mid[1] - 0.5], [mid[0] + 0.5, mid[1] + 0.5]);
        ok(said() === 'The theatre is at least 3 degrees each way: drag a larger one.' && !M.S.newForm.box && M.S.theatreDraw.box === null, 'a box of 1 degree: refused, nothing kept', { said: said(), box: M.S.theatreDraw.box });
        const move = timedTheatreDrag([mid[0] - 1, mid[1] - 1]);
        measure('newTheatreDragMs', move);
        ok(move <= REDRAW_MS, `a new theatre dragged out, each move and its frame within ${REDRAW_MS} ms`, `${move.toFixed(1)} ms`);
        ok(!M.S.newForm.drawing && !M.S.newForm.box && !M.S.theatreDraw, 'Esc: the drawing ends, nothing kept');
        newRefuses('Draw the theatre on the globe.', 'still no theatre');
    });

    // ---- The host's own refusals (POST /api/new), each leaving nothing ----
    if (small) await t('the host refuses, in plain words, and makes nothing', async () => {
        const bad = `test_bad_${runId}`, base = () => ({ folder: bad, name: 'Test bad', start: '1985-06-01T00:00:00Z', bounds: { latMin: 57, latMax: 61, lonMin: 5, lonMax: 13 },
            sides: [{ name: 'A', nations: ['US'], countries: ['Norway'] }, { name: 'B', nations: ['Soviet'], countries: [] }] });
        const cases = [
            ['no name', r => { r.name = ' '; }, 400, 'the new campaign needs a name.'],
            ['a name with a ;', r => { r.name = 'A; B'; }, 400, 'the name "A; B" can\'t have ; # // [ or ] (the game\'s files would read it wrong).'],
            ['no start', r => { r.start = 'soon'; }, 400, '"soon" is no start date and time (2026-05-04T06:00:00Z).'],
            ['a start in 1850', r => { r.start = '1850-01-01T00:00:00Z'; }, 400, 'the war can\'t start before 1900 (1850-01-01).'],
            ['no bounds', r => { delete r.bounds; }, 400, 'the new campaign needs its theatre ("bounds": latMin, latMax, lonMin, lonMax).'],
            ['past the pole', r => { r.bounds.latMax = 95; }, 400, 'the theatre can\'t reach past the poles (latitudes from 90 S to 90 N).'],
            ['a west edge past 180', r => { r.bounds.lonMin = 190; r.bounds.lonMax = 200; }, 400, 'the theatre\'s west edge must lie between 180 W and 180 E (its east edge may pass 180), and it can\'t be wider than the world.'],
            ['wider than the world', r => { r.bounds.lonMin = -180; r.bounds.lonMax = 181; }, 400, 'the theatre\'s west edge must lie between 180 W and 180 E (its east edge may pass 180), and it can\'t be wider than the world.'],
            ['2 degrees tall', r => { r.bounds.latMax = 59; }, 400, 'the theatre must be at least 3 degrees from south to north and from west to east.'],
            ['one side', r => { r.sides.pop(); }, 400, 'the new campaign needs two sides.'],
            ['a side with no name', r => { r.sides[1].name = ''; }, 400, 'each side needs a name.'],
            ['two sides of one name', r => { r.sides[1].name = 'a'; }, 400, 'the two sides can\'t both be called "A".'],
            ['a side with no nation', r => { r.sides[1].nations = []; }, 400, '"B" needs a nation (a game nation such as US, Japan, Soviet).'],
            ['a nation the game hasn\'t', r => { r.sides[1].nations = ['Atlantis']; }, 400, '"B" has the nation "Atlantis", which this game doesn\'t have.'],
            ['a country the bake doesn\'t know', r => { r.sides[0].countries = ['Atlantis']; }, 400, '"A" has the country "Atlantis", which is no country the editor knows (it takes the Natural Earth country names).'],
            ['a country of both sides', r => { r.sides[1].countries = ['Norway']; }, 400, '"Norway" can\'t be the land of both sides.'],
            ['neither side played', r => { r.sides[0].played = false; r.sides[1].played = false; }, 400, 'one side at least must be the player\'s (neither is played).'],
            ['a folder with "campaigns"', r => { r.folder = 'test_campaigns'; }, 400, '"test_campaigns" can\'t be a campaign folder: the game misreads a folder name with "campaigns" in it.'],
            ['a folder taken', r => { r.folder = sceneCopy; }, 409, `there is already a campaign "${sceneCopy}": choose another folder name.`],
        ];
        for (const [label, change, status, words] of cases) {
            const r = base();
            change(r);
            const a = await host('/api/new', r);
            ok(a.status === status && a.json && a.json.error === words, `${label}: ${status}, "${words}"`, `${a.status} ${a.text.slice(0, 300)}`);
        }
        const list = (await host('/api/campaigns')).json || [];
        ok(!list.some(c => c.folder === bad || c.folder === 'test_campaigns'), 'nothing was made', list.map(c => c.folder));
    });

    // ---- One made through the window ----
    let made = false;
    await t(`a new campaign made through the window (${plan.tag}${small ? '' : ', across the date line'})`, async () => {
        await openNewWindow();
        nType('name', name);
        nType('start', '1985-06-01T06:00');
        // ("Tables from": the small one with none, the one across the date line with the campaign nearest its start, East Asia 1985.)
        ok(M.S.newForm.tablesFrom === PACIFIC && nq('[data-nk="tablesFrom"]').value === PACIFIC, 'Tables from: the mod\'s campaign nearest its start', M.S.newForm.tablesFrom);
        if (small) nType('tablesFrom', '');
        for (const [i, s] of plan.sides.entries()) {
            nType(`side.${i}`, s.name);
            for (const n of s.nations) await nPick('Nation', i, n);
            for (const c of s.countries) await nPick('Country', i, c);
        }
        nPress('[data-act="played"][data-arg="0"]');
        nPress('[data-act="draw"]');
        look(mid[0], mid[1], plan.ppd);
        theatreDrag(corner(box.latMin, box.lonMin), corner(box.latMax, box.lonMax));
        ok(JSON.stringify(M.S.newForm.box) === JSON.stringify(box), 'the box dragged out, on whole half degrees, its west edge between 180 W and 180 E', M.S.newForm.box);
        nPress('[data-act="doneDrawing"]');
        ok(!$p('newWin').classList.contains('aside') && nq('.refused').textContent === '' && !nq('[data-act="create"]').disabled, 'nothing more needed: CREATE');
        const edges = nq('.field .value') && [...newBody().querySelectorAll('.field')].find(f => f.querySelector('label').textContent === 'Edges');
        ok(edges && edges.querySelector('.value').textContent === (small ? '61°N to 57°N · 5°E to 13°E' : '66°N to 58°N · 172°E to 164°W'), 'its edges as the game counts them', edges && edges.textContent);
        await pageMovesOn(() => nPress('[data-act="create"]'), 'CREATE');
        made = true;
        R.folders.push(folder);
        ok(M.model.folder === folder && M.model.mine, 'the page opens the new campaign, one of the player\'s', [M.model.folder, M.model.mine]);
        // (What the window said it would make: the game's own words for what it still needs, on the Check window.)
        ok(M.S.tool === 'check', 'on the Check window', M.S.tool);
        const a = M.S.check.answer || { errors: [{ text: M.S.check.error }], warnings: [] };
        // (The played side's tables: with none copied, no shop, ranks or shipyard; with East Asia's, no shipyard only (its yards
        // name East Asia's bases, which aren't here).)
        const played = plan.sides[0].name;
        const want = ['No bases yet: neither side earns points, and no side can win by taking bases.',
            ...plan.sides.map(s => `"${s.name}" has no forces: no ships, aircraft or troops of its own at the start.`),
            `"${played}" has no shipyard in Tables › Shipyards: by default the ships it buys join the fleet at its first depot of their nation, else at its first depot (the player may pick another when ordering); with no depot at all, nothing can be requisitioned.`,
            ...(small ? [`"${played}" can buy nothing: Tables › What can be bought has no row for it, so its Shipyard has nothing to order.`,
                `"${played}" has no ranks in Tables › Ranks: the game gives it the one rank "Commander", so only tier 0 of What can be bought ever opens.`] : [])];
        ok(a.ok && !(a.errors || []).length, 'the game loads it', a.errors);
        ok(JSON.stringify((a.warnings || []).map(w => w.text).sort()) === JSON.stringify(want.slice().sort()), 'the game says: no bases yet, no forces for either side, and what the played side\'s tables lack; nothing else', (a.warnings || []).map(w => w.text));
        measure(`new ${plan.tag}: check`, (a.warnings || []).map(w => w.text));
        tool('check');
        const text = body().textContent;
        ok(want.every(w => text.includes(w)) && text.includes('The game would load it, with warnings.') && text.includes(`0 errors · ${want.length} warnings`), 'the Check window shows them, in the game\'s words', text.slice(0, 600));
        ok(text.includes('The editor sees · 0'), 'the editor sees nothing more', findings());
        // The file: what the game reads, as the flat editor's box made it (MakeDraft), with no colours and no view.
        const j = JSON.parse(await fileText(folder)), r2 = v => Math.round(v * 100) / 100;
        ok(j.id === 'mine.' + folder && j.name === name && j.start === '1985-06-01T06:00:00Z', 'its id, name and start', [j.id, j.name, j.start]);
        ok(JSON.stringify(j.bounds) === JSON.stringify(box), 'its bounds as drawn (a longitude past 180 past the date line)', j.bounds);
        ok(j.sides.map(s => s.id).join() === 'blue,red' && j.sides.every((s, i) => s.name === plan.sides[i].name && s.nations.join() === plan.sides[i].nations.join()) && !j.sides.some(s => 'color' in s),
            'sides blue and red, their names and nations, no colour', j.sides);
        ok(!('aiOnly' in j.sides[0]) && j.sides[1].aiOnly === true, 'the side not played is the AI\'s only', j.sides);
        ok(!('view' in j), 'no "view": the globe frames the whole theatre');
        const shop = j.catalogue || [];
        if (small) ok(!shop.length && !Object.keys(j.ranks || {}).length, 'Tables from none: no shop, no ranks', { catalogue: shop.length, ranks: j.ranks });
        else ok(shop.some(e => e.side === 'blue') && shop.every(e => e.side === 'blue' ? e.nation === 'US' : e.nation === 'Soviet') && (j.ranks.blue || []).length > 0 && !Object.keys(j.yards || {}).length,
            'Tables from East Asia 1985: its shop for the US and the Soviets, its ranks, no yards', { catalogue: shop.length, nations: [...new Set(shop.map(e => `${e.side} ${e.nation}`))], ranks: Object.keys(j.ranks || {}), yards: j.yards });
        ok(JSON.stringify(j.landGridOrigin) === JSON.stringify([r2((box.latMin + box.latMax) / 2), r2((box.lonMin + box.lonMax) / 2)]), 'the hex grid centred in the middle of the bounds', j.landGridOrigin);
        ok(plan.sides.every((s, i) => s.countries.every(c => j.landNations[c] === j.sides[i].id)) && Object.keys(j.landNations).length === plan.sides.reduce((n, s) => n + s.countries.length, 0), 'each country its side\'s', j.landNations);
        ok(JSON.stringify(j.divisionTemplates.map(x => `${x.nation} ${x.type}`)) === JSON.stringify(plan.templates.flatMap(n => M.vocab.divisionStarters.map(k => `${n} ${k.type}`))), 'five starting templates for each country\'s nation', j.divisionTemplates.map(x => `${x.nation} ${x.type}`));
        ok(j.bases.length === 0 && j.forces.length === 0 && j.landWar.pocketKm === 50 && j.landWar.garrison === 3 && j.landWar.rail.nodes.length === 0 && j.landWar.rail.links.length === 0
            && !('fleets' in j) && !('patrols' in j) && !('invasions' in j) && !('divisions' in j.landWar) && !('seaRegions' in j), 'no bases, forces, rail, land units, fleets, routes or landings', Object.keys(j));
        const l = (await host('/api/land?folder=' + encodeURIComponent(folder))).json;
        ok(l && !l.none && !l.stale && l.cells.ids.length > 0, 'its land map made, and current', l && { none: l.none, stale: l.stale });
        const owners = new Set(l.cells.owner);
        ok(owners.has('blue') && owners.has('red'), 'both sides hold land', [...owners]);
        if (!small) {
            const lons = l.cells.centres.filter((_, k) => k % 2 === 1);
            ok(lons.some(x => x > 180) && lons.some(x => x < 180) && lons.every(x => x >= box.lonMin - 1 && x <= box.lonMax + 1), 'its hexes on both sides of the date line, longitudes running on past 180', [Math.min(...lons), Math.max(...lons)]);
        }
    });
    if (!made) return;

    // ---- The first of everything, through the page, on a campaign that has none ----
    await t(`${plan.tag}: the first base, force, land unit, station, sector, fleet, route and landing, saved and reloaded`, async () => {
        const S = live('S'), sides = C().sides, [blue, red] = sides, blueNo = M.model.sideNo(blue.id), redNo = M.model.sideNo(red.id);
        const seaA = seaSpot(0.3);
        if (!seaA) throw new Error('No open sea in the theatre.');
        await step('the first base: a port clicked at sea', () => { tool('bases'); press('[data-place="Port"]'); clickMap(seaA[0], seaA[1], plan.ppd * 2); }, j => {
            const b = j.bases[0];
            ok(j.bases.length === 1 && b.kind === 'Port' && b.id === 'new_port' && b.side === blue.id && blue.nations.includes(b.nation) && Math.abs(b.lat - seaA[0]) < 0.05, 'a port of the first side, where clicked', b);
        });
        const redHex = plainHex(null, redNo);
        if (redHex < 0) throw new Error('No hex of the other side\'s.');
        await step('a port on the other side\'s land', () => { tool('bases'); press('[data-place="Port"]'); const h = hexAt(redHex); clickMap(h[0], h[1], plan.ppd * 2); },
            j => ok(j.bases.length === 2 && j.bases[1].side === red.id && red.nations.includes(j.bases[1].nation), 'the land\'s side, a nation of it', j.bases[1]));
        await step('the first force: New force here', () => { select('base', M.model.base('new_port')); press('[data-newforce]'); },
            j => ok(j.forces.length === 1 && j.forces[0].base === 'new_port' && j.forces[0].side === blue.id && j.forces[0].type === 'Surface', 'a group of ships at that port', j.forces[0]));
        const force = C().forces[0], ship = M.R.allUnits().find(u => u.kind === 'ship' && M.R.inService(u));
        await step(`a ship for it from the game's list (${ship.name})`, () => {
            select('force', force); typeKey('unitQuery', ship.name);
            const row = body().querySelector(`#unitResults [data-addunit="${F.CSS.escape(ship.id)}"]`);
            if (!row) throw new Error(`the picker did not find ${ship.name}`);
            row.click();
        }, j => ok(j.forces[0].units.length === 1, 'one class', j.forces[0].units));
        await step('it starts at sea', () => { select('force', force); setKey('starts', 'sea'); }, j => ok(j.forces[0].at, 'at sea', j.forces[0].at));
        const blueHex = plainHex(null, blueNo);
        if (blueHex < 0) throw new Error('No hex of the first side\'s.');
        await step('the first land unit: clicked on the land', () => { tool('land'); press('[data-act="newDivision"]'); const h = hexAt(blueHex); clickMap(h[0], h[1], 40); }, j => {
            const d = (j.landWar.divisions || [])[0];
            ok(j.landWar.divisions && j.landWar.divisions.length === 1 && d.side === blue.id && JSON.stringify(d.at) === JSON.stringify(M.L.written(blueHex)), 'on the hex\'s centre, of the land\'s side', d);
            ok(d && j.divisionTemplates.some(x => x.nation === d.nation && x.type === d.type), 'a template the campaign has (the country\'s nation)', d);
        });
        const stationHex = plainHex(null, blueNo, new Set([blueHex]));
        await step('the first station: clicked on the land', () => { tool('rail'); press('[data-act="station"]'); const h = hexAt(stationHex); clickMap(h[0], h[1], 40); }, j => {
            const n = j.landWar.rail.nodes[0];
            ok(j.landWar.rail.nodes.length === 1 && n.name === 'New station' && n.country === plan.sides[0].countries[0], 'a station, of the hex\'s country', n);
        });
        const seaB = seaSpot(0.3, [seaA]) || seaA, area = square(seaB, 0.3);
        await step('the first sector: drawn on the globe, its name asked', () => sketchByPointer('drawSector', area, 'Test sea', plan.ppd * 2), (j, r) => {
            ok(r && r.regions.length === 1 && r.regions[0].id === 'test_sea' && r.regions[0].areas[0].length === 4 && r.regions[0].areas[0].every((p, i) => at(p, area[i], CLICK_DEG)), 'the campaign\'s first sea regions, the area where clicked', r);
        });
        await step('the first fleet: through its form', () => {
            tool('sectors'); S.sideTab = 0; S.openPanel(); press('[data-act="newFleet"]'); setKey('form.name', 'First fleet'); press('[data-act="makeFleet"]');
        }, j => ok(j.fleets && j.fleets.length === 1 && j.fleets[0].id === 'first_fleet' && j.fleets[0].side === blue.id && j.fleets[0].base === 'new_port', 'the fleet, at the side\'s port', j.fleets));
        await step('the sector given to it', () => {
            tool('sectors'); S.sideTab = 0; S.select('fleet', C().fleets[0], false); S.openPanel(); press('[data-act="addSector"]'); setKey('fleet.addSector', 'test_sea');
        }, j => ok(j.fleets[0].regions.join() === 'test_sea', 'its sector', j.fleets[0].regions));
        const pts = area.slice(0, 3).map(p => [p[0] + (seaB[0] - p[0]) * 0.4, p[1] + (seaB[1] - p[1]) * 0.4]);
        await step('the first patrol route: its group chosen, its points clicked, Enter', () => {
            tool('patrols'); press('[data-act="newRoute"]'); setKey('route.force', force.name);
            for (const p of pts) clickMap(p[0], p[1], plan.ppd * 2);
            key('Enter');
        }, j => ok(j.patrols && j.patrols.length === 1 && j.patrols[0].force === force.name && j.patrols[0].points.length === 3 && j.patrols[0].points.every((p, i) => at(p, pts[i], CLICK_DEG)), 'the route', j.patrols));
        const target = M.model.base('new_port_2');
        await step('the first landing: its group, the enemy port clicked', () => {
            tool('opening'); press('[data-act="newLanding"]'); setKey('lf.side', blue.id); setKey('lf.landing', force.name);
            clickMap(target.lat, target.lon, 40);
            press('[data-act="makeLanding"]');
        }, j => ok(j.invasions && j.invasions.length === 1 && j.invasions[0].landing === force.name && j.invasions[0].target === 'new_port_2', 'the landing', j.invasions));
        // SAVE, reload: the very campaign and sectors; the host's own check of the file at the end.
        const a = await M.S.save();
        ok(a && a.ok && !a.errors.length, 'saved: the game takes it', a && a.errors);
        measure(`new ${plan.tag}: saved`, { warnings: a && (a.warnings || []).map(w => w.text), baked: a && a.baked });
        const savedC = json(), savedR = regionsNow();
        ok(C().seaRegions === `sea_regions_${folder}.json`, 'its own sea regions file', C().seaRegions);
        await openPage(folder);
        sameText(json(), savedC, 'reloaded: the very campaign');
        sameText(regionsNow(), savedR, 'reloaded: the very sectors');
        ok(!M.maps.sea.none && M.maps.sea.sectors.length === 1, 'its sectors filled by the game', M.maps.sea.sectors);
        const c = await host('/api/check?folder=' + encodeURIComponent(folder), await fileText(folder));
        ok(c.status === 200 && c.json.ok && !c.json.errors.length, 'the host\'s check of the file: the game loads it', c.json && c.json.errors);
        measure(`new ${plan.tag}: host check`, c.json && c.json.warnings.map(w => w.text));
    });
    await t('back to the scene\'s campaign', () => openPage(sceneCopy));
}

// ==== Campaign editor 1.1, P1: the editor made right against the merged campaign format ====
async function p1Tests() {
    const R = live('R'), S = live('S');
    const dialogOpen = () => $p('dialog').classList.contains('open');
    const reply = async n => { await until(dialogOpen, 5000, 'no question'); $p('dialogBody').querySelector(`[data-answer="${n}"]`).click(); await until(() => !dialogOpen(), 5000, 'the question stayed open'); };

    // (10) A strait's land link: a tick, the game's meaning beside it.
    // (What the objects held before: the page's edits change the very objects, which these name.)
    const s0 = (C().straits || [])[0], linked = !!(s0 && s0.landLink);
    if (s0) await pathOf(`${s0.name}: the land linked across, or cut`, () => { tool('sectors'); S.select('strait', C().straits[0], false); S.openPanel(); press('[data-tick="landLink"]'); },
        j => { ok(!!j.straits[0].landLink === !linked, 'the tick turns "landLink"', j.straits[0]); ok(/land map is made again on saving/.test(body().textContent), 'and says the land map is made again'); });
    else skip('a strait\'s land link', 'no strait');

    // (14) A sector deleted leaves no id in the enemy's crossings ("ai" "crossTo").
    const sector = R.regionList()[0];
    if (sector) await t('a sector deleted goes from the enemy\'s crossings too', async () => {
        if (!C().ai) M.model.set(C(), 'ai', {}, 'test');
        M.model.edit(C().ai, 'test', o => { o.crossTo = [sector.id, 'test_other_sea']; });
        tool('sectors'); S.select('sector', sector, false); S.openPanel(); press('[data-act="deleteSector"]');
        if (R.fleetsHolding(sector.id).length) await reply(0); else await tick();
        ok(JSON.stringify(C().ai.crossTo) === '["test_other_sea"]', 'only the other sector is left', C().ai.crossTo);
        M.model.undo();
        ok(C().ai.crossTo.includes(sector.id), 'undo puts it back');
    });

    // (15) A country with an old reinforcement pool goes neutral: the pool with it, no refusal.
    const given = C().landNations || {}, country = Object.keys(given).find(c => given[c] !== R.NEUTRAL && !R.countryRemoveRefused(c) && C().landWar);
    if (country) await t(`${country} made neutral with an old reinforcement pool on it`, async () => {
        const side = given[country];
        M.model.insert(M.model.list(C().landWar, 'pools', 'test'), { name: 'Test pool', side, country, count: 1 }, 'test');
        ok(!R.countryRemoveRefused(country), 'the pool holds nothing back');
        const i = C().sides.findIndex(s => s.id === side), depth = M.model.depth();
        tool('setup'); press(`[data-act="unCountry"][data-arg="${i}|${F.CSS.escape(country)}"]`);
        await until(dialogOpen, 5000, 'no question');
        ok(/Test pool/.test($p('dialogBody').textContent), 'the question names the pool', $p('dialogBody').textContent);
        await reply(0);
        ok(!(C().landWar.pools || []).some(p => p.name === 'Test pool') && (C().landNations || {})[country] !== side, 'the country neutral and the pool gone, one step', M.model.depth() - depth);
        ok(M.model.depth() === depth + 1, 'one undo step');
    });
    else skip('a country with a pool made neutral', 'no country to take');

    // (18) An enemy landing edited keeps the keys the form doesn't show, its beach's too.
    const e0 = JSON.parse(JSON.stringify((C().enemyLandings || [])[0] || null));
    if (e0) await t('an enemy landing edited keeps keys the form doesn\'t know', () => {
        M.model.edit(C().enemyLandings[0], 'test', o => { o.laterKey = 7; if (o.beach) o.beach.laterKey = 8; });
        tool('opening'); press('[data-act="entry"][data-arg="enemyLandings:0"]'); press('[data-tick="once"]');
        const k = q1('[data-enemy-keep]'); if (k.dataset.act) k.click(); else M.opening.opening.click(null, { act: 'keepEnemy' });
        const e = C().enemyLandings[0];
        ok(e.laterKey === 7 && (!e.beach || e.beach.laterKey === 8) && !!e.once !== !!e0.once, 'kept, and the edit made', e);
    });
    else skip('an enemy landing edited', 'none');

    // (20) A force to the other side, its replenishment ships loaded, a ground force made and given a battalion.
    const movable = C().forces.find(f => f.type === 'Surface' && !f.at && !R.forceSide(f, C().sides.find(s => s.id !== f.side).id).refused);
    if (movable) {
        const other = C().sides.find(s => s.id !== movable.side).id;
        await path(`${movable.name} given to the other side`, () => { tool('forces'); select('force', movable); setKey('side', other); }, j => {
            const f = j.forces.find(x => x.name === movable.name), b = j.bases.find(x => x.id === f.base);
            ok(f.side === other && b && b.side === other && b.kind !== 'AirBase', 'its side, based at a port of that side', [f.side, f.base]);
        });
    } else skip('a force to the other side', 'none free');
    const named = C().forces.find(f => f.type === 'Surface' && (f.units || []).some(u => R.shipsOf(u).length) && R.usedBy(f.name, f).length === 0);
    if (named) await t('a force whose named ship the other side has in that class stays', () => {
        const row = named.units.find(u => R.shipsOf(u).length), u = R.parseUnit(row), ship = R.shipsOf(row)[0];
        const twin = C().forces.find(f => f.type === 'Surface' && f.side !== named.side);
        if (!twin) return skip('a twin', 'no force of the other side');
        M.model.edit(twin, 'test', o => { o.units.push(`${u.id} named ${ship.toUpperCase()}`); });
        ok(/can't share a name/.test(R.forceSide(named, twin.side).refused || ''), 'refused: two ships of a class and side can\'t share a name', R.forceSide(named, twin.side));
    });
    const replen = C().forces.find(f => R.replenishes(f)), loaded = !!replen && replen.cargo === 'full';
    if (replen) await path(`${replen.name}: its replenishment ships start loaded, or not`, () => { tool('forces'); select('force', replen); press('[data-tick="cargo"]'); },
        j => ok((j.forces.find(x => x.name === replen.name).cargo === 'full') !== loaded, 'the tick turns "cargo"'));
    else skip('a force\'s cargo', 'no replenishment ships');
    const port = C().bases.find(b => b.kind !== 'AirBase');
    await t('a ground force made at a base and given a battalion of the campaign\'s', () => {
        if (!C().ground) M.model.set(C(), 'ground', {}, 'test');
        M.model.insert(M.model.list(C().ground, 'units', 'test'), { id: 'test_battalion', name: 'Test battalion', side: port.side, nation: port.nation, strength: 4, landUnits: [] }, 'test');
        tool('bases'); select('base', port); press('[data-newforce="Ground"]');
        const f = S.selected.ref;
        ok(f.type === 'Ground' && f.base === port.id && f.side === port.side, 'a ground force at the base', f);
        press('[data-addground="test_battalion"]');
        ok(JSON.stringify(f.units) === '["test_battalion"]', 'its battalion', f.units);
    });

    // (8) A ship class that leaves every force: the page offers to take its ships off the map in saved games.
    // ((P1) The shipped campaigns sell every class or start it in two forces: each path first takes one class out of the other
    // forces, the catalogue and the lists the game makes ships from in play (as a case below does), so that only one row names it.)
    const leaving = C().forces.filter(f => f.type === 'Surface' && !R.whyNotRemoved('force', f)).flatMap(f => (f.units || []).map((u, i) => ({ f, i })))
        .find(x => !R.unitRemoveRefused(x.f, x.i) && !(C().removedUnits || []).includes(R.parseUnit(x.f.units[x.i]).id));
    if (leaving) {
        const id = R.parseUnit(leaving.f.units[leaving.i]).id, of = u => typeof u === 'string' && R.parseUnit(u).id === id;
        let at = -1, was = '';
        const alone = () => {
            for (const f of C().forces) if (f !== leaving.f && (f.units || []).some(of)) M.model.edit(f, 'test', o => { o.units = o.units.filter(u => !of(u)); });
            M.model.edit(leaving.f, 'test', o => { o.units = o.units.filter((u, i) => i === leaving.i || !of(u)); });
            M.model.set(C(), 'catalogue', (C().catalogue || []).filter(e => !(e && (e.unit === id || (e.poolAlso || []).includes(id)))), 'test');
            if (C().convoys) M.model.set(C(), 'convoys', {}, 'test');
            M.model.set(C(), 'groupTemplates', [], 'test');
            for (const k of ['yardChoices', 'traffic', 'spyShips', 'lessons']) if (C()[k]) M.model.set(C(), k, {}, 'test');
            at = leaving.f.units.findIndex(of);
            was = JSON.stringify(C().removedUnits);
            ok(R.classLeaving(id, leaving.f, at), 'set up: a class leaving', id);
        };
        await path(`the last ${id} taken off, its ships off the map in saved games`, async () => { tool('forces'); select('force', leaving.f); press(`[data-unitremove="${at}"]`); await reply(0); },
            j => ok((j.removedUnits || []).includes(id) && !j.forces.find(x => x.name === leaving.f.name).units.some(of), 'gone from the force, named in "removedUnits"', j.removedUnits), { setup: alone });
        await path(`the last ${id} taken off, saved games keeping its ships`, async () => { tool('forces'); select('force', leaving.f); press(`[data-unitremove="${at}"]`); await reply(1); },
            j => ok(JSON.stringify(j.removedUnits) === was && !j.forces.find(x => x.name === leaving.f.name).units.some(of), 'gone from the force, "removedUnits" as it was', j.removedUnits), { setup: alone });
        await path(`${leaving.f.name} deleted with the last ${id}, its ships off the map in saved games`, async () => { tool('forces'); select('force', leaving.f); press('[data-delete]'); await reply(0); },
            j => ok((j.removedUnits || []).includes(id) && !j.forces.some(x => x.name === leaving.f.name), 'the force gone, the class named in "removedUnits"', j.removedUnits), { setup: alone });
        await t('a class taken out can\'t be added again', () => {
            alone();
            M.model.set(C(), 'removedUnits', [...(C().removedUnits || []), id], 'test');
            tool('forces'); select('force', leaving.f); S.say('');
            const before = json(), depth = M.model.depth();
            M.forces.forces.click(null, { addunit: id });
            ok(json() === before && M.model.depth() === depth && /taken out of this campaign/.test(said()), 'refused with the reason', said());
        });
    } else skip('a class leaving every force', 'no ship row to try');

    // (12) An air wing of a named ship ("<class> named <ship>", in any case) keeps her name.
    const ships = C().forces.filter(f => f.type === 'Surface').flatMap(f => (f.units || []).map((u, i) => ({ f, i, u: R.parseUnit(u), ship: R.shipsOf(u)[0] }))).find(x => x.ship && !R.unitRemoveRefused(x.f, x.i));
    if (ships) await t('an air wing\'s named ship is kept, whatever the case', () => {
        M.model.set(C(), 'airWings', Object.assign({}, C().airWings || {}, { [`${ships.u.id} named ${ships.ship.toUpperCase()}`]: {} }), 'test');
        ok(/keep her/.test(R.unitRemoveRefused(ships.f, ships.i) || ''), 'taking her off is refused', R.unitRemoveRefused(ships.f, ships.i));
        ok(/keep her/.test(R.namesRefused(ships.f, ships.i, []) || ''), 'and so is taking her name away');
    });

    // ((P1) A class the game still makes ships of in play (a convoy's escort, an AI group template's slot) doesn't leave the
    // campaign: "removedUnits" would take those ships off the map at every load of a saved game.)
    // (The shipped campaigns sell every class or start it in two forces: the test first takes one class out of the other forces and the
    // catalogue, then its convoy escorts and templates, so that only the list tried names it.)
    const row = C().forces.filter(f => f.type === 'Surface').flatMap(f => (f.units || []).map((u, i) => ({ f, i }))).find(x => !R.unitRemoveRefused(x.f, x.i));
    if (row) await t('a class convoys or AI groups still sail is no class leaving', () => {
        const id = R.parseUnit(row.f.units[row.i]).id, of = u => typeof u === 'string' && R.parseUnit(u).id === id;
        for (const f of C().forces) if (f !== row.f && (f.units || []).some(of)) M.model.edit(f, 'test', o => { o.units = o.units.filter(u => !of(u)); });
        M.model.edit(row.f, 'test', o => { o.units = o.units.filter((u, i) => i === row.i || !of(u)); });
        const i = row.f.units.findIndex(of);
        M.model.set(C(), 'catalogue', (C().catalogue || []).filter(e => !(e && (e.unit === id || (e.poolAlso || []).includes(id)))), 'test');
        if (C().convoys) M.model.set(C(), 'convoys', {}, 'test');
        M.model.set(C(), 'groupTemplates', [], 'test');
        for (const k of ['yardChoices', 'traffic', 'spyShips', 'lessons']) if (C()[k]) M.model.set(C(), k, {}, 'test');
        ok(R.classLeaving(id, row.f, i), 'named nowhere else: a class leaving', id);
        M.model.set(C(), 'convoys', { escorts: { TestNation: id } }, 'test');
        ok(!R.classLeaving(id, row.f, i), 'a convoy escort: no question');
        M.model.set(C(), 'convoys', {}, 'test');
        M.model.insert(M.model.list(C(), 'groupTemplates', 'test'), { name: 'test', slots: [{ classes: { [id]: 1 } }] }, 'test');
        ok(!R.classLeaving(id, row.f, i), 'an AI group template\'s slot: no question');
    });
    else skip('a class convoys or AI groups still sail', 'no ship row to try');

    // ((P1) A base a "removedBases" entry sends a taken-out base's own to may change side (SaveMigration.Replacement sends them to
    // the side's nearest of its kind then); deleting it is refused in plain words.)
    const target = C().bases.find(b => !R.sideHeld(b));
    if (target) await t('a base saved games send a taken-out base\'s own to', () => {
        M.model.set(C(), 'removedBases', Object.assign({}, C().removedBases || {}, { test_gone_base: target.id }), 'test');
        ok(R.sideHeld(target) === null, 'may still change side', R.sideHeld(target));
        const why = R.whyNotRemoved('base', target) || '';
        ok(/taken out of this campaign/.test(why) && !/removedBases/.test(why), 'deleting it is refused in plain words', why);
    });
    else skip('a base saved games send a taken-out base\'s own to', 'every base is held to its side');
    // ((P1) Its id kept, and the reason given is the entry, not its forces.)
    const unnamed = C().bases.find(b => !R.usedBy(b.id, b).length);
    if (unnamed) await t('a base saved games send a taken-out base\'s own to keeps its id, for that reason', () => {
        M.model.set(C(), 'removedBases', Object.assign({}, C().removedBases || {}, { test_gone_base: unnamed.id }), 'test');
        const why = R.baseIdRefused(unnamed, 'test_fresh_id') || '';
        ok(/bases taken out of this campaign/.test(why) && /keep its id/.test(why) && !/forces/.test(why), 'refused, naming the bases taken out', why);
    });
    else skip('a base only a removedBases entry names', 'every base is named');

    // ((P1) A deleted base's own go only to a base of its kind: SaveMigration bases the squadrons there and the groups in port.)
    await t('a deleted base\'s own are offered bases of its kind only', () => {
        for (const b of [C().bases.find(x => x.kind === 'AirBase'), C().bases.find(x => x.kind !== 'AirBase')].filter(Boolean))
            ok(R.removedToChoices(b).every(x => (x.kind === 'AirBase') === (b.kind === 'AirBase')), `${b.name}: its kind only`, R.removedToChoices(b).map(x => x.id).join(', '));
    });

    // (11) The hull names file: the page sees it; the last side's nation it names is refused. ((P2b) A start in another year takes the
    // list's year with it, one step, now that the page saves the file: the Tables group holds that.)
    const hulls = M.model.hullNames;
    if (hulls && hulls.year) {
        const nation = Object.values(hulls.classes || {}).map(c => c.nation).find(n => C().sides.filter(s => (s.nations || []).includes(n)).length === 1);
        if (nation) ok(/new ships' names/.test(R.nationRemoveRefused(C().sides.find(s => s.nations.includes(nation)), nation) || ''), `${nation} stays while the hull names name it`, R.nationRemoveRefused(C().sides.find(s => s.nations.includes(nation)), nation));
    } else skip('the hull names file', 'none');

    // (17, 21) Setup: the map names from the host, and no button that opens nothing. ((P2b) OPEN THE TABLES is back, and opens them.)
    await t('Setup lists the host\'s map names, and its tables button opens the Tables window', () => {
        tool('setup');
        const options = [...q1('select[data-key="mapNames"]').options].map(o => o.value);
        ok(['atlantic', 'black_sea', 'pacific'].every(v => options.includes(v)), 'the map names files the host found', options);
        press('[data-act="openTables"]');
        ok(M.S.tool === 'tables' && $p('tables').classList.contains('open'), '"OPEN THE TABLES" opens the Tables window');
    });
}

// ---- (Campaign editor 1.1, P2a) The lists, facts and files the page reads from its host, and keeps no copy of ----

// Every module the page loads, from app.js along its imports, with its text.
async function pageModules() {
    const seen = new Map(), todo = [new URL('/app.js', location.origin).href];
    while (todo.length) {
        const url = todo.pop();
        if (seen.has(url)) continue;
        const text = await (await fetch(url, { cache: 'no-store' })).text();
        seen.set(url, text);
        for (const m of text.matchAll(/(?:from|import)\s*'(\.{1,2}\/[^']+\.js)'/g)) todo.push(new URL(m[1], url).href);
    }
    return seen;
}

async function p2aTests() {
    const S = live('S');
    const answer = (await host('/api/vocab')).json;
    await t('the page\'s lists are the host\'s, as it gave them', () => {
        ok(answer && JSON.stringify(Object.keys(answer)) === JSON.stringify(Object.keys(M.vocab)) && Object.keys(answer).every(k => JSON.stringify(answer[k]) === JSON.stringify(M.vocab[k])),
            'vocab.js holds /api/vocab', Object.keys(M.vocab));
        ok(answer.crossingKinds.length >= 4 && answer.templateKinds.length >= 5 && answer.lessonGateKeys.includes('clock.fastforward'), 'and they are the loader\'s', answer.crossingKinds);
    });
    // (The guard of the package: a closed list written into the page again would be an array on one line of some module, every one of its
    // values a quoted string inside its brackets. A word map keyed by id (KIND_WORDS) quotes the words, not the ids; a rule that tests a
    // few values (weightOf's default, a new force's type by its base) is no array.)
    await t('no module of the page holds a copy of any of the host\'s lists', async () => {
        const modules = await pageModules();
        ok(modules.size > 20 && [...modules.keys()].some(u => u.endsWith('/vocab.js')), 'every module read, vocab.js among them', modules.size);
        const copies = [];
        const copyIn = (line, ids) => { const inner = line.slice(line.indexOf('[') + 1, line.lastIndexOf(']')); return line.includes('[') && ids.every(id => inner.includes(`'${id}'`) || inner.includes(`"${id}"`)); };
        // (The guard itself: it finds the copies the page held before P2a, and passes the rules and word maps it holds now.)
        ok(copyIn("export const CROSSING_KINDS = ['tunnel', 'bridge', 'causeway', 'ferry'];", answer.crossingKinds)
           && copyIn("${field('Echelon', pick('c.echelon', [['corps', 'Corps'], ['army', 'Army']], c.echelon || 'corps'))}", answer.echelons)
           && !copyIn("const KIND_WORDS = { landing: 'Small landing', feint: 'Feint', demonstration: 'Demonstration' };", answer.distractionKinds), 'the guard finds a copy');
        for (const [key, list] of Object.entries(answer)) {
            const ids = Array.isArray(list) ? list.map(x => x && typeof x === 'object' ? x.id || x.unit || x.type : x).filter(x => typeof x === 'string') : [];
            if (ids.length < 2) continue;
            for (const [url, text] of modules)
                text.split('\n').forEach((line, i) => { if (copyIn(line, ids)) copies.push(`${key} in ${url.replace(location.origin, '')}:${i + 1}`); });
        }
        ok(!copies.length, 'none', copies);
        // ((Item 4) The country table: the host's /api/countries only; no country names in the page.)
        ok(![...modules.values()].some(text => /'West Germany'|"West Germany"|'USSR'|"USSR"/.test(text)), 'no country table in the page');
    });
    await t('a kind the host adds is offered at once', () => {
        const weather = M.vocab.weather, crossing = M.vocab.crossingKinds;
        try {
            M.vocab.weather = weather.concat([{ id: 'test_weather', name: 'Test' }]);
            M.vocab.crossingKinds = crossing.concat(['test_kind']);
            tool('setup');
            ok([...q1('select[data-key="weather"]').options].some(o => o.value === 'test_weather'), 'Setup\'s weather offers it');
            // ((P2a fix) The crossing form's own picker, not the list read back: a copy written into the form would lack the new kind.)
            tool('rail');
            S.crossForm = { a: 'a', b: 'b', kind: 'ferry', name: 'Test crossing' }; S.openPanel();
            const kinds = q1('select[data-key="cross.kind"]');
            if (!kinds) skip('the crossing form\'s kinds', 'no railways in this campaign');
            else ok([...kinds.options].some(o => o.value === 'test_kind'), 'and the crossing form offers it', [...kinds.options].map(o => o.value));
        } finally { M.vocab.weather = weather; M.vocab.crossingKinds = crossing; S.crossForm = null; tool('setup'); }
    });
    // ((Item 2) The units' facts, as the host has them: the page's unit list carries them.)
    await t('the units carry their facts', async () => {
        const units = (await host('/api/units')).json || [];
        const ship = units.find(u => u.kind === 'ship' && u.wings && u.loadouts && u.cost != null), plane = units.find(u => u.kind === 'air' && u.large != null);
        ok(ship && plane, 'a ship and an aircraft with their facts', [ship && ship.id, plane && plane.id]);
        if (ship) ok(JSON.stringify(M.R.unitInfo(ship.id)) === JSON.stringify(ship) && ship.category && ship.displacement > 0 && (ship.nuclear || ship.endurance > 0), 'the page has them as given', ship);
        if (plane) ok(plane.category && Array.isArray(plane.loadouts), 'an aircraft: its category and loadouts', plane);
    });
    // ((P2a fix) One rule on both hosts: a land unit carries no facts (the game's host, UnitCatalog.EditorFacts, gives none; the dev
    // host gave land units the names file's type code, their files' roles and loadouts, and the snapshot's ship defaults to the airbase
    // models it holds under "Ships".)
    await t('no land unit carries facts', async () => {
        const units = (await host('/api/units')).json || [];
        const land = units.filter(u => u.kind === 'land');
        const facts = ['abbr', 'roles', 'loadouts', 'cost', 'displacement', 'fuel', 'endurance', 'deck', 'wings', 'nuclear', 'large', 'category'];
        ok(land.length > 0, 'the land units are listed', land.length);
        const carrying = land.filter(u => facts.some(f => f in u)).map(u => `${u.id}: ${facts.filter(f => f in u).join(', ')}`);
        ok(!carrying.length, 'none carries any', carrying.slice(0, 10));
    });
    await t('the distraction rule names no kind of its own', () => {
        const why = M.R.distractionWhy({ side: C().bases[0].side, kind: 'no_such_kind', target: '' });
        ok(why && !/landing|feint|demonstration/i.test(why), 'the sentence names no kind', why);
    });
    // ((Item 3) A mod-wide file by its id only.)
    await t('a mod file is read by its id, never a path', async () => {
        const awards = await host('/api/modfile?id=awards'), wording = (await host('/api/wording')).json;
        ok(awards.status === 200 && JSON.stringify(awards.json.json) === JSON.stringify(wording.awards), 'the awards, as the wording has them');
        for (const bad of ['../career/awards.json', 'career/awards.json', 'awards.json', ''])
            ok((await host('/api/modfile?id=' + encodeURIComponent(bad))).status === 404, `"${bad}": 404`);
        ok((await host('/api/modfile?id=map_names.pacific')).status === 200, 'a theatre\'s map names');
    });
    // ((Item 3) hull_names.json and seal_spots.json, read with the campaign and saved with it.)
    await t('the hull names and SEAL places are read with the campaign and saved with it', async () => {
        const read = (await host('/api/campaign?folder=' + encodeURIComponent(sceneCopy))).json;
        ok(JSON.stringify(read.hullNames) === JSON.stringify(M.model.hullNames) && JSON.stringify(read.sealSpots) === JSON.stringify(M.model.sealSpots), 'the page has both as read');
        if (!read.hullNames || !read.sealSpots) return skip('saving them', 'this campaign has no hull names or SEAL places');
        const hulls = JSON.parse(JSON.stringify(read.hullNames)), first = Object.keys(hulls.classes)[0];
        hulls.classes[first].names = hulls.classes[first].names.slice(0, -1);
        const saved = await host('/api/save?folder=' + encodeURIComponent(sceneCopy), { campaign: read.json, hullNames: hulls, sealSpots: read.sealSpots });
        ok(saved.status === 200 && saved.json.ok && saved.json.baked.hullNames, 'saved', saved.text.slice(0, 300));
        const again = (await host('/api/campaign?folder=' + encodeURIComponent(sceneCopy))).json;
        ok(JSON.stringify(again.hullNames.classes[first].names) === JSON.stringify(hulls.classes[first].names), 'the hull names as sent');
        ok(JSON.stringify(Object.keys(again.sealSpots).sort()) === JSON.stringify(Object.keys(read.sealSpots).sort()), 'the SEAL places kept');
        const wrong = JSON.parse(JSON.stringify(read.hullNames));
        wrong.year = (wrong.year || 1900) + 1;
        const refused = await host('/api/save?folder=' + encodeURIComponent(sceneCopy), { campaign: again.json, hullNames: wrong });
        ok(refused.status === 200 && !refused.json.ok && refused.json.errors.some(e => /not the campaign's/.test(e.text)), 'a list of another year: the game\'s refusal', refused.text.slice(0, 300));
        const back = await host('/api/save?folder=' + encodeURIComponent(sceneCopy), { campaign: again.json, hullNames: read.hullNames });
        ok(back.status === 200 && back.json.ok, 'and put back');
    });
}

// ==== (Campaign editor 1.1, P2b) The Tables window: every table reads and writes its key as the loader reads it, and gives it back exactly ====
// (The design page is tools/GlobeEditor/tables.html. A table edits the campaign, and "Ship names for new
// hulls" hull_names.json beside it: both are measured.)
const tbGrid = () => $p('tbGrid');
const tbState = () => JSON.stringify([C(), M.model.hullNames]);
function tbControl(i, c) {
    const el = tbGrid().querySelector(`[data-r="${i}"][data-c="${c}"]:not([data-addchip])`);
    if (!el) throw new Error(`No cell ${c} in row ${i} of ${M.tables.current()}.`);
    return el;
}
function tbSet(el, v) {
    el.value = v;
    if (el.tagName === 'SELECT' && String(el.value) !== String(v)) throw new Error(`The choice has no ${v}.`);
    el.dispatchEvent(new F.Event('change', { bubbles: true }));
}
function tbClick(sel) { const el = tbGrid().querySelector(sel) || $p('tables').querySelector(sel); if (!el) throw new Error(`Nothing ${sel} in the Tables window.`); el.click(); }
// A change in the Tables window: it changes the campaign (or its hull names), is one undo step, undo gives back both exactly, redo the edit.
async function tablePath(name, act, check, o = {}) {
    await t(name, async () => {
        if (o.setup) await o.setup();
        tool('tables');
        if (o.table) M.tables.show(o.table);
        const before = tbState(), text = json(), depth = M.model.depth();
        M.S.say('');
        await act();
        const after = tbState();
        ok(after !== before, `${name}: changes the campaign`, said() ? `the page said: ${said()}` : undefined);
        if (check) await check(JSON.parse(json()));
        const steps = M.model.depth() - depth;
        ok(steps === (o.steps || 1), `${name}: ${o.steps || 1} undo step${(o.steps || 1) > 1 ? 's' : ''}`, `${steps} steps`);
        while (M.model.depth() > depth) M.model.undo();
        sameText(json(), text, `${name}: undo gives back the exact campaign`);
        ok(tbState() === before, `${name}: and its hull names`);
        for (let i = 0; i < steps; i++) M.model.redo();
        ok(tbState() === after, `${name}: redo gives back the exact edit`);
    });
}
// The rows the window shows of a table, as cells (the new row added is the one more of them).
const tbCells = id => M.tables.rows(id).map(r => JSON.stringify([r.state, r.cells]));
// A ship, an aircraft and a ship with loadouts of the game's list that a test row may name.
const tbUnit = (kind, not = () => false, test = () => true) => M.R.allUnits().find(u => u.kind === kind && test(u) && !not(u.id));

async function tablesTests() {
    const S = M.S, R = M.R;
    await until(() => M.R.allUnits().length > 0, 60000, 'the game\'s units did not come');
    await t('the window opens from the rail and from Setup, with its parts and the Texts line', async () => {
        tool('tables');
        ok($p('tables').classList.contains('open') && $p('tablesDim').classList.contains('open') && !$p('panel').classList.contains('open'), 'a wide window over the dimmed page');
        const list = $p('tbList').textContent;
        ok(/THIS CAMPAIGN/.test(list) && /RULE NUMBERS/.test(list) && /TEXTS/.test(list), 'its parts: this campaign, rule numbers, and the Texts line', list.slice(0, 200));
        ok(!/THE MOD'S TABLES|Flight callsigns|Contact ranges|step [ABD]/.test(list), 'none of the design page\'s tables the mod has no data for');
        for (const g of ['Career and renown', 'Yards and prices', 'Ships and aircraft', 'The land war', 'The war'])
            ok([...$p('tbList').querySelectorAll('h4')].some(h => h.textContent.toLowerCase() === g.toLowerCase()), `the group ${g}`);
        await until(() => M.tables.warWill(), 30000, 'the war will\'s numbers did not come');
        tbClick('[data-texts]');
        ok(S.tool === 'texts' && !$p('tables').classList.contains('open'), 'the Texts line opens the Texts window');
        tool('setup');
        press('[data-act="openTables"]');
        ok(S.tool === 'tables' && $p('tables').classList.contains('open'), 'Setup\'s OPEN THE TABLES opens it');
        key('Escape');
        ok(!S.tool && !$p('tables').classList.contains('open'), 'Esc closes it');
    });

    // (No-edit: every table and tab shown, nothing written; saved as it is, the file byte for byte.)
    await t('every table shown changes nothing, and a save with no edit leaves the files byte for byte', async () => {
        const before = await fileText(M.model.folder), read = (await host('/api/campaign?folder=' + encodeURIComponent(M.model.folder))).json, depth = M.model.depth();
        tool('tables');
        for (const x of M.tables.tables()) {
            M.tables.show(x.id);
            if (x.id === 'ranks') for (let k = 0; k < C().sides.length; k++) M.tables.side(k);
            M.tables.side(0);
            $p('tbOnly').click(); $p('tbOnly').click();
            for (const th of [...tbGrid().querySelectorAll('th[data-k]')].slice(0, 2)) th.click();
        }
        ok(json() === baseline && M.model.depth() === depth && !M.model.hullNamesChanged(), 'the campaign and its hull names as they loaded');
        S.setTool(null);
        // ((P2b fix) The save's own answer, not its status text, which a delayed sectors preview can write over first.)
        const saved = await M.S.save();
        ok(saved && saved.ok, 'saved', saved && saved.errors);
        const after = await fileText(M.model.folder), again = (await host('/api/campaign?folder=' + encodeURIComponent(M.model.folder))).json;
        ok(after === before, 'campaign.json byte for byte', after === before ? '' : firstDifference(JSON.parse(after), JSON.parse(before)) || 'the layout differs');
        ok(JSON.stringify(again.hullNames) === JSON.stringify(read.hullNames), 'hull_names.json as it was');
    });

    // (Every table: a cell typed over, then a row added and taken out, each given back exactly by undo.)
    const pick = (i, c) => { const s = tbControl(i, c); const v = [...s.options].map(o => o.value).find(v => v !== '' && v !== s.value); if (v === undefined) throw new Error(`${c}: no other choice`); return v; };
    const EDITS = {
        ranks: ['name', () => 'Test rank'], careerStarts: ['name', () => 'Test start'], catalogue: ['days', () => '9'], values: ['points', () => '123'],
        // ((P2b, squadron chips) A carrier's line: its first squadron's aircraft typed over, on a row with a squadron.)
        yards: ['chipx'], yardChoices: ['chipx'], aircraftYards: ['chipx'], airWings: ['line', () => '5', r => (r.squadrons || []).length > 0], startingWingStrength: ['share', () => '0.3'],
        standIns: ['ship', () => 'Test ship'], replenishment: ['fuelT', () => '1234'], tankers: ['fuelT', () => '55'],
        convoys: ['unit', i => tbUnit('ship', id => id === M.tables.rows('convoys')[i].cells.unit).id],
        hullNames: ['names', (i) => tbControl(i, 'names').value.split('; ').slice(0, -1).join('; ')], loadoutDates: ['year', () => '1990'], loadouts: ['loadout', pick],
        removedUnits: ['drop'], divisionTemplates: ['attack', () => '13'], waves: ['count', () => '21'], ends: ['name', () => 'Test end'], groupTemplates: ['name', () => 'Test group {n}'],
        spyShips: ['unit', () => tbUnit('ship', id => (C().spyShips || {}).units.includes(id)).id], removedBases: ['drop'],
        // ((P2c) The war plan and the map labels.)
        warPlan: ['points', () => '77'], labels: ['text', () => 'Test label'],
        // ((P2d part 2) The bases' four tables and the land war's three.)
        defenders: ['chipx', 'troops'], defences: ['name', () => 'Test offer'], garrisonSize: ['troops', () => '7', r => r.state !== 'mod'], lift: ['battalions', () => '4'],
        landSettings: ['value', () => '120'], countries: ['garrison', () => '5'], keyCities: ['name', () => 'Test city'],
    };
    // ((P2b fix) A row of its own for a table this scene's campaign has none of, so every table's cell is tried on both scenes:
    // made before the test, kept out of what undo is checked against.)
    const SEEDS = {
        startingWingStrength: () => M.model.set(C(), 'startingWingStrength', { [`${tbUnit('ship').id} named Seed ship`]: 0.5 }, 'test'),
        standIns: () => M.model.set(C(), 'standIns', [`${tbUnit('ship').id} named Seed ship`], 'test'),
        tankers: () => M.model.set(C(), 'tankers', { [tbUnit('air').id]: { fuelT: 10 } }, 'test'),
        loadoutDates: () => { const u = tbUnit('air', () => false, u => (u.loadouts || []).length > 0); M.model.set(C(), 'loadoutDates', { [u.id]: { [u.loadouts[0].name]: 1980 } }, 'test'); },
        loadouts: () => { const u = tbUnit('ship', () => false, u => (u.loadouts || []).length > 1); M.model.set(C(), 'loadouts', { [u.id]: u.loadouts[0].name }, 'test'); },
        removedUnits: () => M.model.set(C(), 'removedUnits', ['seed_gone_class'], 'test'),
        removedBases: () => M.model.set(C(), 'removedBases', { seed_gone_base: C().bases[0].id }, 'test'),
        // ((P2c) A war plan entry of a played side, for a base of the other side's; a map label.)
        warPlan: () => { const s = C().sides.find(M.R.playable), b = C().bases.find(x => x.side !== s.id); M.model.set(C(), 'warPlan', [{ side: s.id, target: b.id, hours: 0, days: 4 }], 'test'); },
        labels: () => M.model.set(C(), 'labels', [{ text: 'Seed label', lat: C().bounds.latMin + 1, lon: C().bounds.lonMin + 1 }], 'test'),
        waves: () => {
            const region = (C().landWar.regions || [])[0], side = C().sides[0];
            M.model.batch('test', () => M.model.insert(M.model.list(region, 'reinforcements', 'reinforcements'),
                { name: 'Seed wave', side: side.id, nation: side.nations[0], types: [M.vocab.divisionTypes[0]], count: 3, days: 5, wave: true }, 'test'));
        },
    };
    for (const x of M.tables.tables().filter(x => x.part === 'own')) {
        const spec = EDITS[x.id];
        if (!spec) { ok(false, `${x.name}: a cell to try`, 'no test of its own'); continue; }
        const chipCol = spec[0] === 'chipx' ? spec[1] || 'bases' : null;
        const at = () => M.tables.rows(x.id).findIndex(r => r.state !== 'mod' && (spec[0] === 'drop' ? r.drop : spec[0] === 'chipx' ? (r.cells[chipCol] || []).length : r.set) && (!spec[2] || spec[2](r)));
        const seed = at() < 0 && SEEDS[x.id] && !(x.id === 'waves' && !((C().landWar || {}).regions || []).length) ? SEEDS[x.id] : null;
        if (at() < 0 && !seed) { skip(`${x.name}: a cell typed over`, 'this campaign has no row of it'); continue; }
        await tablePath(`${x.name}: a cell typed over`, () => {
            M.tables.show(x.id);
            const i = at();
            if (spec[0] === 'drop') tbClick(`[data-x="${i}"]`);
            else if (spec[0] === 'chipx') tbClick(`[data-chipx][data-r="${i}"][data-c="${chipCol}"]`);
            else tbSet(tbControl(i, spec[0]), spec[1](i, spec[0]));
        }, null, { table: x.id, setup: seed || undefined });
    }

    // The new row's keys, worked out from what the campaign has, or null: a direct add.
    const notIn = o => id => Object.prototype.hasOwnProperty.call(o || {}, id);
    const ADDS = {
        ranks: null, careerStarts: null, catalogue: null, waves: null, ends: null, warPlan: null, labels: null,
        values: () => ({ unit: tbUnit('ship', notIn(C().values)).id, points: '77' }),
        yards: () => C().sides.some(s => s.nations.some(n => !notIn(C().yards)(n))) && { nation: 'first' },
        aircraftYards: () => C().sides.some(s => s.nations.some(n => !notIn(C().aircraftYards)(n))) && { nation: 'first' },
        yardChoices: () => ({ unit: tbUnit('ship', notIn(C().yardChoices)).id }),
        airWings: () => ({ unit: tbUnit('ship', notIn(C().airWings)).id, aircraft: tbUnit('air').id }),
        startingWingStrength: () => ({ unit: tbUnit('ship').id, ship: 'Test ship' }), standIns: () => ({ unit: tbUnit('ship').id, ship: 'Test ship' }),
        replenishment: () => ({ unit: tbUnit('ship', notIn(C().replenishment)).id }), tankers: () => ({ unit: tbUnit('air', notIn(C().tankers)).id }),
        convoys: () => ({ nation: 'first', use: 'merchants', unit: tbUnit('ship').id }),
        hullNames: () => ({ unit: tbUnit('ship', notIn((M.model.hullNames || {}).classes)).id, nation: 'first' }),
        loadoutDates: () => { const u = tbUnit('air', notIn(C().loadoutDates), u => (u.loadouts || []).length > 0); return u && { unit: u.id, loadout: 'first' }; },
        loadouts: () => { const u = tbUnit('ship', notIn(C().loadouts), u => (u.loadouts || []).length > 0); return u && { unit: u.id, loadout: 'first' }; },
        divisionTemplates: () => {
            const have = new Set((C().divisionTemplates || []).map(t => t.nation + '|' + t.type)), ns = [...new Set(C().sides.flatMap(s => s.nations))];
            for (const n of ns) for (const type of M.vocab.divisionTypes) if (!have.has(n + '|' + type)) return { nation: n, type };
            return undefined;
        },
        spyShips: () => ({ unit: tbUnit('ship', id => ((C().spyShips || {}).units || []).includes(id)).id }),
        // ((P2d part 2) An offer of the nation shown, a depot row, a landing ship.)
        defences: () => ({ unit: tbUnit('land').id, tier: 'first' }),
        garrisonSize: () => ({ kind: 'first', airDefence: '1', troops: '2' }),
        lift: () => ({ unit: tbUnit('ship', notIn((C().ground || {}).lift)).id, battalions: '2' }),
    };
    // ((P2d part 2) Defenders' new row, the settings and countries (no row added: one a number, one a land) and Key cities' (a click on the
    // globe) have tests of their own: basesTablesTests, landWarTablesTests.)
    for (const x of M.tables.tables().filter(x => x.part === 'own' && !['groupTemplates', 'removedUnits', 'removedBases', 'defenders', 'landSettings', 'countries', 'keyCities'].includes(x.id))) {
        if (!(x.id in ADDS)) { ok(false, `${x.name}: a row to add`, 'no test of its own'); continue; }
        if ((x.id === 'waves' || x.id === 'ends') && !C().landWar) { skip(`${x.name}: a row added and taken out`, 'no land war'); continue; }
        await t(`${x.name}: a row added and taken out`, async () => {
            // ((P2b fix) Every nation of the shipped campaigns has its yards: one nation's are taken out first, so the add is tried.)
            if (x.id === 'yards' && !ADDS.yards()) { const d = Object.assign({}, C().yards); delete d[Object.keys(d)[0]]; M.model.set(C(), 'yards', d, 'test'); }
            tool('tables');
            M.tables.show(x.id);
            const text = json(), hulls = JSON.stringify(M.model.hullNames), depth = M.model.depth(), was = tbCells(x.id);
            M.S.say('');
            $p('tbAdd').click();
            const keys = ADDS[x.id] && ADDS[x.id]();
            if (ADDS[x.id] && !keys) return skip(`${x.name}: a row to add`, 'nothing left to add one for');
            for (const [k, v] of Object.entries(keys || {})) {
                const el = tbGrid().querySelector(`tr.draft [data-c="${k}"]`);
                if (!el) throw new Error(`The new row has no ${k}.`);
                tbSet(el, v === 'first' ? [...el.options].map(o => o.value).find(o => o !== '') : v);
            }
            ok(M.model.depth() === depth + 1 && (json() !== text || JSON.stringify(M.model.hullNames) !== hulls), 'one step adds it', said());
            const now = tbCells(x.id), extra = now.findIndex((c, k) => now.filter(y => y === c).length > was.filter(y => y === c).length);
            ok(now.length === was.length + 1 && extra >= 0, 'one row more in the window', [was.length, now.length]);
            M.tables.show(x.id);
            tbClick(`[data-x="${extra}"]`);
            ok(M.model.depth() === depth + 2, 'one step takes it out', said());
            sameText(json(), text, 'added and taken out: the exact campaign');
            ok(JSON.stringify(M.model.hullNames) === hulls, 'and its hull names');
            M.model.undo(); M.model.undo();
            sameText(json(), text, 'both undone: the exact campaign');
        });
    }

    // ---- War will: the mod's grey, the campaign's own marked, typed over and given back key by key ----
    await t('war will: the mod\'s numbers grey, the campaign\'s own marked with the mod\'s under them', async () => {
        tool('tables'); M.tables.show('warWill');
        const W = M.tables.warWill(), rows = M.tables.rows('warWill'), block = C().warWill || {};
        ok(W && W.numbers.length > 25 && W.most > 0, 'the game\'s numbers came', W && W.numbers.length);
        for (const n of W.numbers.filter(n => !n.bySide)) {
            const r = rows.find(x => x.id === n.key), own = Object.prototype.hasOwnProperty.call(block, n.key) && block[n.key] !== n.value;
            ok(r && r.state === (own ? 'changed' : 'mod') && r.cells.value === (Object.prototype.hasOwnProperty.call(block, n.key) ? block[n.key] : n.value), `${n.key}: ${own ? 'the campaign\'s own' : 'grey'}`, r);
        }
        const dots = tbGrid().querySelectorAll('td.dot'), marked = [...dots].filter(d => d.textContent === '●').length;
        ok(marked === rows.filter(r => r.state !== 'mod').length, 'a dot at each own row', marked);
        ok([...tbGrid().querySelectorAll('tr.mod')].length === rows.filter(r => r.state === 'mod').length, 'the others grey');
        for (const side of C().sides) ok(rows.some(r => r.id === 'starts.' + side.id), `a row for ${side.name}'s start`);
    });
    const dropKey = k => () => { if (C().warWill) M.model.edit(C().warWill, 'test', o => { delete o[k]; }); };
    const willRow = k => M.tables.rows('warWill').findIndex(r => r.id === k);
    await tablePath('war will: a number typed over is written alone', () => tbSet(tbControl(willRow('airliner'), 'value'), '9'), j => {
        ok(j.warWill.airliner === 9, 'written', j.warWill);
        const was = JSON.parse(baseline).warWill || {}, now = Object.assign({}, j.warWill);
        delete now.airliner; delete was.airliner;
        ok(JSON.stringify(now) === JSON.stringify(was), 'nothing else of the block', firstDifference(now, was));
        ok(M.tables.rows('warWill').find(r => r.id === 'airliner').state === 'changed' && /the mod's: 8/.test(tbGrid().textContent), 'its row the campaign\'s, the mod\'s under it');
    }, { setup: dropKey('airliner'), table: 'warWill' });
    await t('war will: ↺ and a number typed back give the mod\'s again, the one key taken out', () => {
        dropKey('airliner')();
        tool('tables'); M.tables.show('warWill');
        const text = json();
        tbSet(tbControl(willRow('airliner'), 'value'), '9');
        tbClick(`[data-back="${willRow('airliner')}"]`);
        sameText(json(), text, '↺: the exact campaign');
        tbSet(tbControl(willRow('airliner'), 'value'), '9');
        tbSet(tbControl(willRow('airliner'), 'value'), String(M.tables.warWill().numbers.find(n => n.key === 'airliner').value));
        sameText(json(), text, 'typed back to the mod\'s: the exact campaign');
        tbSet(tbControl(willRow('keyBase'), 'value'), String(C().warWill.keyBase));
        sameText(json(), text, 'a number written as the mod\'s, typed again: nothing');
    });
    await tablePath('war will: a campaign with no block gets one of the number typed, which goes with it', () => tbSet(tbControl(willRow('airliner'), 'value'), '9'),
        j => ok(JSON.stringify(j.warWill) === '{"airliner":9}', 'the block of that number alone', j.warWill),
        { setup: () => M.model.set(C(), 'warWill', undefined, 'test'), table: 'warWill' });
    await t('war will: the block\'s last number given back takes the block out', () => {
        M.model.set(C(), 'warWill', undefined, 'test');
        tool('tables'); M.tables.show('warWill');
        const text = json();
        tbSet(tbControl(willRow('airliner'), 'value'), '9');
        tbClick(`[data-back="${willRow('airliner')}"]`);
        ok(!('warWill' in C()), 'no block');
        sameText(json(), text, 'the exact campaign');
    });
    await t('war will: a value the game refuses shows the game\'s reason, and the Check refuses it too', async () => {
        tool('tables'); M.tables.show('warWill');
        tbSet(tbControl(willRow('talksAt'), 'value'), '150');
        const shown = [...tbGrid().querySelectorAll('small.bad')].map(x => x.textContent);
        ok(shown.some(s => /Talks open above 0 and below the pressure/.test(s)), 'at the cell, in plain words', shown);
        // ((P2b fix) Under the wide "What" label, not wrapped in the narrow Points cell.)
        const at = [...tbGrid().querySelectorAll('small.bad')].find(x => /Talks open above 0/.test(x.textContent));
        ok(at && at.closest('td').classList.contains('lab') && !tbGrid().querySelector('td.num small.bad'), 'under the label, none in a Points cell', at && at.closest('td').className);
        const answer = (await host('/api/check?folder=' + encodeURIComponent(M.model.folder), json())).json;
        ok(answer && !answer.ok && answer.errors.some(e => /warWill/.test(e.text) && /talksAt/.test(e.text)), 'and the game\'s check', answer && answer.errors);
        tbSet(tbControl(willRow('aircraftPerPoint'), 'value'), '1.5');
        ok(/whole number/.test(said()) && C().warWill.aircraftPerPoint !== 1.5, 'a whole number only where the game reads one', said());
    });

    // ---- What the other tables add to what the game reads ----
    await t('prices: a class without one shows the game\'s own, greyed, and a price typed over it is written alone', () => {
        // (The shipped campaigns price every class they sell or start: one sold class's price is taken out first.)
        const sold = (C().catalogue || []).find(e => e && !e.ground && Object.prototype.hasOwnProperty.call(C().values || {}, e.unit) && M.R.unitInfo(e.unit) && M.R.unitInfo(e.unit).price != null);
        if (sold) { const v = Object.assign({}, C().values); delete v[sold.unit]; M.model.set(C(), 'values', v, 'test'); }
        tool('tables'); M.tables.show('values');
        const rows = M.tables.rows('values'), grey = rows.findIndex(r => r.state === 'mod' && r.ph && r.ph.points);
        if (grey < 0) return skip('a greyed class', 'every class has its price, or the host knows none');
        const id = rows[grey].cells.unit, game = M.R.unitInfo(id).price;
        ok(tbGrid().querySelectorAll('tr.mod').length === rows.filter(r => r.state === 'mod').length && tbControl(grey, 'points').placeholder === String(M.R.round(game)), 'greyed, the game\'s price in it', [id, game]);
        const before = JSON.parse(json()).values || {};
        tbSet(tbControl(grey, 'points'), '321');
        const after = C().values;
        ok(after[id] === 321 && Object.keys(after).length === Object.keys(before).length + 1 && Object.keys(after).slice(0, -1).join() === Object.keys(before).join(), 'one key, at the end', after[id]);
    });
    await t('ranks: a first rank above 0 renown shows the game\'s rule, and the Check refuses it', async () => {
        tool('tables'); M.tables.show('ranks');
        if (!M.tables.rows('ranks').length) return skip('a rank', 'none');
        tbSet(tbControl(0, 'renown'), '5');
        ok([...tbGrid().querySelectorAll('small.bad')].some(x => /first rank needs 0 renown/.test(x.textContent)), 'at the cell');
        const answer = (await host('/api/check?folder=' + encodeURIComponent(M.model.folder), json())).json;
        ok(answer && !answer.ok && answer.errors.some(e => /ranks of/.test(e.text)), 'and the game\'s check', answer && answer.errors);
    });
    await t('a keyed row taken twice is refused, the campaign untouched', () => {
        tool('tables'); M.tables.show('yards');
        const taken = Object.keys(C().yards || {})[0];
        if (!taken) return skip('a yard', 'none');
        const before = json(), depth = M.model.depth();
        $p('tbAdd').click();
        const el = tbGrid().querySelector('tr.draft [data-c="nation"]');
        ok(![...el.options].some(o => o.value === taken), 'the new row offers no nation with yards already');
        if (Object.keys(C().yards).length > 1) {
            tbSet(tbControl(1, 'nation'), taken);
            ok(json() === before && M.model.depth() === depth && /has its yards already/.test(said()), 'a nation given another\'s yards: refused, said', said());
        }
    });

    // ---- hull_names.json: edited in the window, saved with the campaign; its year goes with the start ----
    const hulls = M.model.hullNames;
    if (hulls && hulls.classes && Object.keys(hulls.classes).length) {
        await tablePath('Setup: a start in another year takes the hull names\' year with it, one step', () => { tool('setup'); setKey('start', `${hulls.year + 1}-06-01T00:00`); },
            () => ok(M.model.hullNames.year === hulls.year + 1 && new Date(C().start).getUTCFullYear() === hulls.year + 1, 'the start and the list\'s year', M.model.hullNames.year));
        await t('the hull names typed in the window are saved beside the campaign', async () => {
            tool('tables'); M.tables.show('hullNames');
            const first = Object.keys(hulls.classes)[0], i = M.tables.rows('hullNames').findIndex(r => r.id === first), names = hulls.classes[first].names;
            tbSet(tbControl(i, 'names'), names.slice(0, -1).join('; '));
            ok(M.model.hullNamesChanged(), 'the page knows they changed');
            const answer = await M.S.save();
            ok(answer && answer.ok && answer.baked && answer.baked.hullNames, 'saved with the campaign', answer && answer.errors);
            const read = (await host('/api/campaign?folder=' + encodeURIComponent(M.model.folder))).json;
            ok(JSON.stringify(read.hullNames.classes[first].names) === JSON.stringify(names.slice(0, -1)) && !M.model.hullNamesChanged(), 'the file holds them, nothing left to send');
            M.model.undo();
            const back = await M.S.save();
            ok(back && back.ok && JSON.stringify((await host('/api/campaign?folder=' + encodeURIComponent(M.model.folder))).json.hullNames) === JSON.stringify(hulls), 'and put back');
        });
    } else skip('the hull names file', 'none');

    // ---- (P2b fix) What the window shows or writes is what the loader reads ----
    const has = (o, k) => o != null && Object.prototype.hasOwnProperty.call(o, k);
    await t('war will: a side with no start of its own is not refused (it takes "start")', () => {
        const side = C().sides[0].id;
        M.model.set(C(), 'warWill', { airliner: 9 }, 'test');
        tool('tables'); M.tables.show('warWill');
        const r = M.tables.rows('warWill').find(x => x.id === 'starts.' + side);
        ok(r && !r.bad.value && !r.bad.label, 'no reason at its row', r && r.bad);
    });
    await t('war will: a side\'s start under the campaign\'s own "start" names it so, not the mod\'s', () => {
        const side = C().sides[0].id;
        M.model.set(C(), 'warWill', { start: 60, starts: { [side]: 60 } }, 'test');
        tool('tables'); M.tables.show('warWill');
        tbSet(tbControl(willRow('starts.' + side), 'value'), '70');
        const r = M.tables.rows('warWill').find(x => x.id === 'starts.' + side);
        ok(r.state === 'changed' && /every side's start here: 60/.test(r.under.value) && !/the mod's: 60/.test(tbGrid().textContent), 'the line under it', r.under);
    });
    await t('Career starts: a start added and taken out of a campaign without them leaves no block', () => {
        M.model.set(C(), 'careerStarts', undefined, 'test');
        tool('tables'); M.tables.show('careerStarts');
        const text = json();
        $p('tbAdd').click();
        ok(C().careerStarts && C().careerStarts.starts.length === 1, 'the start is made', said());
        tbClick('[data-x="0"]');
        ok(!has(C(), 'careerStarts'), 'no block left', C().careerStarts);
        sameText(json(), text, 'the exact campaign');
    });
    await t('What can be bought: an emptied shared pool is no pool', () => {
        tool('tables'); M.tables.show('catalogue');
        const i = (C().catalogue || []).findIndex(e => e && !has(e, 'pool'));
        if (i < 0) return skip('a class without a pool', 'none');
        const text = json();
        tbSet(tbControl(i, 'pool'), 'test');
        ok(C().catalogue[i].pool === 'test', 'a pool typed is written');
        tbSet(tbControl(i, 'pool'), '');
        ok(!has(C().catalogue[i], 'pool'), 'emptied, the key goes', C().catalogue[i]);
        M.model.undo(); M.model.undo();
        sameText(json(), text, 'undone: the exact campaign');
    });
    await t('Wing strength at the start: an emptied share is refused, the campaign untouched', () => {
        const unit = tbUnit('ship').id;
        M.model.set(C(), 'startingWingStrength', { [`${unit} named Test ship`]: 0.5 }, 'test');
        tool('tables'); M.tables.show('startingWingStrength');
        const text = json(), depth = M.model.depth();
        M.S.say('');
        tbSet(tbControl(0, 'share'), '');
        ok(json() === text && M.model.depth() === depth && /Above 0, at most 1/.test(said()), 'refused, said', said());
        ok(tbControl(0, 'share').value === '0.5', 'the cell shows the share again', tbControl(0, 'share').value);
    });
    // ---- (P2b: squadron chips) Carrier air wings: a chip a squadron, the line the file's text exactly ----
    const MIDWAY = 'usn_cv_kitty_hawk named Midway CV-41', NIMITZ = 'usn_cvn_nimitz';
    const wingAt = (key, air) => M.tables.rows('airWings').findIndex(r => r.id === key + '|' + air);
    const sqInput = (i, n) => tbGrid().querySelector(`input[data-sq="${n}"][data-r="${i}"]`);
    const wingLine = (key, air) => (C().airWings[key] || {})[air];
    await t('Carrier air wings: Midway\'s unequal F-4Js are two chips; one edited and undone gives back the exact campaign', () => {
        if (wingLine(MIDWAY, 'usn_f-4j') == null) return skip('Midway\'s F-4Js', 'not in this campaign');
        tool('tables'); M.tables.show('airWings');
        const i = wingAt(MIDWAY, 'usn_f-4j'), tr = sqInput(i, 0).closest('tr');
        ok(wingLine(MIDWAY, 'usn_f-4j') === 'Squadron4,11|Squadron14,10', 'the campaign\'s line', wingLine(MIDWAY, 'usn_f-4j'));
        const labels = [...tr.querySelectorAll('.sq > span')].map(s => s.textContent), counts = [...tr.querySelectorAll('input[data-sq]')].map(x => x.value);
        ok(JSON.stringify(labels) === '["Squadron 4","Squadron 14"]' && JSON.stringify(counts) === '["11","10"]', 'a chip a squadron, in the line\'s order', [labels, counts]);
        ok(/2 squadrons, 21 aircraft/.test(tr.textContent) && !/Squadron4,11/.test(tr.textContent) && !tr.querySelector('input[type="text"][data-c="line"]'), 'plain words under them, no line text', tr.querySelector('td.wing').textContent);
        const text = json(), depth = M.model.depth();
        tbSet(sqInput(i, 1), '12');
        ok(wingLine(MIDWAY, 'usn_f-4j') === 'Squadron4,11|Squadron14,12' && M.model.depth() === depth + 1, 'Squadron 14 has 12: one step, the rest of the line as it was', wingLine(MIDWAY, 'usn_f-4j'));
        M.model.undo();
        sameText(json(), text, 'undone: the exact campaign');
        ok(sqInput(wingAt(MIDWAY, 'usn_f-4j'), 1).value === '10', 'the chip shows 10 again');
        M.model.redo();
        ok(wingLine(MIDWAY, 'usn_f-4j') === 'Squadron4,11|Squadron14,12', 'redone: the edit');
        M.model.undo();
        sameText(json(), text, 'and undone again');
        for (const bad of ['0', '-3', '2.5', '']) {
            M.S.say('');
            tbSet(sqInput(i, 0), bad);
            ok(json() === text && M.model.depth() === depth && /whole number above 0/.test(said()) && sqInput(i, 0).value === '11', `"${bad}": refused with the game's reason, the chip as it was`, [said(), sqInput(i, 0).value]);
        }
    });
    await t('Carrier air wings: the last squadron taken off leaves "taken off the carrier", and + squadron adds one back', () => {
        if (wingLine(MIDWAY, 'usn_f-4j') == null || wingLine(NIMITZ, 'usn_fa-18a') == null) return skip('Midway\'s and Nimitz\'s lines', 'not in this campaign');
        tool('tables'); M.tables.show('airWings');
        const text = json(), depth = M.model.depth();
        tbClick(`[data-sqx="1"][data-r="${wingAt(MIDWAY, 'usn_f-4j')}"]`);
        ok(wingLine(MIDWAY, 'usn_f-4j') === 'Squadron4,11', '× takes Squadron 14 off', wingLine(MIDWAY, 'usn_f-4j'));
        tbClick(`[data-sqx="0"][data-r="${wingAt(MIDWAY, 'usn_f-4j')}"]`);
        const i = wingAt(MIDWAY, 'usn_f-4j'), td = tbGrid().querySelector(`[data-sqadd][data-r="${i}"]`).closest('td');
        ok(wingLine(MIDWAY, 'usn_f-4j') === '' && /taken off the carrier/.test(td.textContent) && !td.querySelector('input[data-sq]'), 'the last one off: "" written, the aircraft taken off the carrier', [wingLine(MIDWAY, 'usn_f-4j'), td.textContent]);
        tbClick(`[data-sqadd][data-r="${i}"]`);
        ok(/^Squadron1,\d+$/.test(wingLine(MIDWAY, 'usn_f-4j')) && M.model.depth() === depth + 3, '+ squadron: Squadron 1 back, a step each', wingLine(MIDWAY, 'usn_f-4j'));
        while (M.model.depth() > depth) M.model.undo();
        sameText(json(), text, 'undone: the exact campaign');
        const n = wingAt(NIMITZ, 'usn_fa-18a');
        tbClick(`[data-sqx="1"][data-r="${n}"]`);
        ok(wingLine(NIMITZ, 'usn_fa-18a') === 'Squadron1,21', 'Nimitz\'s Squadron 2 off', wingLine(NIMITZ, 'usn_fa-18a'));
        tbClick(`[data-sqadd][data-r="${wingAt(NIMITZ, 'usn_fa-18a')}"]`);
        sameText(json(), text, 'and added back: the campaign\'s own text');
        while (M.model.depth() > depth) M.model.undo();
        sameText(json(), text, 'both undone: the exact campaign');
    });
    await t('Carrier air wings: + squadron on Nimitz\'s F/A-18s adds Squadron 3 with 21, one step', () => {
        if (wingLine(NIMITZ, 'usn_fa-18a') == null) return skip('Nimitz\'s F/A-18s', 'not in this campaign');
        tool('tables'); M.tables.show('airWings');
        const text = json(), depth = M.model.depth(), i = wingAt(NIMITZ, 'usn_fa-18a');
        tbClick(`[data-sqadd][data-r="${i}"]`);
        ok(wingLine(NIMITZ, 'usn_fa-18a') === 'Squadron1,21|Squadron2,21|Squadron3,21' && M.model.depth() === depth + 1, 'the next squadron, as many as the last', wingLine(NIMITZ, 'usn_fa-18a'));
        const tr = sqInput(wingAt(NIMITZ, 'usn_fa-18a'), 2).closest('tr');
        ok(/3 squadrons, 63 aircraft/.test(tr.textContent), 'the line under the chips', tr.querySelector('td.wing').textContent);
        M.model.undo();
        sameText(json(), text, 'undone: the exact campaign');
    });
    await t('Carrier air wings: a line the chips can\'t hold is shown as written, read-only', () => {
        const unit = tbUnit('ship').id, air = tbUnit('air').id;
        M.model.set(C(), 'airWings', Object.assign({}, C().airWings, { [unit]: { [air]: 'Squadron1,12,Veterans|Default,4' } }), 'test');
        tool('tables'); M.tables.show('airWings');
        const i = wingAt(unit, air), td = tbGrid().querySelector(`tr[data-row="${unit}|${air}"] td.wing`);
        ok(td && /Squadron1,12,Veterans\|Default,4/.test(td.textContent) && /Kept as written/.test(td.textContent) && !td.querySelector('input,button'), 'its text and one line saying so, nothing to type in', td && td.textContent);
        ok(i >= 0 && !M.tables.rows('airWings')[i].bad.line, 'the game reads it: no refusal');
        // ((P2b fix) A count past what int.TryParse reads: the game can't read the line, AirWings.Valid.)
        M.model.set(C(), 'airWings', Object.assign({}, C().airWings, { [unit]: { [air]: 'Squadron1,99999999999' } }), 'test');
        const big = M.tables.rows('airWings')[wingAt(unit, air)];
        ok(big && /can't read this line/.test(big.bad.line || '') && big.squadrons === null, 'a count past an int: the game can\'t read it', big && big.bad);
    });
    await t('Carrier air wings: + squadron adds only the aircraft\'s own squadrons; with both of two on the line, none more', () => {
        // (FlightDeck.LoadAircraftData: Squadron1 to NumberOfSquadrons; the SH-3H's usn_sh-3h_squadrons.ini has 2.)
        const info = M.R.unitInfo('usn_sh-3h');
        if (!info || info.squadrons !== 2) return skip('the SH-3H\'s 2 squadrons', `the host serves ${info && info.squadrons}`);
        const unit = tbUnit('ship').id, air = 'usn_sh-3h';
        M.model.set(C(), 'airWings', Object.assign({}, C().airWings, { [unit]: { [air]: 'Squadron2,8' } }), 'test');
        tool('tables'); M.tables.show('airWings');
        const text = json(), depth = M.model.depth();
        const addAt = () => tbGrid().querySelector(`[data-sqadd][data-r="${wingAt(unit, air)}"]`);
        ok(addAt(), '+ squadron offered: Squadron 1 is not on the line');
        tbClick(`[data-sqadd][data-r="${wingAt(unit, air)}"]`);
        ok(wingLine(unit, air) === 'Squadron2,8|Squadron1,8' && M.model.depth() === depth + 1, 'the lowest of its own not on the line: Squadron 1', wingLine(unit, air));
        const td = tbGrid().querySelector(`tr[data-row="${unit}|${air}"] td.wing`);
        ok(!addAt() && /no other squadron/.test(td.textContent) && M.tables.rows('airWings')[wingAt(unit, air)].nextSquadron() === null, 'both on the line: no third offered, saying so', td.textContent);
        M.model.undo();
        sameText(json(), text, 'undone: the exact campaign');
    });

    await t('Land unit types: a number left out is read as 0, as the game does', () => {
        tool('tables'); M.tables.show('divisionTemplates');
        const i = (C().divisionTemplates || []).findIndex(x => x && x.armour > 0 && x.attack + x.defence > 0);
        if (i < 0) return skip('a land unit type with armour', 'none');
        tbSet(tbControl(i, 'armour'), '');
        const r = M.tables.rows('divisionTemplates')[i];
        ok(!has(C().divisionTemplates[i], 'armour') && !r.bad.armour, 'its key goes, no reason at the cell', r.bad);
    });
    await t('Land unit types: a nation\'s last type stays while a country of it has territorials', () => {
        if (!C().landWar) return skip('territorials', 'no land war');
        const type = M.vocab.divisionTypes[0];
        M.model.set(C(), 'divisionTemplates', (C().divisionTemplates || []).concat([{ nation: 'Testland', type, attack: 1, defence: 1, armour: 0, organisation: 30 }]), 'test');
        M.model.set(C().landWar, 'countries', Object.assign({}, C().landWar.countries, { Testland: { territorials: 2 } }), 'test');
        tool('tables'); M.tables.show('divisionTemplates');
        const text = json(), i = C().divisionTemplates.length - 1;
        M.S.say('');
        tbClick(`[data-x="${i}"]`);
        ok(json() === text && /Testland's territorials/.test(said()), 'refused, saying why', said());
    });
    await t('The enemy\'s groups: the side is shown, not picked', () => {
        tool('tables'); M.tables.show('groupTemplates');
        if (!M.tables.rows('groupTemplates').length) return skip('a group', 'none');
        ok(!tbGrid().querySelector('select[data-c="side"]') && M.tables.rows('groupTemplates')[0].cells.side === M.model.sideName(C().groupTemplates[0].side), 'no choice, the side\'s name', M.tables.rows('groupTemplates')[0].cells.side);
    });
    await t('Ship names for new hulls: a navy\'s spare name in a class\'s list shows the game\'s refusal', () => {
        const h = M.model.hullNames, navy = h && h.extras && Object.values(h.extras).find(k => k && Object.values(k).some(l => (l || []).length));
        if (!navy) return skip('spare names', 'this campaign has none');
        const name = Object.values(navy).find(l => (l || []).length)[0];
        tool('tables'); M.tables.show('hullNames');
        const i = 0, cell = tbControl(i, 'names');
        ok(cell.tagName === 'TEXTAREA', 'the names in a box of their own', cell.tagName);
        tbSet(cell, cell.value + '; ' + name.toUpperCase());
        const r = M.tables.rows('hullNames')[i];
        ok(/spare name/.test(r.bad.names || ''), 'at the cell', r.bad);
    });
    if (hulls && hulls.classes && Object.keys(hulls.classes).length) await t('Quickload gives back the hull names the slot held, and undo the page\'s', async () => {
        testEnv.store.delete(slotKey());
        await M.quick.quicksave(async () => true);
        tool('setup'); setKey('start', `${hulls.year + 1}-06-01T00:00`);
        ok(M.model.hullNames.year === hulls.year + 1, 'the start moved them on');
        const moved = JSON.stringify(M.model.hullNames);
        M.quick.quickload();
        ok(JSON.stringify(M.model.hullNames) === JSON.stringify(hulls) && new Date(C().start).getUTCFullYear() === hulls.year, 'quickloaded: the start and the names of its year');
        M.model.undo();
        ok(JSON.stringify(M.model.hullNames) === moved, 'undone: the names as they were');
        testEnv.store.delete(slotKey());
    });
    // ((P2b fix) What can be bought is read at the page's 1280 px: every number shows its value or placeholder whole, every choice
    // its name whole (a long rank), and the × column's heading stays with its cells when the grid scrolls sideways.)
    await t('What can be bought: numbers and choices are read whole, the × heading stays in sight', () => {
        tool('tables'); M.tables.show('catalogue');
        const g = F.document.createElement('canvas').getContext('2d');
        const textW = (el, s) => { const cs = F.getComputedStyle(el); g.font = `${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`; return g.measureText(s).width; };
        const room = el => { const cs = F.getComputedStyle(el); return el.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight); };
        const cut = [];
        for (const el of tbGrid().querySelectorAll('td.num input')) {
            const s = el.value || el.placeholder;
            // (A number input keeps a spin button's room on the right: 16 px.)
            if (s && room(el) - 16 < textW(el, s)) cut.push(`${el.dataset.c} "${s}" in ${Math.round(room(el))} px`);
        }
        for (const el of tbGrid().querySelectorAll('td.pick select')) {
            const longest = Math.max(...[...el.options].map(o => textW(el, o.textContent)));
            // (A choice keeps its arrow's room on the right: 16 px.)
            if (room(el) - 16 < longest - 1) cut.push(`${el.dataset.c} "${[...el.options].map(o => o.textContent).sort((a, b) => b.length - a.length)[0]}" in ${Math.round(room(el))} px`);
        }
        ok(!cut.length, 'nothing cut', [...new Set(cut)].slice(0, 8));
        const last = tbGrid().querySelector('thead th:last-child'), cs = F.getComputedStyle(last);
        ok(cs.position === 'sticky' && cs.right === '0px', 'the × heading sticks to the right', [cs.position, cs.right]);
    });
    // ((P2b fix) A table opens at its top left, whatever the table before was scrolled to; a wide table keeps its class in sight,
    // and a long class name can be read whole from the box's title.)
    await t('Tables: a table opens at the left, the class column stays in sight', () => {
        tool('tables'); M.tables.show('catalogue');
        const grid = tbGrid();
        grid.scrollLeft = grid.scrollWidth;
        if (grid.scrollLeft === 0) return skip('a catalogue wider than the window', 'it fits');
        const unitTd = grid.querySelector('tbody td.unit:first-child'), unitTh = grid.querySelector('thead th.unit:first-child');
        ok(unitTd && unitTh && F.getComputedStyle(unitTd).position === 'sticky' && F.getComputedStyle(unitTh).position === 'sticky'
            && Math.abs(unitTd.getBoundingClientRect().left - grid.getBoundingClientRect().left) < 3, 'scrolled right, the class column stays at the left',
            unitTd && [F.getComputedStyle(unitTd).position, unitTd.getBoundingClientRect().left, grid.getBoundingClientRect().left]);
        const input = unitTd && unitTd.querySelector('input');
        ok(input && input.title === input.value && input.value, 'the class box\'s title holds its whole name', input && [input.title, input.value]);
        M.tables.show('ends');
        ok(tbGrid().scrollLeft === 0, 'How it ends opens scrolled to the left', tbGrid().scrollLeft);
    });
    await t('Prices: the count line counts own rows of own rows', () => {
        const sold = (C().catalogue || []).find(e => e && !e.ground && has(C().values, e.unit));
        if (sold) { const v = Object.assign({}, C().values); delete v[sold.unit]; M.model.set(C(), 'values', v, 'test'); }
        tool('tables'); M.tables.show('values');
        const rows = M.tables.rows('values'), own = rows.filter(r => r.state !== 'mod').length;
        if (own === rows.length) return skip('a greyed class', 'none');
        ok($p('tbCount').textContent.startsWith(`${own} of ${own} rows`), 'n of n', $p('tbCount').textContent);
    });
    await groupRowTests();
    await basesTablesTests();
    await landWarTablesTests();
    await firstOrderTests();
}

// ==== (Campaign editor 1.1, P2d part 1; the design pagelandwar.html, part A) The enemy's groups: a group opened under its row, its
// leader, nations, weight, coastal tick and ships slot by slot; + ADD A GROUP copies the open one; a change the loader would refuse
// (ValidateGroupTemplates, CD:954-997) is refused with its reason. Hold the Gap's sov_moskva, else the campaign's first group. ====
async function groupRowTests() {
    const R = M.R, list = () => C().groupTemplates || [];
    if (!list().length) return skip('the enemy\'s groups', 'this campaign has none');
    const g0 = list().find(x => x && x.id === 'sov_moskva') || list().find(x => x && (x.slots || []).length > 1) || list()[0], gid = g0.id;
    const gi = () => list().findIndex(x => x && x.id === gid), g = () => list()[gi()];
    const openGroup = () => {
        tool('tables'); M.tables.show('groupTemplates');
        const open = tbGrid().querySelector('tr.grprow [data-grp]');
        if (!open || +open.dataset.r !== gi()) tbClick(`[data-rowopen="${gi()}"]`);
        if (!tbGrid().querySelector('tr.grprow')) throw new Error(`${gid} did not open under its row.`);
    };
    const closeGroups = () => {
        tool('tables'); M.tables.show('groupTemplates');
        const open = tbGrid().querySelector('tr.grprow [data-grp]');
        if (open) tbClick(`[data-rowopen="${open.dataset.r}"]`);
    };
    const el = sel => { const x = tbGrid().querySelector(`tr.grprow ${sel}`); if (!x) throw new Error(`No ${sel} in the open group.`); return x; };
    const k1 = (g0.slots || []).length > 1 ? 1 : 0, cls = gid === 'sov_moskva' ? 'wp_bpk_kresta2' : Object.keys(g0.slots[k1].classes)[0];

    await t(`The enemy's groups: ${gid} opens under its row, with what the game reads of it`, () => {
        closeGroups();
        ok(!tbGrid().querySelector('tr.grprow'), 'closed: no row under it');
        tbClick(`[data-rowopen="${gi()}"]`);
        const row = tbGrid().querySelector('tr.grprow');
        ok(row && tbGrid().querySelector(`tbody tr[data-row="${gi()}"]`).classList.contains('open'), 'its ▸ opens it, the row marked open');
        const slots = g().slots, least = slots.reduce((a, s) => a + s.count[0], 0), most = slots.reduce((a, s) => a + s.count[1], 0);
        const h5 = row.querySelector('h5').textContent;
        ok(h5 === `SHIPS · ${slots.length} SLOT${slots.length === 1 ? '' : 'S'} · ${least} TO ${most} SHIPS`, 'its ships\' line: slots, least to most', h5);
        ok(row.querySelectorAll('.slot').length === slots.length && !row.querySelector('[data-grpx="slot"][data-slot="0"]')
            && (slots.length < 2 || row.querySelector('[data-grpx="slot"][data-slot="1"]')), 'a line per slot, × on all but the first');
        const w = el('input[data-grp="weight"]');
        ok(w.placeholder === String(M.vocab.groupWeight) && w.value === (has(g(), 'weight') ? String(g().weight) : ''), 'how often: blank shows the game\'s', [w.placeholder, w.value]);
        ok(/the slots must be able to make the size/.test(row.querySelector('.hint').textContent) && row.querySelector('.hint').textContent.includes(`AAW ${M.vocab.groupAawLeast}`), 'the grey hint under the slots, with the game\'s numbers');
        ok(el('[data-grptick="coastal"]').classList.contains('on') === !!g().coastal, 'the coastal tick as written');
        tbClick(`[data-rowopen="${gi()}"]`);
        ok(!tbGrid().querySelector('tr.grprow'), 'its ▾ closes it');
        tbGrid().querySelector(`tbody tr[data-row="${gi()}"] td.lab`).click();
        ok(tbGrid().querySelector('tr.grprow'), 'a click on the row away from its controls opens it too');
        ok(F.getComputedStyle(tbGrid().querySelector(`tbody tr[data-row="${gi()}"]`)).cursor === 'pointer', 'its rows show a pointer');
        M.tables.show('ends');
        ok(![...tbGrid().querySelectorAll('tbody tr[data-row]')].some(r => F.getComputedStyle(r).cursor === 'pointer') && !$p('tbAddNote').textContent, 'another table\'s rows do not, and its button has no note');
    });

    await tablePath(`The enemy's groups: a class's weight in ${gid} typed over`, () => {
        openGroup();
        tbSet(el(`input[data-grp="w"][data-slot="${k1}"][data-cls="${cls}"]`), '4');
    }, c => {
        const t1 = c.groupTemplates.find(x => x.id === gid), was = g0.slots[k1].classes;
        ok(t1.slots[k1].classes[cls] === 4 && Object.keys(t1.slots[k1].classes).join() === Object.keys(was).join(), 'the weight written, the classes in their order', t1.slots[k1].classes);
    }, { table: 'groupTemplates' });
    await tablePath(`The enemy's groups: how often ${gid} is picked`, () => {
        openGroup();
        tbSet(el('input[data-grp="weight"]'), '2.5');
    }, c => ok(c.groupTemplates.find(x => x.id === gid).weight === 2.5, 'its weight written'), { table: 'groupTemplates' });
    await tablePath(`The enemy's groups: ${gid}'s leader's name`, () => {
        openGroup();
        tbSet(el('input[data-grp="leader"]'), '{leader} Test Group');
    }, c => ok(c.groupTemplates.find(x => x.id === gid).leader === '{leader} Test Group', 'written'), { table: 'groupTemplates' });
    // ((Part 1) A blank how-often and a blank leader take their keys out (the game's 1; always numbered); a role typed; × on one of a
    // slot's several classes.)
    const withKey = (k, v) => () => { const l = JSON.parse(JSON.stringify(list())); l[gi()][k] = v; M.model.set(C(), 'groupTemplates', l, 'test'); };
    await tablePath(`The enemy's groups: ${gid}'s how often left blank: its key goes`, () => {
        openGroup();
        tbSet(el('input[data-grp="weight"]'), '');
    }, c => ok(!has(c.groupTemplates.find(x => x.id === gid), 'weight'), 'no "weight": the game\'s 1'), { table: 'groupTemplates', setup: withKey('weight', 2) });
    await tablePath(`The enemy's groups: ${gid}'s leader left blank: its key goes`, () => {
        openGroup();
        tbSet(el('input[data-grp="leader"]'), '');
    }, c => ok(!has(c.groupTemplates.find(x => x.id === gid), 'leader'), 'no "leader": always numbered'), { table: 'groupTemplates', setup: has(g0, 'leader') ? undefined : withKey('leader', '{leader} Group') });
    await tablePath(`The enemy's groups: a slot's role in ${gid} typed over`, () => {
        openGroup();
        tbSet(el(`input[data-grp="role"][data-slot="${k1}"]`), 'Test role');
    }, c => {
        const s = c.groupTemplates.find(x => x.id === gid).slots[k1];
        ok(s.role === 'Test role' && JSON.stringify(s.count) === JSON.stringify(g0.slots[k1].count) && JSON.stringify(s.classes) === JSON.stringify(g0.slots[k1].classes), 'the role written, the rest of the slot as it was', s);
    }, { table: 'groupTemplates' });
    const many = g0.slots.findIndex(s => Object.keys(s.classes).length > 1);
    if (many >= 0) await tablePath(`The enemy's groups: × on one of a slot's classes in ${gid}`, () => {
        openGroup();
        tbClick(`tr.grprow [data-grpx="class"][data-slot="${many}"][data-cls="${Object.keys(g0.slots[many].classes)[0]}"]`);
    }, c => {
        const w = c.groupTemplates.find(x => x.id === gid).slots[many].classes, was = Object.keys(g0.slots[many].classes);
        ok(Object.keys(w).join() === was.slice(1).join() && was.slice(1).every(u => w[u] === g0.slots[many].classes[u]), 'that class out, the others and their weights kept', w);
    }, { table: 'groupTemplates' });
    await tablePath(`The enemy's groups: ${gid}'s coastal tick`, () => {
        openGroup();
        tbClick('tr.grprow [data-grptick="coastal"]');
    }, c => {
        const t1 = c.groupTemplates.find(x => x.id === gid);
        ok(g0.coastal ? !has(t1, 'coastal') : t1.coastal === true, g0.coastal ? 'off: its key goes' : 'on: "coastal": true', t1.coastal);
    }, { table: 'groupTemplates' });
    const coastal = list().find(x => x && x.coastal && x.id !== gid);
    if (coastal) await tablePath(`The enemy's groups: a coastal group (${coastal.id}) ticked off: its "coastal" key goes`, () => {
        tool('tables'); M.tables.show('groupTemplates');
        const i = list().indexOf(coastal), open = tbGrid().querySelector('tr.grprow [data-grp]');
        if (!open || +open.dataset.r !== i) tbClick(`[data-rowopen="${i}"]`);
        tbClick('tr.grprow [data-grptick="coastal"]');
    }, c => ok(!has(c.groupTemplates.find(x => x.id === coastal.id), 'coastal'), 'its key out'), { table: 'groupTemplates' });

    await t(`The enemy's groups: "+ class" offers only the classes ${gid}'s side has (CD:979-980)`, () => {
        openGroup();
        const side = g().side, mine = R.groupClasses(side), slot = g().slots[0];
        const offered = [...el('select[data-grp="class"][data-slot="0"]').options].map(o => o.value).filter(Boolean);
        const want = [...mine].filter(u => !has(slot.classes, u));
        ok(offered.length === want.length && offered.every(u => mine.has(u) && !has(slot.classes, u)), 'the side\'s classes not in the slot, and only those', [offered.length, want.length]);
        const other = (C().sides || []).find(s => s.id !== side), theirs = other ? [...R.groupClasses(other.id)].find(u => !mine.has(u)) : null;
        if (theirs) ok(!offered.includes(theirs), `none of ${other.name}'s`, theirs);
    });
    const firstNew = () => [...R.groupClasses(g0.side)].find(u => !has(g0.slots[0].classes, u));
    if (firstNew()) await tablePath(`The enemy's groups: a class added to ${gid}'s first slot, weight 1`, () => {
        openGroup();
        tbSet(el('select[data-grp="class"][data-slot="0"]'), firstNew());
    }, c => {
        const s0 = c.groupTemplates.find(x => x.id === gid).slots[0];
        ok(s0.classes[firstNew()] === 1 && Object.keys(s0.classes).slice(-1)[0] === firstNew(), 'at the end of the slot\'s classes, weight 1', s0.classes);
    }, { table: 'groupTemplates' });
    await tablePath(`The enemy's groups: + SLOT in ${gid}`, () => {
        openGroup();
        tbClick('tr.grprow [data-grpadd]');
    }, c => {
        const s = c.groupTemplates.find(x => x.id === gid).slots, last = s[s.length - 1], prev = g0.slots[g0.slots.length - 1];
        ok(s.length === g0.slots.length + 1 && last.role === '' && JSON.stringify(last.count) === '[0,1]' && Object.keys(last.classes).length === 1
            && last.classes[Object.keys(last.classes)[0]] === 1 && R.groupClasses(g0.side).has(Object.keys(last.classes)[0])
            && (!R.groupClasses(g0.side).has(Object.keys(prev.classes)[0]) || has(last.classes, Object.keys(prev.classes)[0])), 'a slot of 0 to 1, drawing from the last slot\'s class', last);
    }, { table: 'groupTemplates' });
    if (g0.slots.length > 1 && g0.slots.slice(0, -1).reduce((a, s) => a + s.count[1], 0) >= g0.size[0]) await tablePath(`The enemy's groups: a slot of ${gid} taken out`, () => {
        openGroup();
        // (The last slot: taking it keeps the sums making the size on the shipped groups; one that would not is refused below.)
        tbClick(`tr.grprow [data-grpx="slot"][data-slot="${g0.slots.length - 1}"]`);
    }, c => ok(c.groupTemplates.find(x => x.id === gid).slots.length === g0.slots.length - 1, 'one slot fewer'), { table: 'groupTemplates' });
    await tablePath(`The enemy's groups: + ADD A GROUP copies ${gid}`, () => {
        openGroup();
        ok($p('tbAdd').textContent === '+ ADD A GROUP', 'the button says so', $p('tbAdd').textContent);
        ok($p('tbAddNote').textContent === 'a copy of the open group, named "… (copy)"' && F.getComputedStyle($p('tbAddNote')).display !== 'none', 'and the grey note beside it says what it makes', $p('tbAddNote').textContent);
        $p('tbAdd').click();
    }, c => {
        const l = c.groupTemplates, copy = l[l.length - 1];
        ok(l.length === JSON.parse(baseline).groupTemplates.length + 1 && copy.id !== gid && l.filter(x => x.id === copy.id).length === 1, 'one group more at the end, an id of its own', copy.id);
        ok(copy.name === `${g0.name} (copy)`, 'named "<name> (copy)"', copy.name);
        const a = Object.assign({}, copy), b = Object.assign({}, g0);
        delete a.id; delete a.name; delete b.id; delete b.name;
        ok(JSON.stringify(a) === JSON.stringify(b), 'the rest as the group copied');
        const open = tbGrid().querySelector('tr.grprow [data-grp]');
        ok(open && +open.dataset.r === l.length - 1, 'the copy opened under its row');
    }, { table: 'groupTemplates' });
    await refused('The enemy\'s groups: + ADD A GROUP with no group open', () => { closeGroups(); $p('tbAdd').click(); }, 'Open a group first');

    // (A refusal per mirrored rule; each leaves the campaign and its undo as they were, and says the loader's reason.)
    const set = (sel, v) => () => { openGroup(); tbSet(el(sel), v); };
    await refused('The enemy\'s groups: a name without its number ({n} or {nth}) (CD:968-969)', () => { openGroup(); tbSet(tbControl(gi(), 'name'), 'Test group'); }, 'Its number in the name: {n} or {nth}.');
    await refused('The enemy\'s groups: a leader\'s name without {leader} (CD:968-969)', set('input[data-grp="leader"]', 'Admiral Test'), 'A leader\'s name holds {leader}');
    if ((g0.nations || []).length === 1) await refused('The enemy\'s groups: its last nation taken out (CD:963-964)', () => { openGroup(); tbClick('tr.grprow [data-grpx="nation"]'); }, 'At least one nation');
    await refused('The enemy\'s groups: how often 0 (CD:972-973)', set('input[data-grp="weight"]', '0'), 'Above 0');
    await refused('The enemy\'s groups: fewer than 1 ship (CD:970-971)', () => { openGroup(); tbSet(tbControl(gi(), 'least'), '0'); }, 'At least 1 ship, and no more than the most.');
    await refused('The enemy\'s groups: more ships least than most (CD:970-971)', () => { openGroup(); tbSet(tbControl(gi(), 'least'), String(g0.size[1] + 1)); }, 'At least 1 ship, and no more than the most.');
    await refused('The enemy\'s groups: a slot\'s least above its most (CD:982-983)', set(`input[data-grp="least"][data-slot="${k1}"]`, String(g0.slots[k1].count[1] + 1)), 'At least 0, no more than the most');
    await refused('The enemy\'s groups: a slot\'s most of 0 (CD:982-983)', set(`input[data-grp="most"][data-slot="${k1}"]`, '0'), 'At least 0, no more than the most');
    await refused('The enemy\'s groups: the first slot\'s least 0 (CD:989-990)', set('input[data-grp="least"][data-slot="0"]', '0'), 'The first slot is the group\'s core');
    await refused('The enemy\'s groups: a class weighted 0 (CD:984-985)', set(`input[data-grp="w"][data-slot="${k1}"][data-cls="${cls}"]`, '0'), 'At least one class, each weighted above 0.');
    await refused('The enemy\'s groups: a class weight left blank', set(`input[data-grp="w"][data-slot="${k1}"][data-cls="${cls}"]`, ''), 'A class\'s weight is a number above 0.');
    const lone = g0.slots.findIndex(s => Object.keys(s.classes).length === 1);
    if (lone >= 0) await refused('The enemy\'s groups: a slot\'s last class taken out (CD:984-985)', () => { openGroup(); tbClick(`tr.grprow [data-grpx="class"][data-slot="${lone}"]`); }, 'At least one class, each weighted above 0.');
    // (The slots' sums: the last slot raised to more ships than the group's most, in two edits; the second is refused.)
    await t('The enemy\'s groups: slots that can\'t make the size are refused (CD:991-992)', () => {
        openGroup();
        const k = g0.slots.length - 1, big = g0.size[1] + 1;
        tbSet(el(`input[data-grp="most"][data-slot="${k}"]`), String(big));
        ok(g().slots[k].count[1] === big, 'the slot\'s most raised: taken', said());
        const before = json(), depth = M.model.depth();
        M.S.say('');
        tbSet(el(`input[data-grp="least"][data-slot="${k}"]`), String(big));
        ok(json() === before && M.model.depth() === depth && /Its slots can't make its number of ships/.test(said()), 'its least to match: refused, saying why', said());
    });
    await t('The enemy\'s groups: a problem the group had stays shown, and other edits still go through', () => {
        // (A group written with a slot's class its side has not (CD:986-987): shown at its slot, a weight edit elsewhere still taken.)
        const l = JSON.parse(JSON.stringify(list())), i = gi();
        l[i].slots[0].classes = Object.assign({}, l[i].slots[0].classes, { not_a_class_xx: 1 });
        M.model.set(C(), 'groupTemplates', l, 'test');
        openGroup();
        ok([...tbGrid().querySelectorAll('tr.grprow small.bad')].some(x => /not a class/.test(x.textContent)), 'shown in the open group');
        tbSet(el(`input[data-grp="w"][data-slot="${k1}"][data-cls="${cls}"]`), '5');
        ok(g().slots[k1].classes[cls] === 5, 'a weight typed elsewhere still taken', said());
    });
}

// ==== (Campaign editor 1.1, P2d part 2; the design pagelandwar.html, part B) THE BASES: Defenders, the Defences shop, Garrison size and
// Landing ships, the campaign's "ground" block. The loader checks none of these keys: nothing is refused but what the file can't hold (a blank
// count); a unit the game lacks is marked, as the host warns (EditorCampaigns.cs:151-153). ====
async function basesTablesTests() {
    const G = () => C().ground || {}, rowIx = (id, key) => M.tables.rows(id).findIndex(r => r.id === key);
    const show = id => { tool('tables'); M.tables.show(id); };
    const sideNations = () => [...new Set(C().sides.flatMap(s => s.nations || []))];
    const union = () => { const out = []; for (const k of ['garrisons', 'airDefence', 'troops']) for (const n of Object.keys(G()[k] || {})) if (!out.includes(n)) out.push(n); return out; };
    if (!C().ground) return skip('the bases\' tables', 'this campaign has no "ground" block');

    await t('the list has THE BASES with its four tables, before THE LAND WAR with Settings, Countries and Key cities first', () => {
        show('defenders');
        const heads = [...$p('tbList').querySelectorAll('h4')].map(h => h.textContent.toUpperCase()), names = [...$p('tbList').querySelectorAll('.row[data-t]')].map(r => r.dataset.t);
        ok(heads.indexOf('THE BASES') >= 0 && heads.indexOf('THE BASES') === heads.indexOf('THE LAND WAR') - 1, 'THE BASES just before THE LAND WAR', heads);
        const at = names.indexOf('defenders');
        ok(names.slice(at, at + 4).join() === 'defenders,defences,garrisonSize,lift', 'Defenders, Defences shop, Garrison size, Landing ships', names.slice(at, at + 4));
        ok(names.slice(at + 4, at + 8).join() === 'landSettings,countries,keyCities,divisionTemplates', 'then Settings, Countries, Key cities, Land unit types', names.slice(at + 4, at + 8));
        const counts = Object.fromEntries([...$p('tbList').querySelectorAll('.row[data-t]')].map(r => [r.dataset.t, r.querySelector('small').textContent]));
        ok(counts.defenders === String(union().length) && counts.lift === String(Object.keys(G().lift || {}).length) && counts.garrisonSize === String(Object.keys(G().garrisonSize || {}).length),
            'their counts: nations, written sizes, classes', counts);
    });

    // ---- Defenders ----
    await t('Defenders: a row a nation of the three lists, the units as the game names them, in the file\'s order', () => {
        show('defenders');
        const rows = M.tables.rows('defenders'), n0 = union()[0];
        ok(rows.length === union().length && rows.every((r, i) => r.id === union()[i]), 'a row a nation, the file\'s order', rows.map(r => r.id).slice(0, 5));
        const chips = [...tbGrid().querySelectorAll('[data-r="0"][data-c="troops"][data-chipx]')].map(i => i.dataset.chipx);
        ok(JSON.stringify(chips) === JSON.stringify((G().troops || {})[n0] || []), `${n0}'s troops in order`, chips);
        const first = tbGrid().querySelector('tbody tr[data-row] .chip');
        ok(first && first.textContent.replace('×', '') === M.tables.rows('defenders')[0].cells.garrisons.concat(rows[0].cells.airDefence, rows[0].cells.troops).map(s => { const p = M.R.parseUnit(s); return (M.R.unitInfo(p.id) || {}).name || p.id; })[0],
            'a chip says the game\'s name', first && first.textContent);
        ok([...tbGrid().querySelectorAll('th')].map(th => th.textContent).slice(0, 4).join('|') === 'Nation|Coast guns and missile sites|SAM sites|Troops', 'the design page\'s columns');
    });
    const n0 = union()[0], newTroop = () => tbUnit('land', id => ((G().troops || {})[n0] || []).includes(id));
    if (newTroop()) await tablePath(`Defenders: a unit added to ${n0}'s troops`, () => {
        show('defenders');
        tbSet(tbGrid().querySelector(`[data-r="${rowIx('defenders', n0)}"][data-c="troops"][data-addchip]`), newTroop().id);
    }, j => { const was = JSON.parse(baseline).ground.troops[n0], now = j.ground.troops[n0]; ok(now.length === was.length + 1 && now.slice(0, -1).join() === was.join(), 'at the end, the rest as they were', now); }, { table: 'defenders' });
    await tablePath(`Defenders: ${n0}'s row taken out: out of all three lists, one step`, () => { show('defenders'); tbClick(`[data-x="${rowIx('defenders', n0)}"]`); },
        j => ok(['garrisons', 'airDefence', 'troops'].every(k => !has(j.ground[k] || {}, n0)), 'in none of them'), { table: 'defenders' });
    // (A nation of the sides with no list; one is taken out first where the campaign lists every nation.)
    await t('Defenders: a new nation\'s row is written with its first unit, and its row out gives the exact campaign', () => {
        let n = sideNations().find(x => !union().includes(x));
        if (!n) { n = union()[union().length - 1]; for (const k of ['garrisons', 'airDefence', 'troops']) if (has(G()[k] || {}, n)) { const d = Object.assign({}, G()[k]); delete d[n]; M.model.set(G(), k, d, 'test'); } }
        show('defenders');
        const text = json(), depth = M.model.depth();
        $p('tbAdd').click();
        const pickN = tbGrid().querySelector('tr.draft [data-c="nation"]');
        ok(pickN && [...pickN.options].map(o => o.value).filter(Boolean).every(v => sideNations().includes(v) && !union().includes(v)), 'the sides\' nations without a row are offered', pickN && [...pickN.options].map(o => o.value));
        tbSet(pickN, n);
        ok(json() === text && M.model.depth() === depth, 'picked: nothing written yet');
        const i = rowIx('defenders', n);
        ok(i >= 0 && /written with its first unit/.test(tbGrid().querySelector(`tbody tr[data-row="${n}"]`).textContent), 'its row, saying so', i);
        tbSet(tbGrid().querySelector(`[data-r="${i}"][data-c="airDefence"][data-addchip]`), tbUnit('land').id);
        ok(M.model.depth() === depth + 1 && JSON.stringify(G().airDefence[n]) === JSON.stringify([tbUnit('land').id]) && Object.keys(G().airDefence).slice(-1)[0] === n, 'one step: its SAM sites, at the end', G().airDefence[n]);
        tbClick(`[data-x="${rowIx('defenders', n)}"]`);
        ok(M.model.depth() === depth + 2, 'its row out: one step');
        sameText(json(), text, 'the exact campaign');
    });
    await t('Defenders: a unit the game lacks is marked, as the host warns', () => {
        const d = JSON.parse(JSON.stringify(G().troops)); d[n0] = (d[n0] || []).concat(['no_such_land_unit']);
        M.model.set(G(), 'troops', d, 'test');
        show('defenders');
        const chip = [...tbGrid().querySelectorAll('.chip')].find(c => c.textContent.startsWith('no_such_land_unit'));
        ok(chip && chip.classList.contains('badchip') && /Not in the game's list of units/.test(chip.title), 'marked, the reason as its tooltip', chip && chip.outerHTML);
        ok([...tbGrid().querySelectorAll('.chip.badchip')].every(c => c.textContent.startsWith('no_such_land_unit')), 'the game\'s own units not');
    });

    // ---- Defences shop ----
    const shopN = () => M.tables.rows('defences').length ? $p('tbPick').value : null;
    await t('Defences shop: its nation beside the title with its offers, the game\'s seven tiers with their price and days', () => {
        show('defences');
        const pick = $p('tbPick'), n = pick.value, offers = (G().defences || {})[n] || [];
        ok(F.getComputedStyle(pick).display !== 'none' && n === Object.keys(G().defences || {})[0], 'the first nation with offers', n);
        ok($p('tbPickNote').textContent === `${offers.length} offer${offers.length === 1 ? '' : 's'}`, 'its count beside it', $p('tbPickNote').textContent);
        ok(M.tables.rows('defences').length === offers.length, 'a row an offer');
        const s = tbControl(0, 'tier'), opts = [...s.options].map(o => o.textContent);
        ok(opts.length === 7 && opts.every((o, k) => o.startsWith(M.vocab.defenceTiers[k].id + ' · ')), 'seven tiers', opts);
        const long = M.vocab.defenceTiers.find(x => x.id === 'long'), aa = M.vocab.defenceTiers.find(x => x.id === 'aa');
        ok(opts.includes(`long · ${long.points} pts, ${long.days} days`) && opts.includes(`aa · ${aa.points} pts, ${aa.days} day${aa.days === 1 ? '' : 's'}`), 'with the game\'s price and days', opts);
        ok(/prices an unknown one at 40 points, 3 days: the editor offers only the seven/.test($p('tbWhere').textContent), 'the grey line: the game\'s seven, the default for any other word');
        M.tables.show('ends');
        ok(F.getComputedStyle($p('tbPick')).display === 'none' && !$p('tbPickNote').textContent, 'not on another table');
    });
    await tablePath('Defences shop: an offer\'s tier changed', () => { show('defences'); tbSet(tbControl(0, 'tier'), (G().defences[shopN()][0].tier === 'radar' ? 'aa' : 'radar')); },
        j => { const o = j.ground.defences[Object.keys(j.ground.defences)[0]][0], was = JSON.parse(baseline).ground.defences[Object.keys(j.ground.defences)[0]][0]; ok(o.tier === (was.tier === 'radar' ? 'aa' : 'radar') && Object.keys(o).join() === Object.keys(was).join(), 'written, its keys in order', o); }, { table: 'defences' });
    await t('Defences shop: a tier the game doesn\'t know is shown as written, kept by other edits, and undo gives the exact text', () => {
        const n = Object.keys(G().defences)[0], d = JSON.parse(JSON.stringify(G().defences)); d[n][0].tier = 'mystery';
        M.model.set(G(), 'defences', d, 'test');
        show('defences');
        const s = tbControl(0, 'tier');
        ok(s.value === 'mystery' && s.options[s.selectedIndex].textContent === `mystery · ${M.vocab.defenceTierElse.points} pts, ${M.vocab.defenceTierElse.days} days`, 'as written, with the price the game gives it', s.options[s.selectedIndex].textContent);
        const text = json();
        tbSet(tbControl(0, 'name'), 'Renamed offer');
        ok(G().defences[n][0].tier === 'mystery' && G().defences[n][0].name === 'Renamed offer', 'its name typed over, the tier kept');
        M.model.undo();
        sameText(json(), text, 'undo: the exact text');
    });
    await t('Defences shop: another nation picked shows its offers', () => {
        show('defences');
        const other = Object.keys(G().defences)[1];
        if (!other) return skip('another nation\'s offers', 'one nation');
        tbSet($p('tbPick'), other);
        ok(M.tables.rows('defences').length === G().defences[other].length && tbControl(0, 'name').value === G().defences[other][0].name, `${other}'s offers`);
        ok($p('tbPickNote').textContent.startsWith(String(G().defences[other].length)), 'its count');
    });
    await t('Defences shop: a nation with no offers gets its list with its first, and loses it with its last (exact text)', () => {
        let n = sideNations().find(x => !has(G().defences, x));
        if (!n) { n = Object.keys(G().defences).slice(-1)[0]; const d = Object.assign({}, G().defences); delete d[n]; M.model.set(G(), 'defences', d, 'test'); }
        show('defences');
        tbSet($p('tbPick'), n);
        ok(!M.tables.rows('defences').length && $p('tbPickNote').textContent === '0 offers', 'none, 0 offers');
        const text = json();
        $p('tbAdd').click();
        tbSet(tbGrid().querySelector('tr.draft [data-c="unit"]'), tbUnit('land').id);
        tbSet(tbGrid().querySelector('tr.draft [data-c="tier"]'), 'hawk');
        const o = (G().defences[n] || [])[0];
        ok(o && o.unit === tbUnit('land').id && o.tier === 'hawk' && o.name === (tbUnit('land').name || tbUnit('land').id) && Object.keys(G().defences).slice(-1)[0] === n, 'its list at the end: the unit, its game name, the tier', o);
        tbClick('[data-x="0"]');
        sameText(json(), text, 'its last offer out: the exact text');
    });

    // ---- (Part 2) ----
    await t('Defenders and Garrison size: the grey lines say the guns, missile sites and SAM sites are set once at the start, the troops in every battle', () => {
        show('defenders');
        const w = $p('tbWhere').textContent;
        ok(/Coast guns, missile sites and SAM sites: each base's set, made once when the campaign starts/.test(w) && /only purchases and losses change it, and a base taken has none/.test(w) && /Troops: as many as Garrison size gives its kind, in every battle\./.test(w), 'Defenders', w);
        ok(!/whatever its stocks/.test(w), 'no claim of every battle for the set');
        show('garrisonSize');
        ok(/the SAM sites once, in its set made when the campaign starts; the troops in every battle/.test($p('tbWhere').textContent) && !/whatever its stocks/.test($p('tbWhere').textContent), 'Garrison size', $p('tbWhere').textContent);
    });
    await t('Defenders: the add field is the small "+" on the chips\' line, wide to type in once clicked', () => {
        show('defenders');
        const i = M.tables.rows('defenders').findIndex(r => r.cells.garrisons.length === 1);
        if (i < 0) return skip('the "+" beside one chip', 'no nation with one coast gun or missile site');
        const add = tbGrid().querySelector(`[data-r="${i}"][data-c="garrisons"][data-addchip]`), chip = add.parentElement.querySelector('.chip');
        ok(add.classList.contains('plus') && add.placeholder === '+' && add.offsetWidth <= 30, 'small', add.offsetWidth);
        ok(Math.abs(add.getBoundingClientRect().top - chip.getBoundingClientRect().top) < 6, 'on the chip\'s line');
        ok(add.getAttribute('list') === 'tbLand' && $p('tbLand').options.length > 0, 'it still picks from the game\'s land units');
        // (Focus can't be given to a page in a hidden pane: the rule that widens it is read instead.)
        const rule = [...F.document.styleSheets].flatMap(s => { try { return [...s.cssRules]; } catch { return []; } }).find(x => x.selectorText === '#tbGrid .chipadd.plus:focus');
        ok(rule && parseFloat(rule.style.width) >= 120, 'wide once clicked', rule && rule.cssText);
    });
    await t('Defenders: no + ADD A ROW once every nation of the sides has its row', () => {
        show('defenders');
        const text = json(), depth = M.model.depth(), left = sideNations().filter(n => !union().includes(n));
        if (left.length) {
            ok(F.getComputedStyle($p('tbAdd')).display !== 'none', 'there while a nation is left');
            M.model.batch('test', () => { const d = Object.assign({}, G().troops); for (const n of left) d[n] = [tbUnit('land').id]; M.model.set(G(), 'troops', d, 'test'); });
        }
        show('defenders');
        ok(F.getComputedStyle($p('tbAdd')).display === 'none', 'gone when none is left');
        while (M.model.depth() > depth) M.model.undo();
        ok(json() === text, 'undone');
    });
    const shop0 = () => G().defences[Object.keys(G().defences)[0]];
    // (The shop on its first nation: the picker keeps the one chosen last.)
    const showShop = () => { show('defences'); tbSet($p('tbPick'), Object.keys(G().defences)[0]); };
    await t('Defences shop: a name\'s blank shows the name the game gives the offer (the unit\'s shop name, else its own)', () => {
        showShop();
        const o = shop0()[0], named = {};
        for (const l of Object.values(G().defences)) for (const x of l) if (x.name != null) named[x.unit] = x.name;
        ok(tbControl(0, 'name').placeholder === (has(named, o.unit) ? named[o.unit] : M.R.unitInfo(o.unit).name), 'its placeholder', tbControl(0, 'name').placeholder);
    });
    await tablePath('Defences shop: a name emptied: its key out, kept emptiable (the loader takes it)', () => { showShop(); tbSet(tbControl(0, 'name'), ''); },
        j => { const o = j.ground.defences[Object.keys(j.ground.defences)[0]][0]; ok(!has(o, 'name') && !said(), 'no "name", nothing refused', o); ok(tbControl(0, 'name').placeholder.length > 0, 'its blank shows the game\'s name'); }, { table: 'defences' });
    await refused('Defences shop: an offer\'s unit emptied (a land unit)', () => { showShop(); tbSet(tbControl(0, 'unit'), ''); }, 'It needs a unit.');
    await t('a refusal in the Tables window is said where it can be read: the status line over the dim, the window above it', () => {
        showShop();
        M.S.say('');
        tbSet(tbControl(0, 'unit'), '');
        const w = $p('where'), r = w.getBoundingClientRect(), x = r.left + Math.min(60, r.width / 2), y = r.top + r.height / 2;
        const hit = F.document.elementFromPoint(x, y);
        ok(said() === 'It needs a unit.' && hit && (hit === w || w.contains(hit)), 'the line is on top where it is said', hit && (hit.id || hit.className));
        ok($p('tables').getBoundingClientRect().bottom <= $p('bottom').getBoundingClientRect().top + 0.5, 'the window ends above the bottom bar', [$p('tables').getBoundingClientRect().bottom, $p('bottom').getBoundingClientRect().top]);
        tool('setup');
        ok(F.getComputedStyle(w).zIndex === 'auto', 'the line back in its place when the window is shut');
    });

    // ---- Garrison size ----
    const sizes = () => G().garrisonSize || {};
    await t('Garrison size: the base kinds in plain words, a depot row by its side, the game\'s numbers in the grey line', () => {
        show('garrisonSize');
        const rows = M.tables.rows('garrisonSize'), labels = rows.map(r => r.cells.kind);
        ok(labels.slice(0, 3).join('|') === 'Naval base|Port|Air base', 'the three kinds first', labels);
        if (has(sizes(), 'Depot:red')) ok(labels.includes(`Depot, ${M.model.sideName('red').split(/[ /]/)[0]} side's`), 'a side\'s depot row in words', labels);
        const g = M.vocab.garrisonSizes;
        ok($p('tbWhere').textContent.includes(`The game's: naval base ${g.NavalBase.airDefence} and ${g.NavalBase.troops}, port ${g.Port.airDefence} and ${g.Port.troops}, air base ${g.AirBase.airDefence} and ${g.AirBase.troops}.`), 'the game\'s three', $p('tbWhere').textContent);
    });
    const dropKind = k => () => { const d = Object.assign({}, sizes()); delete d[k]; M.model.set(G(), 'garrisonSize', d, 'test'); };
    await t('Garrison size: a kind the campaign doesn\'t write is grey, the game\'s numbers its blanks', () => {
        dropKind('Port')();
        show('garrisonSize');
        const i = rowIx('garrisonSize', 'Port'), r = M.tables.rows('garrisonSize')[i], g = M.vocab.garrisonSizes.Port;
        ok(r.state === 'mod' && tbControl(i, 'airDefence').placeholder === String(g.airDefence) && tbControl(i, 'troops').placeholder === String(g.troops) && !tbControl(i, 'troops').value, 'grey, the game\'s numbers shown through');
        ok(!tbGrid().querySelector(`[data-x="${i}"]`), 'no × on it');
    });
    await tablePath('Garrison size: a number typed into a grey kind writes it with the game\'s other number', () => { show('garrisonSize'); tbSet(tbControl(rowIx('garrisonSize', 'Port'), 'airDefence'), '4'); },
        j => ok(JSON.stringify(j.ground.garrisonSize.Port) === `{"airDefence":4,"troops":${M.vocab.garrisonSizes.Port.troops}}`, 'both numbers', j.ground.garrisonSize.Port), { table: 'garrisonSize', setup: dropKind('Port') });
    await tablePath('Garrison size: × on a written kind gives the game\'s back', () => { show('garrisonSize'); tbClick(`[data-x="${rowIx('garrisonSize', 'NavalBase')}"]`); },
        j => ok(!has(j.ground.garrisonSize || {}, 'NavalBase'), 'its key out'), { table: 'garrisonSize' });
    await t('Garrison size: a depot row is offered for each side and for any depot', () => {
        show('garrisonSize');
        $p('tbAdd').click();
        const opts = [...tbGrid().querySelector('tr.draft [data-c="kind"]').options].map(o => o.value).filter(Boolean);
        const want = ['Depot'].concat(C().sides.map(s => 'Depot:' + s.id)).filter(k => !has(sizes(), k));
        ok(JSON.stringify(opts) === JSON.stringify(want), 'those not written', opts);
    });

    // ---- Landing ships ----
    await t('Landing ships: a row a class, its game name, its battalions', () => {
        show('lift');
        const rows = M.tables.rows('lift'), lift = G().lift || {};
        ok(rows.length === Object.keys(lift).length && rows.every(r => lift[r.cells.unit] === r.cells.battalions), 'as written');
        const u = Object.keys(lift)[0];
        if (u && M.R.unitInfo(u)) ok(tbControl(0, 'unit').value === M.R.unitInfo(u).name, 'the game\'s name', tbControl(0, 'unit').value);
    });
    if (Object.keys(G().lift || {}).length) await refused('Landing ships: battalions left blank (the file\'s whole number)', () => { show('lift'); tbSet(tbControl(0, 'battalions'), ''); }, 'It needs its battalions');
}

// ==== (Campaign editor 1.1, P2d part 2; the design pagelandwar.html, part C) THE LAND WAR: Settings, Countries and Key cities. Every
// refusal is the loader's (ValidateFronts, CD:1110-1136; key cities CD:1272-1277); the Check is asked on one of each kind. ====
async function landWarTablesTests() {
    const W = () => C().landWar || {}, rowIx = (id, key) => M.tables.rows(id).findIndex(r => r.id === key);
    const show = id => { tool('tables'); M.tables.show(id); };
    if (!C().landWar) return skip('the land war\'s tables', 'no land war');
    const S0 = M.vocab.landWarSettings, short = id => M.model.sideName(id).split(/[ /]/)[0];
    const checkRefuses = async (change, re) => {
        const c = JSON.parse(json()); change(c);
        const answer = (await host('/api/check?folder=' + encodeURIComponent(M.model.folder), JSON.stringify(c))).json;
        ok(answer && !answer.ok && answer.errors.some(e => re.test(e.text)), `and the game's check refuses it too (${re})`, answer && answer.errors && answer.errors.map(e => e.text).slice(0, 3));
    };

    // ---- Settings ----
    await t('Settings: the pocket, the garrison and each side\'s land supply, the game\'s ranges and numbers in the grey line', () => {
        show('landSettings');
        const rows = M.tables.rows('landSettings'), labels = rows.map(r => r.cells.label);
        ok(labels[0] === 'Pocket round a base taken at the start' && labels[1] === 'Garrison in each cell' && C().sides.every(s => labels.includes(`Land supply, ${short(s.id)} side`)), 'its rows', labels);
        ok(rows[0].under.label === `km · 0-${S0.pocketKmMost} · the game's: ${S0.pocketKm}` && rows[1].under.label === `defence · 0 or more · the game's: ${S0.garrison}`, 'the grey lines', [rows[0].under.label, rows[1].under.label]);
        ok(tbControl(0, 'value').value === (has(W(), 'pocketKm') ? String(W().pocketKm) : '') && tbControl(0, 'value').placeholder === String(S0.pocketKm), 'as written, the game\'s as its blank');
    });
    const supplySide = Object.keys(W().landSupply || {})[0];
    if (supplySide) await tablePath(`Settings: ${supplySide}'s land supply emptied: its entry goes`, () => { show('landSettings'); tbSet(tbControl(rowIx('landSettings', 'supply.' + supplySide), 'value'), ''); },
        j => ok(!has(j.landWar.landSupply || {}, supplySide), 'its key out', j.landWar.landSupply), { table: 'landSettings' });
    await tablePath('Settings: the pocket left blank takes the game\'s', () => { show('landSettings'); tbSet(tbControl(0, 'value'), ''); }, j => ok(!has(j.landWar, 'pocketKm'), 'no "pocketKm"'),
        { table: 'landSettings', setup: has(W(), 'pocketKm') ? undefined : () => M.model.set(W(), 'pocketKm', 40, 'test') });
    await refused('Settings: a pocket above 300 km (CD:1110-1111)', () => { show('landSettings'); tbSet(tbControl(0, 'value'), String(S0.pocketKmMost + 1)); }, `0 to ${S0.pocketKmMost} km.`);
    await refused('Settings: a garrison below 0 (CD:1110-1111)', () => { show('landSettings'); tbSet(tbControl(1, 'value'), '-1'); }, '0 or more.');
    await refused('Settings: a land supply above 1 (CD:1112-1114)', () => { show('landSettings'); tbSet(tbControl(2, 'value'), '1.5'); }, 'A share, 0 to 1.');
    await t('Settings: the game\'s check refuses the same pocket', () => checkRefuses(c => { c.landWar.pocketKm = S0.pocketKmMost + 1; }, /pocketKm/));

    // ---- Countries ----
    const lands = () => Object.entries(C().landNations || {}).filter(([, s]) => s !== 'neutral').map(([c]) => c);
    const own = () => W().countries || {};
    await t('Countries: a row a side\'s land, the file\'s entries as written, the columns as drawn', () => {
        show('countries');
        const rows = M.tables.rows('countries');
        ok(lands().every(c => rows.some(r => r.id === c)) && rows.every(r => lands().includes(r.id) || has(own(), r.id)), 'every land, nothing else', rows.length);
        ok([...tbGrid().querySelectorAll('th')].map(th => th.textContent).slice(0, 9).join('|') === 'Country|Its units|Held at start|Land sup.|Island sup.|Garrison|Tempo|Territ.|Supply from', 'the columns', [...tbGrid().querySelectorAll('th')].map(th => th.textContent));
        const name = Object.keys(own()).find(c => own()[c].landSupply != null), i = rowIx('countries', name);
        if (name) ok(tbControl(i, 'landSupply').value === String(own()[name].landSupply), `${name}'s land supply`);
    });
    // (Supply from: "its capital" only for a country with a key city of tier capital on its ground, LandFronts.cs:222-224; else none, grey.)
    // (A front's city with no tier goes by its weight: 4 or more a capital, CD:1511, 1518.)
    const capitalsIn = () => new Set(M.model.index().cities.filter(k => k.tier === 'capital' || (!['capital', 'major', 'minor'].includes(k.tier) && k.weight >= 4)).map(k => M.L.countryAt(k.lat, k.lon)).filter(Boolean));
    const supplyWords = name => { const cap = capitalsIn().has(name), n = ((own()[name] || {}).supplyFrom || []).length, pl = `${n} place${n === 1 ? '' : 's'}`; return cap && n ? `capital, ${pl}` : cap ? 'its capital' : n ? pl : 'none'; };
    await t('Countries: Supply from says its capital only where a capital key city stands on its ground, else none in grey', () => {
        show('countries');
        const rows = M.tables.rows('countries');
        ok(rows.every(r => r.cells.supply === supplyWords(r.id)), 'every row', rows.filter(r => r.cells.supply !== supplyWords(r.id)).map(r => `${r.id}: ${r.cells.supply}`));
        const cap = rows.find(r => r.cells.supply === 'its capital'), none = rows.find(r => r.cells.supply === 'none');
        if (cap) ok(!tbGrid().querySelector(`tbody tr[data-row="${F.CSS.escape(cap.id)}"] td.lab.dim`), `${cap.id}: its capital, not grey`);
        if (none) ok(tbGrid().querySelector(`tbody tr[data-row="${F.CSS.escape(none.id)}"] td.lab.dim`).textContent === 'none · ⌖', `${none.id}: none, grey, its ⌖ beside it`);
        if (scene === 'Pacific') ok(['United_States', 'Singapore', 'Malaysia', 'Indonesia', 'USSR'].filter(c => rows.some(r => r.id === c)).every(c => rows.find(r => r.id === c).cells.supply === 'none'), 'the US, Singapore, Malaysia, Indonesia and the USSR have none', rows.map(r => `${r.id}: ${r.cells.supply}`));
        if (scene === 'Hold the Gap') ok(rows.find(r => r.id === 'Denmark').cells.supply.startsWith('its capital') || rows.find(r => r.id === 'Denmark').cells.supply.startsWith('capital, '), 'Denmark: Copenhagen');
    });
    const noCap = lands().find(c => !capitalsIn().has(c) && M.model.index().cities.some(k => k.tier !== 'capital' && (C().keyCities || []).includes(k) && M.L.countryAt(k.lat, k.lon) === c));
    if (noCap) await t(`Countries: a key city of ${noCap} made a capital gives it its capital (one step back: none again)`, () => {
        const k = C().keyCities.find(x => x.tier !== 'capital' && M.L.countryAt(x.lat, x.lon) === noCap), text = json();
        show('keyCities');
        tbSet(tbControl(C().keyCities.indexOf(k), 'tier'), 'capital');
        show('countries');
        ok(M.tables.rows('countries').find(r => r.id === noCap).cells.supply.startsWith('its capital'), `${noCap}: its capital (${k.name})`);
        M.model.undo();
        show('countries');
        ok(json() === text && M.tables.rows('countries').find(r => r.id === noCap).cells.supply === supplyWords(noCap) && !supplyWords(noCap).startsWith('its capital'), 'undo: as it was');
    });
    else skip('a capital made', 'no country without a capital has a key city');
    // (A land with no entry: the campaign's own, else one is taken out first.)
    let bare = lands().find(c => !has(own(), c)), unbare = null;
    if (!bare) { bare = lands().find(c => !(own()[c].territorials > 0) && !(own()[c].supplyFrom || []).length) || lands()[0]; unbare = () => { const d = Object.assign({}, own()); delete d[bare]; M.model.set(W(), 'countries', d, 'test'); }; }
    await t(`Countries: ${bare} with no entry is a grey row of the settings and the game's numbers`, () => {
        if (unbare) unbare();
        show('countries');
        const i = rowIx('countries', bare), r = M.tables.rows('countries')[i], side = C().landNations[bare];
        ok(r.state === 'mod' && tbGrid().querySelector(`tbody tr[data-row="${bare}"]`).classList.contains('mod'), 'grey');
        ok(tbControl(i, 'landSupply').placeholder === String(((W().landSupply || {})[side]) || 0) && tbControl(i, 'garrison').placeholder === String(has(W(), 'garrison') ? W().garrison : S0.garrison)
            && tbControl(i, 'tempo').placeholder === String(S0.tempo) && tbControl(i, 'islandSupply').placeholder === 'none' && tbControl(i, 'territorials').placeholder === '0', 'its blanks: its side\'s supply, the garrison, the game\'s tempo, none, 0');
        const s = tbControl(i, 'nation');
        ok(s.value === '' && s.options[s.selectedIndex].textContent === bare.replace(/_/g, ' ') && s.closest('td').classList.contains('blank'), 'its units: blank shows NationOf\'s (its name), grey', s.options[s.selectedIndex].textContent);
        ok(tbControl(i, 'startOwner').options[tbControl(i, 'startOwner').selectedIndex].textContent === 'its side', 'held at start: its side');
        const grey = M.tables.rows('countries').filter(x => x.state === 'mod').length;
        ok($p('tbCount').textContent.endsWith(` · ${grey} with no numbers of its own`), 'the count says so in its own words', $p('tbCount').textContent);
    });
    await tablePath(`Countries: ${bare} gains its entry with its first value`, () => { show('countries'); tbSet(tbControl(rowIx('countries', bare), 'garrison'), '2'); },
        j => ok(JSON.stringify(j.landWar.countries[bare]) === '{"garrison":2}' && Object.keys(j.landWar.countries).slice(-1)[0] === bare, 'that value alone, at the end', j.landWar.countries[bare]), { table: 'countries', setup: unbare || undefined });
    await t(`Countries: ${bare}'s every value emptied takes its entry out again: the exact text`, () => {
        if (unbare) unbare();
        show('countries');
        const text = json(), i = rowIx('countries', bare);
        tbSet(tbControl(i, 'garrison'), '2');
        tbSet(tbControl(i, 'tempo'), '20');
        tbSet(tbControl(rowIx('countries', bare), 'garrison'), '');
        ok(JSON.stringify(own()[bare]) === '{"tempo":20}', 'one left', own()[bare]);
        tbSet(tbControl(rowIx('countries', bare), 'tempo'), '');
        ok(!has(own(), bare), 'its entry out');
        sameText(json(), text, 'the exact text');
    });
    const withLand = Object.keys(own()).find(c => lands().includes(c) && own()[c].territorials > 0) || Object.keys(own())[0];
    await tablePath(`Countries: ${withLand} held at the start by the other side`, () => {
        show('countries');
        const side = C().landNations[withLand], other = C().sides.find(s => s.id !== side).id;
        const sel = tbControl(rowIx('countries', withLand), 'startOwner');
        ok([...sel.options].map(o => o.textContent).join('|') === ['its side'].concat(C().sides.map(s => `${short(s.id)} side`)).join('|'), 'its side, then each side', [...sel.options].map(o => o.textContent));
        tbSet(sel, own()[withLand].startOwner === other ? '' : other);
    }, j => { const was = JSON.parse(baseline).landWar.countries[withLand]; ok(was.startOwner ? !has(j.landWar.countries[withLand], 'startOwner') : !!j.landWar.countries[withLand].startOwner, 'written or taken out', j.landWar.countries[withLand]); }, { table: 'countries' });
    const nations = [...new Set((C().divisionTemplates || []).map(x => x.nation))];
    await tablePath(`Countries: ${withLand}'s units' nation picked`, () => {
        show('countries');
        const sel = tbControl(rowIx('countries', withLand), 'nation'), to = nations.find(n => n !== own()[withLand].nation);
        ok([...sel.options].map(o => o.value).slice(1).join() === nations.join(), 'blank, then the land unit types\' nations', [...sel.options].map(o => o.value));
        tbSet(sel, to);
    }, j => ok(j.landWar.countries[withLand].nation !== JSON.parse(baseline).landWar.countries[withLand].nation, 'written'), { table: 'countries' });
    // (Its territorial names under its row.)
    const openC = name => { show('countries'); if (!tbGrid().querySelector('tr.terrrow') || M.tables.rows('countries').findIndex(r => r.open) !== rowIx('countries', name)) tbClick(`[data-rowopen="${rowIx('countries', name)}"]`); };
    const named = Object.keys(own()).find(c => lands().includes(c) && (own()[c].territorialNames || []).length > 1);
    if (named) {
        await t(`Countries: ${named}'s row opens under itself with its territorial names`, () => {
            show('countries');
            ok(!tbGrid().querySelector('tr.terrrow'), 'closed');
            tbClick(`[data-rowopen="${rowIx('countries', named)}"]`);
            const chips = [...tbGrid().querySelectorAll('tr.terrrow .chip')].map(c => c.textContent.replace('×', ''));
            ok(JSON.stringify(chips) === JSON.stringify(own()[named].territorialNames), 'its names in order', chips);
            ok(/Territorial names, taken in turn/.test(tbGrid().querySelector('tr.terrrow').textContent) && tbGrid().querySelector('tr.terrrow input[data-after="add"]'), 'its line and + name');
            ok(tbGrid().querySelector(`tbody tr[data-row="${F.CSS.escape(named)}"] td.opener.named`).textContent.trim() === `${named} ▾`, 'the name with ▾ when open', tbGrid().querySelector(`tbody tr[data-row="${F.CSS.escape(named)}"] td.opener.named`).textContent);
        });
        await tablePath(`Countries: a territorial name added to ${named}`, () => { openC(named); tbSet(tbGrid().querySelector('tr.terrrow input[data-after="add"]'), '  Test District '); },
            j => { const l = j.landWar.countries[named].territorialNames; ok(l[l.length - 1] === 'Test District' && l.length === own()[named].territorialNames.length, 'at the end, trimmed', l); }, { table: 'countries' });
        await tablePath(`Countries: × on one of ${named}'s territorial names`, () => { openC(named); tbClick('tr.terrrow i[data-after="x"][data-k="0"]'); },
            j => ok(JSON.stringify(j.landWar.countries[named].territorialNames) === JSON.stringify(JSON.parse(baseline).landWar.countries[named].territorialNames.slice(1)), 'the first out'), { table: 'countries' });
        await refused('Countries: a blank territorial name (CD:1135-1136)', () => { openC(named); tbSet(tbGrid().querySelector('tr.terrrow input[data-after="add"]'), '   '); }, 'A territorial name can\'t be blank.');
    } else skip('territorial names', 'no country with two or more');
    // (A refusal per rule, on a country with an entry.)
    const cset = (name, k, v) => () => { show('countries'); tbSet(tbControl(rowIx('countries', name), k), v); };
    await refused('Countries: a land supply above 1 (CD:1119-1122)', cset(withLand, 'landSupply', '1.2'), 'A share, 0 to 1.');
    await refused('Countries: an island supply below 0 (CD:1123-1124)', cset(withLand, 'islandSupply', '-0.1'), 'A share, 0 to 1.');
    await refused('Countries: a garrison below 0 (CD:1119-1122)', cset(withLand, 'garrison', '-1'), '0 or more.');
    await refused('Countries: a tempo of 0 days (CD:1119-1122)', cset(withLand, 'tempo', '0'), `${S0.tempoLeast} to ${S0.tempoMost} days.`);
    await refused('Countries: a tempo above 365 days (CD:1119-1122)', cset(withLand, 'tempo', String(S0.tempoMost + 1)), `${S0.tempoLeast} to ${S0.tempoMost} days.`);
    await refused('Countries: territorials above 200 (CD:1131-1132)', cset(withLand, 'territorials', String(S0.territorialsMost + 1)), `0 to ${S0.territorialsMost}.`);
    // (Territorials for a nation with no land unit type: a country whose units' nation (NationOf) has none.)
    const typeless = lands().find(c => !nations.includes(has(own(), c) && own()[c].nation != null ? own()[c].nation : ((W().pools || []).find(p => p.country === c) || {}).nation || c) && !(own()[c] || {}).territorials);
    if (typeless) await refused(`Countries: territorials for ${typeless}, whose units' nation has no land unit type (CD:1133-1134)`, cset(typeless, 'territorials', '2'), 'Territorials need a land unit type of');
    else skip('territorials without a land unit type', 'every land\'s nation has one');
    if (own()[withLand].territorials > 0) {
        const bareNation = 'No_Such_Nation';
        await t(`Countries: ${withLand}'s units given a nation with no land unit type while it has territorials: refused (CD:1133-1134)`, () => {
            show('countries');
            const before = json(), sel = tbControl(rowIx('countries', withLand), 'nation');
            const opt = F.document.createElement('option'); opt.value = bareNation; sel.appendChild(opt);
            M.S.say('');
            tbSet(sel, bareNation);
            ok(json() === before && /Territorials need a land unit type of No Such Nation/.test(said()), 'nothing written, the loader\'s reason', said());
        });
    }
    await t('Countries: the game\'s check refuses the same tempo', () => checkRefuses(c => { c.landWar.countries[withLand].tempo = 0; }, /tempo/));

    // ---- Key cities ----
    const cities = () => C().keyCities || [];
    if (!cities().length) return skip('key cities', 'none in this campaign');
    // (Its station: the node on its hex, when it is the hex's first key city, as the Railways window's Key city tick links them; the names aside.)
    const hexOf = k => M.L.cellOf(k.lat, k.lon);
    const stationOf = k => hexOf(k) < 0 || M.model.index().cities.find(c => hexOf(c) === hexOf(k)) !== k ? null : M.L.nodes().find(n => !n.bend && M.L.nodeCell(n) === hexOf(k)) || null;
    await t('Key cities: name, tier, the place as written to two decimals, the station on its hex or none', () => {
        show('keyCities');
        const k = cities()[0], rows = M.tables.rows('keyCities');
        ok(rows.length === cities().length, 'a row a city');
        const east = ((k.lon + 540) % 360) - 180;
        ok(rows[0].cells.place === `${Math.abs(k.lat).toFixed(2)}° ${k.lat < 0 ? 'S' : 'N'}, ${Math.abs(east).toFixed(2)}° ${east < 0 ? 'W' : 'E'}`, 'two decimals', rows[0].cells.place);
        ok([...tbControl(0, 'tier').options].map(o => o.value).join() === M.vocab.cityTiers.join() && tbControl(0, 'tier').value === k.tier, 'the three tiers, its own', k.tier);
        const none = cities().findIndex(c => !stationOf(c));
        if (none >= 0) ok(rows[none].cells.station === 'none' && [...tbGrid().querySelectorAll(`tbody tr[data-row="${none}"] td.lab.dim`)].some(td => td.textContent === 'none · ⌖ on the globe'), 'no station: none, grey, with ⌖ on the globe on its line');
        ok(cities().every((c, i) => rows[i].cells.station === (stationOf(c) ? stationOf(c).name : 'none')), 'each city: the station on its hex, by whatever name', cities().map((c, i) => `${c.name}: ${rows[i].cells.station}`).filter((s, i) => rows[i].cells.station !== (stationOf(cities()[i]) ? stationOf(cities()[i]).name : 'none')));
        if (scene === 'Hold the Gap') {
            const by = n => rows[cities().findIndex(c => c.name === n)];
            ok(['Trondheim', 'Thessaloniki', 'Istanbul', 'Izmir'].filter(n => by(n)).every(n => by(n).cells.station === 'none' || stationOf(cities().find(c => c.name === n))), 'no station off its hex');
            const bodo = cities().find(c => /^Bod/.test(c.name));
            if (bodo) ok(rows[cities().indexOf(bodo)].cells.station !== 'none', `${bodo.name}: its station, named otherwise`, rows[cities().indexOf(bodo)].cells.station);
        }
        ok($p('tbAdd').textContent === '+ ADD A CITY' && $p('tbAddNote').textContent === 'placed by a click on the globe', 'its button');
    });
    await tablePath('Key cities: a tier changed', () => { show('keyCities'); tbSet(tbControl(0, 'tier'), cities()[0].tier === 'minor' ? 'major' : 'minor'); },
        j => ok(j.keyCities[0].tier !== JSON.parse(baseline).keyCities[0].tier && Object.keys(j.keyCities[0]).join() === Object.keys(JSON.parse(baseline).keyCities[0]).join(), 'written, its keys in order'), { table: 'keyCities' });
    await refused('Key cities: a blank name (CD:1274)', () => { show('keyCities'); tbSet(tbControl(0, 'name'), '  '); }, 'It needs a name.');
    const other = M.model.index().cities.find(c => c !== cities()[0]);
    if (other) await refused('Key cities: a name another key city has (CD:1276-1277)', () => { show('keyCities'); tbSet(tbControl(0, 'name'), other.name); }, 'is a key city already');
    const end = (W().ends || []).find(e => e.rule === 'capital'), capIx = end ? cities().findIndex(c => c.name === end.city) : -1;
    if (capIx >= 0) await refused('Key cities: the capital a war end names taken out', () => { show('keyCities'); tbClick(`[data-x="${capIx}"]`); }, `is the capital of the war end ${end.name}: keep it.`);
    const withSt = cities().findIndex((c, i) => i !== capIx && stationOf(c) && !(W().ends || []).some(e => e.city === c.name));
    if (withSt >= 0) await t('Key cities: a city renamed keeps its station', () => {
        show('keyCities');
        const st = stationOf(cities()[withSt]).name;
        tbSet(tbControl(withSt, 'name'), 'Renamed Test City');
        ok(cities()[withSt].name === 'Renamed Test City' && M.tables.rows('keyCities')[withSt].cells.station === st, 'its station still', M.tables.rows('keyCities')[withSt].cells);
        M.model.undo();
    });
    const plainIx = cities().findIndex((c, i) => i !== capIx && !stationOf(c) && !(W().ends || []).some(e => e.city === c.name));
    if (plainIx >= 0) await tablePath('Key cities: a city taken out', () => { show('keyCities'); tbClick(`[data-x="${plainIx}"]`); }, j => ok(j.keyCities.length === cities().length, 'one fewer'), { table: 'keyCities' });
    await tablePath('Key cities: + ADD A CITY places a minor one by a click on the globe', () => {
        show('keyCities');
        $p('tbAdd').click();
        ok(M.tables.cityPicking() && $p('tables').classList.contains('picking') && F.getComputedStyle($p('tables')).display === 'none' && !$p('tablesDim').classList.contains('open'), 'the window away, the globe clear');
        const b = C().bounds, at = [(b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2];
        clickMap(at[0], at[1], 20);
        ok(!M.tables.cityPicking() && F.getComputedStyle($p('tables')).display !== 'none', 'once, the window back');
    }, j => {
        const k = j.keyCities[j.keyCities.length - 1], b = C().bounds;
        ok(k.name === 'New city' && k.tier === 'minor' && Math.abs(k.lat - (b.latMin + b.latMax) / 2) < 0.5 && Object.keys(k).join() === 'name,lat,lon,tier', 'a minor "New city" where clicked', k);
        ok(F.document.activeElement && F.document.activeElement.value === 'New city', 'its name ready to be typed over');
    }, { table: 'keyCities' });
    await t('Key cities: Esc while + ADD A CITY waits adds nothing', () => {
        show('keyCities');
        const text = json();
        $p('tbAdd').click();
        key('Escape');
        ok(!M.tables.cityPicking() && json() === text && F.getComputedStyle($p('tables')).display !== 'none', 'nothing, the window back');
    });
    await t('Key cities: a click outside the theatre is refused (CD:1274)', () => {
        show('keyCities');
        const text = json();
        $p('tbAdd').click();
        M.tables.pickCity({ lat: C().bounds.latMax + 5, lon: C().bounds.lonMin });
        ok(json() === text && /inside the campaign's map/.test(said()), 'nothing, said', said());
    });
    // (The Railways window's Key city tick makes and takes the same entries: a minor city, seen in the table.)
    const node = M.L.nodes().find(n => !n.bend && !M.L.cityOnHex(n) && !M.model.index().cities.some(k => k.name === n.name));
    if (node) await t('Key cities: the Railways window\'s Key city tick still makes a minor one, seen in the table', () => {
        const text = json();
        tool('rail'); select('node', node); press('[data-tick="city"]');
        const k = cities()[cities().length - 1];
        ok(k && k.name === node.name && k.tier === 'minor', 'a minor city of the station\'s name', k);
        show('keyCities');
        const r = M.tables.rows('keyCities').slice(-1)[0];
        ok(r.cells.name === node.name && r.cells.station === node.name, 'its row, its station', r.cells);
        M.model.undo();
        sameText(json(), text, 'undo: the exact text');
    });
    else skip('the Key city tick', 'no station without a key city');

    // ((P2d part 3; the design pagelandwar.html, part C) "⌖ on the globe": a country's supply places and a key city with no station set on
    // the globe, the window aside. Each place inside the bounds (CD:1127-1128; CD:1274-1276).)
    const hitAt = (kind, ref) => M.S.hits.find(h => h.kind === kind && (ref == null || h.ref === ref));
    const globeButton = id => tbGrid().querySelector(`tbody tr[data-row="${F.CSS.escape(String(id))}"] [data-globe]`);
    const supplyCountry = lands().find(c => !((own()[c] || {}).supplyFrom || []).length && M.model.index().cities.some(k => typeof k.lat === 'number' && M.L.countryAt(k.lat, k.lon) === c));
    const nearOf = name => { const k = M.model.index().cities.find(x => typeof x.lat === 'number' && M.L.countryAt(x.lat, x.lon) === name); return [k.lat, cont(k.lon)]; };
    if (supplyCountry) {
        const p0 = nearOf(supplyCountry), seedPlace = () => M.model.set(W(), 'countries', Object.assign({}, own(), { [supplyCountry]: Object.assign({}, own()[supplyCountry] || {}, { supplyFrom: [[M.R.round(p0[0] + 0.3), M.R.round(p0[1] + 0.3)]] }) }), 'test');
        await t(`Countries: ${supplyCountry}'s "⌖" on one line with its Supply from; the window steps aside, Esc brings it back`, () => {
            show('countries');
            const b = globeButton(supplyCountry), td = b && b.closest('td');
            ok(b && td.textContent === `${M.tables.rows('countries').find(r => r.id === supplyCountry).cells.supply} · ⌖`, 'its words and ⌖', td && td.textContent);
            // (At the page's 1280 x 820 the table fits its box: no sideways scroll, in Countries and in Key cities; every
            // Supply from cell on one line, as the design page, also with a place of its own ("1 place · ⌖ on the globe").)
            const oneLine = () => [...tbGrid().querySelectorAll('[data-globe]')].map(x => x.closest('td')).filter(c => c.getBoundingClientRect().height > 40 || F.getComputedStyle(c).whiteSpace !== 'nowrap').map(c => c.textContent);
            ok(!oneLine().length, 'every Supply from on one line', oneLine());
            ok(tbGrid().scrollWidth <= tbGrid().clientWidth + 1, 'Countries: no sideways scroll at 1280 px', [tbGrid().scrollWidth, tbGrid().clientWidth]);
            seedPlace(); show('countries');
            ok(globeButton(supplyCountry).closest('td').textContent.endsWith('· ⌖ on the globe') || M.tables.rows('countries').find(r => r.id === supplyCountry).capital, 'with a place: "⌖ on the globe"', globeButton(supplyCountry).closest('td').textContent);
            ok(!oneLine().length && tbGrid().scrollWidth <= tbGrid().clientWidth + 1, 'with a place: one line, no sideways scroll', [oneLine(), tbGrid().scrollWidth]);
            M.model.undo(); show('countries');
            show('keyCities');
            ok(tbGrid().scrollWidth <= tbGrid().clientWidth + 1, 'Key cities: no sideways scroll at 1280 px', [tbGrid().scrollWidth, tbGrid().clientWidth]);
            show('countries');
            globeButton(supplyCountry).click();
            ok(M.tables.globeEdit() && $p('tables').classList.contains('picking') && F.getComputedStyle($p('tables')).display === 'none' && !$p('tablesDim').classList.contains('open'), 'the window away, the globe clear');
            key('Escape');
            ok(!M.tables.globeEdit() && F.getComputedStyle($p('tables')).display !== 'none' && M.S.tool === 'tables', 'Esc: the window back');
        });
        await tablePath(`Countries: a supply place of ${supplyCountry} added by a click on the globe`, () => {
            show('countries'); globeButton(supplyCountry).click();
            clickMap(p0[0] - 0.4, p0[1] - 0.4, 30);
        }, j => {
            const e = j.landWar.countries[supplyCountry];
            ok(e && e.supplyFrom.length === 1 && at(e.supplyFrom[0], [p0[0] - 0.4, p0[1] - 0.4], CLICK_DEG), 'one place, where clicked', e);
            ok(M.tables.globeEdit() && M.S.hits.some(h => h.kind === 'tablePoint'), 'still on the globe, the place a square to drag');
        }, { table: 'countries' });
        await tablePath(`Countries: a supply place of ${supplyCountry} dragged`, () => {
            show('countries'); globeButton(supplyCountry).click();
            look(p0[0] + 0.3, p0[1] + 0.3, 30);
            dragHit('tablePoint', [30, 0], true);
        }, j => {
            const p = j.landWar.countries[supplyCountry].supplyFrom;
            ok(p.length === 1 && Math.abs(p[0][0] - M.R.round(p0[0] + 0.3)) < 0.05 && cont(p[0][1]) > p0[1] + 0.9, 'moved east, still one', p);
        }, { table: 'countries', setup: seedPlace });
        await tablePath(`Countries: Delete on a supply place of ${supplyCountry} takes it out (its entry with its last key)`, () => {
            show('countries'); globeButton(supplyCountry).click();
            look(p0[0] + 0.3, p0[1] + 0.3, 30);
            const h = hitAt('tablePoint', 0), box = $p('map').getBoundingClientRect();
            mouse($p('map'), 'mousemove', box.left + h.x, box.top + h.y, 0);
            key('Delete');
        }, j => {
            const e = (j.landWar.countries || {})[supplyCountry];
            ok(!e || !has(e, 'supplyFrom'), 'no supplyFrom', e);
        }, { table: 'countries', setup: seedPlace });
        await t(`Countries: a supply place dragged outside the theatre is refused (CD:1127-1128)`, () => {
            seedPlace();
            show('countries'); globeButton(supplyCountry).click();
            const before = json(), depth = M.model.depth();
            M.S.say('');
            M.tables.moveGlobePoint(0, C().bounds.latMax + 3, (C().bounds.lonMin + C().bounds.lonMax) / 2);
            ok(json() === before && M.model.depth() === depth && /inside the campaign's map/.test(said()), 'nothing, the loader\'s reason', said());
        });
    } else skip('a country\'s supply places on the globe', 'no country without supply places and with a key city');
    // (A key city with no station: dragged; one with a station has no ⌖.)
    const noStation = cities().findIndex(c => !M.L.stationOfCity(c) && typeof c.lat === 'number');
    if (noStation >= 0) {
        const k0 = frozen(cities()[noStation]);
        await tablePath(`Key cities: ${k0.name}, with no station, dragged on the globe`, () => {
            show('keyCities');
            globeButton(noStation).click();
            ok(M.tables.globeEdit() && F.getComputedStyle($p('tables')).display === 'none', 'the window aside');
            look(k0.lat, k0.lon, 30);
            dragHit('tablePoint', [0, 30], true);
        }, j => {
            const k = j.keyCities[noStation];
            ok(k.name === k0.name && k.lat < k0.lat - 0.5 && Math.abs(cont(k.lon) - cont(k0.lon)) < 0.1 && Object.keys(k).join() === Object.keys(k0).join(), 'moved south, its keys in order', k);
        }, { table: 'keyCities' });
        await refused(`Key cities: ${k0.name} dragged outside the theatre (CD:1274-1276)`, () => {
            show('keyCities'); globeButton(noStation).click();
            M.tables.moveGlobePoint(0, C().bounds.latMax + 3, (C().bounds.lonMin + C().bounds.lonMax) / 2);
        }, 'inside the campaign\'s map');
    } else skip('a key city with no station dragged', 'every key city has a station');
    const withStation = cities().findIndex(c => M.L.stationOfCity(c));
    if (withStation >= 0) await t('Key cities: a city with a station has no ⌖ (it is not dragged here)', () => {
        show('keyCities');
        ok(!globeButton(withStation), 'no ⌖ on its row');
    });
}

// ==== (Campaign editor 1.1, P2c part 2; the design pageplaces.html, part D) Career starts' first orders and places, in the Tables
// window beside the globe. The loader checks nothing of a first order (CD:827-868): nothing is refused there, the game's own behaviour
// (Sim/AdmiraltyFirstOrder) is said as warnings. A start at sea's place stays inside the theatre (CD:860). ====
async function firstOrderTests() {
    const R = M.R, S = M.S, has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
    const starts = () => (C().careerStarts && C().careerStarts.starts) || [];
    if (!starts().length) return skip('Career starts\' first orders', 'this campaign has no Career start');
    const idx = s => starts().findIndex(x => x.id === s.id);
    const show = () => { tool('tables'); M.tables.show('careerStarts'); };
    const openRow = s => { show(); M.tables.openOrder(s.id, false); M.draw.paint(); };
    const orderEl = (s, k) => { const el = tbGrid().querySelector(`[data-order="${k}"][data-r="${idx(s)}"]`); if (!el) throw new Error(`No ${k} in the order of ${s.name}.`); return el; };
    const startOf = (j, s) => j.careerStarts.starts.find(x => x.id === s.id);
    const seaOrder = frozen(starts().find(s => s.kind !== 'air' && s.firstOrder && s.firstOrder.kind === 'hold' && typeof s.firstOrder.lat === 'number'))
        || frozen(starts().find(s => s.kind !== 'air' && s.firstOrder));
    // (A start at sea whose order's own point is not on its own: its square is not under the order's.)
    const plain = frozen(starts().find(s => s.kind !== 'air' && !(s.firstOrder && typeof s.firstOrder.lat === 'number' && Math.abs(s.firstOrder.lat - s.lat) < 0.5 && Math.abs(s.firstOrder.lon - s.lon) < 0.5)))
        || frozen(starts().find(s => s.kind !== 'air'));
    const noOrder = () => { const i = idx(plain); M.model.set(C(), 'careerStarts', Object.assign({}, C().careerStarts, { starts: starts().map((x, k) => { if (k !== i) return x; const y = Object.assign({}, x); delete y.firstOrder; return y; }) }), 'test'); };
    const D = M.vocab.firstOrderDefaults;
    await t('the host gives the first order\'s and a lane\'s defaults, the loader\'s', () => {
        ok(D && D.radiusNm === 60 && D.hours === 12 && D.days === 2 && M.vocab.laneWeight === 1, 'radius 60, hours 12, days 2; a lane\'s weight 1', [D, M.vocab.laneWeight]);
    });
    await t('Career starts stand aside on the left, the page not dimmed; other tables do not', () => {
        show();
        ok($p('tables').classList.contains('docked') && !$p('tablesDim').classList.contains('open'), 'docked, no dim');
        const box = $p('tables').getBoundingClientRect(), map = $p('map').getBoundingClientRect();
        ok(map.right - box.right >= 290, 'about 300 px of the globe to its right at the least (the design page\'s 330)', [box.right, map.right]);
        M.tables.show('ranks');
        ok(!$p('tables').classList.contains('docked') && $p('tablesDim').classList.contains('open'), 'Ranks: over the dimmed page again');
    });
    await t('the First order column: each start\'s kind in words, a base its order names', () => {
        show();
        const rows = M.tables.rows('careerStarts');
        const words = { hold: 'Hold', intercept: 'Intercept', hunt: 'Hunt', coverLane: 'Cover a lane', defend: 'Defend', raid: 'Raid' };
        const wrong = rows.filter(r => { const o = r.start.firstOrder; if (!o) return r.cells.order !== ''; const b = M.model.base(o.base || ''); return r.cells.order !== words[o.kind] + ((o.kind === 'defend' || o.kind === 'raid') && o.base ? ` · ${b ? b.name : o.base}` : ''); });
        ok(!wrong.length, 'every row', wrong.map(r => [r.start.id, r.cells.order]).slice(0, 4));
        ok(tbGrid().querySelectorAll('[data-orderopen]').length === rows.length, 'a button each');
    });
    await t('a click opens the order under its start, and again closes it; nothing written', () => {
        show();
        const i = idx(seaOrder);
        tbGrid().querySelector(`[data-orderopen="${i}"]`).click();
        ok(tbGrid().querySelector('tr.orderrow') && M.tables.openStart() && M.tables.openStart().id === seaOrder.id, 'open');
        const text = tbGrid().querySelector('tr.orderrow').textContent;
        ok(text.includes(`Blank: ${D.radiusNm} nm, ${D.hours} hours, ${D.days} days (the game's)`) && text.includes('EDIT IN TEXTS'), 'the game\'s defaults, and the texts\' way', text.slice(0, 300));
        for (const k of ['radiusNm', 'hours', 'days']) ok(orderEl(seaOrder, k).placeholder === String(D[k]) && orderEl(seaOrder, k).value === (typeof seaOrder.firstOrder[k] === 'number' ? String(seaOrder.firstOrder[k]) : ''), `${k}: written value, the game's under it`);
        tbGrid().querySelector(`[data-orderopen="${i}"]`).click();
        ok(!tbGrid().querySelector('tr.orderrow') && !M.tables.openStart(), 'closed');
        ok(json() === baseline, 'nothing written');
    });
    const kinds = M.vocab.firstOrderKinds;
    await t('the order kinds offered are the game\'s, in words, with None', () => {
        openRow(seaOrder);
        const opts = [...orderEl(seaOrder, 'kind').options].map(o => o.value);
        ok(JSON.stringify(opts.slice(1).sort()) === JSON.stringify(kinds.slice().sort()) && opts[0] === '', 'None, then the game\'s kinds', opts);
        ok(![...orderEl(seaOrder, 'kind').options].some(o => /coverLane/.test(o.textContent)), 'in plain words');
    });
    const other = kinds.find(k => k !== seaOrder.firstOrder.kind && k !== 'defend' && k !== 'raid');
    await tablePath('First order: its kind changed, nothing else', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'kind'), other); }, j => {
        const o = startOf(j, seaOrder).firstOrder;
        ok(o.kind === other && JSON.stringify(Object.assign({}, o, { kind: seaOrder.firstOrder.kind })) === JSON.stringify(seaOrder.firstOrder), 'the kind alone, in its place', o);
    }, { table: 'careerStarts' });
    await tablePath('First order taken off: the key goes, title and briefing with it', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'kind'), ''); },
        j => ok(!has(startOf(j, seaOrder), 'firstOrder'), 'no firstOrder', startOf(j, seaOrder)), { table: 'careerStarts' });
    await t('a start with no first order: none written, and the row says so', () => {
        noOrder(); openRow(plain);
        ok(orderEl(plain, 'kind').value === '' && /No first order: none is written/.test(tbGrid().querySelector('tr.orderrow').textContent), 'None', tbGrid().querySelector('tr.orderrow').textContent);
        ok(!tbGrid().querySelector(`[data-order="radiusNm"][data-r="${idx(plain)}"]`), 'no fields until a kind is chosen');
    });
    await tablePath('First order chosen on a start with none: its kind alone', () => { openRow(plain); tbSet(orderEl(plain, 'kind'), 'hold'); },
        j => ok(JSON.stringify(startOf(j, plain).firstOrder) === '{"kind":"hold"}', 'only the kind', startOf(j, plain).firstOrder), { table: 'careerStarts', setup: noOrder });
    await tablePath('First order: within typed', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'radiusNm'), '45'); }, j => ok(startOf(j, seaOrder).firstOrder.radiusNm === 45, '45 nm', startOf(j, seaOrder).firstOrder), { table: 'careerStarts' });
    await tablePath('First order: hours typed, then emptied: the game\'s', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'hours'), '30'); tbSet(orderEl(seaOrder, 'hours'), ''); },
        j => ok(!has(startOf(j, seaOrder).firstOrder, 'hours'), 'left out', startOf(j, seaOrder).firstOrder), { table: 'careerStarts', steps: 2 });
    await tablePath('First order: days typed', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'days'), '3.5'); }, j => ok(startOf(j, seaOrder).firstOrder.days === 3.5, 'as typed', startOf(j, seaOrder).firstOrder), { table: 'careerStarts' });
    await t('First order: 0 hours is taken, the game\'s 1 hour said', () => {
        openRow(seaOrder); tbSet(orderEl(seaOrder, 'hours'), '0');
        ok(startOf(JSON.parse(json()), seaOrder).firstOrder.hours === 0 && /Under 1 hour: the game asks 1 hour/.test(tbGrid().querySelector('tr.orderrow').textContent), 'written, warned');
    });
    // (Defend: a base of its own side; another side's is taken, said.)
    const side = M.tables.rows('careerStarts')[idx(seaOrder)].side, ours = C().bases.find(b => b.side === side.id), theirs = C().bases.find(b => b.side !== side.id);
    await tablePath('Defend: its base picked', () => { openRow(seaOrder); tbSet(orderEl(seaOrder, 'kind'), 'defend'); tbSet(orderEl(seaOrder, 'base'), ours.id); },
        j => ok(startOf(j, seaOrder).firstOrder.kind === 'defend' && startOf(j, seaOrder).firstOrder.base === ours.id, 'the base', startOf(j, seaOrder).firstOrder), { table: 'careerStarts', steps: 2 });
    await t('Defend with no base, or an enemy base: taken, the hold the game gives said', () => {
        openRow(seaOrder); tbSet(orderEl(seaOrder, 'kind'), 'defend');
        const warn = () => [...tbGrid().querySelectorAll('tr.orderrow .warn')].map(w => w.textContent).join(' ');
        ok(C().careerStarts.starts[idx(seaOrder)].firstOrder.kind === 'defend', 'taken');
        if (!seaOrder.firstOrder.base) ok(/Defend needs a base of its own side/.test(warn()), 'no base: said', warn());
        M.tables.rows('careerStarts')[idx(seaOrder)].setOrder('base', theirs.id); M.tables.show('careerStarts'); M.tables.openOrder(seaOrder.id, false);
        ok(C().careerStarts.starts[idx(seaOrder)].firstOrder.base === theirs.id && /Defend needs a base of its own side/.test(warn()), 'an enemy base: taken and said', warn());
    });
    await t('a kind the game does not know: said, never refused', () => {
        const cs = M.clone(C().careerStarts);
        cs.starts[idx(seaOrder)].firstOrder.kind = 'patrolx';
        M.model.set(C(), 'careerStarts', cs, 'test');
        openRow(seaOrder);
        ok(/The game knows no such order: it gives a hold of the area instead/.test(tbGrid().querySelector('tr.orderrow').textContent) && orderEl(seaOrder, 'kind').value === 'patrolx', 'kept, said');
    });
    // (The place: its own point dragged on the globe, taken back to the start's, picked with a click.)
    if (typeof seaOrder.firstOrder.lat === 'number') {
        await t('the open start and its order are drawn on the globe, with the order\'s ring', () => {
            openRow(seaOrder); look(seaOrder.firstOrder.lat, seaOrder.firstOrder.lon, 30);
            const kinds = new Set(S.hits.map(h => h.kind));
            ok(kinds.has('startHandle') && kinds.has('orderHandle'), 'both squares', [...kinds]);
            ok(S.hits.filter(h => h.kind === 'careerStart').length >= 1 || starts().length === 1, 'the other starts too');
            M.tables.show('ranks'); M.draw.paint();
            ok(!S.hits.some(h => h.kind === 'startHandle' || h.kind === 'careerStart'), 'not with another table');
        });
        await tablePath('the order\'s place dragged on the globe', () => {
            openRow(seaOrder); look(seaOrder.firstOrder.lat, seaOrder.firstOrder.lon, 30); dragHit('orderHandle', [30, 20], true);
        }, j => { const o = startOf(j, seaOrder).firstOrder; ok(Math.abs(o.lat - seaOrder.firstOrder.lat) > 0.1 && Object.keys(o).join() === Object.keys(seaOrder.firstOrder).join(), 'moved, its keys in their order', o); }, { table: 'careerStarts' });
        await tablePath('the order\'s place taken back to the start\'s own', () => { openRow(seaOrder); tbGrid().querySelector(`[data-orderx="${idx(seaOrder)}"]`).click(); },
            j => { const o = startOf(j, seaOrder).firstOrder; ok(!has(o, 'lat') && !has(o, 'lon'), 'no lat or lon', o); }, { table: 'careerStarts' });
    }
    await tablePath('the order\'s place picked on the globe', () => {
        openRow(plain); tbSet(orderEl(plain, 'kind'), 'hold');
        tbGrid().querySelector(`[data-orderpick="${idx(plain)}"]`).click();
        ok(S.orderPick, 'the next click gives the place');
        const c = [plain.lat + 0.4, plain.lon + 0.4];
        clickMap(c[0], c[1], 30);
        ok(!S.orderPick, 'once');
    }, j => { const o = startOf(j, plain).firstOrder; ok(o.kind === 'hold' && Math.abs(o.lat - plain.lat - 0.4) < 0.1, 'kind, then the place clicked', o); }, { table: 'careerStarts', setup: noOrder, steps: 2 });
    await tablePath('a start at sea dragged on the globe', () => { openRow(plain); look(plain.lat, plain.lon, 30); dragHit('startHandle', [-30, 25], true); },
        j => { const s = startOf(j, plain); ok(Math.abs(s.lat - plain.lat) > 0.1 && R.insideBounds(s.lat, s.lon) && Object.keys(s).join() === Object.keys(plain).join(), 'moved, inside, its keys in their order', s); }, { table: 'careerStarts' });
    await t('a start at sea dropped outside the theatre: refused, the loader\'s rule', () => {
        const before = json(), depth = M.model.depth();
        show(); S.say(''); M.tablesModule.moveStart(plain.id, C().bounds.latMax + 3, C().bounds.lonMin);
        ok(json() === before && M.model.depth() === depth && /inside the campaign's map/.test(said()), 'nothing changed, said', said());
    });
    await t('EDIT IN TEXTS opens the start\'s order in the Texts window', () => {
        openRow(seaOrder); tbGrid().querySelector(`[data-ordertexts="${idx(seaOrder)}"]`).click();
        const sel = $p('txList') && $p('txList').querySelector('.row.sel');
        ok(S.tool === 'texts' && sel && sel.dataset.i === 'order:' + seaOrder.id, 'the order\'s texts', sel && sel.dataset.i);
    });
    const air = frozen(starts().find(s => s.kind === 'air'));
    if (air) {
        await t('an air start: its airfield a pick of its side\'s airfields', () => {
            show();
            const el = tbControl(idx(air), 'place'), side = M.tables.rows('careerStarts')[idx(air)].side;
            const want = C().bases.filter(b => b.kind === 'AirBase' && b.side === side.id).map(b => b.id).sort();
            ok(el.tagName === 'SELECT' && el.value === air.base && JSON.stringify([...el.options].map(o => o.value).sort()) === JSON.stringify(want), 'its side\'s airfields', [...el.options].map(o => o.value));
        });
        const field = C().bases.find(b => b.kind === 'AirBase' && b.side === M.tables.rows('careerStarts')[idx(air)].side.id && b.id !== air.base);
        if (field) await tablePath('an air start\'s airfield picked', () => tbSet(tbControl(idx(air), 'place'), field.id), j => ok(startOf(j, air).base === field.id, 'the airfield', startOf(j, air)), { table: 'careerStarts' });
        // (An air start never holds (AdmiraltyFirstOrder :66, :76-79): its lane to cover, or none yet.)
        await t('an air start\'s order that cannot be given: the lane nearest its airfield, or none, never a hold', () => {
            openRow(air); tbSet(orderEl(air, 'kind'), 'defend'); tbSet(orderEl(air, 'base'), '');
            const row = tbGrid().querySelector('tr.orderrow').textContent, warn = [...tbGrid().querySelectorAll('tr.orderrow .warn')].map(w => w.textContent).join(' ');
            ok(/Defend needs a base of its own side: without one the game gives the side's sea lane nearest the airfield to cover, at any distance, or no order yet/.test(warn), 'the warning', warn);
            ok(!/hold of the area/.test(row), 'no hold anywhere in the row', row.slice(0, 400));
            // (Said once in the row.)
            ok(row.split('the side\'s sea lane nearest the airfield to cover').length - 1 === 1, 'the fallback said once', row.slice(0, 600));
            M.draw.paint();
            ok(!M.draw.orderRing(M.tables.openStart()), 'no ring on the globe: no hold');
        });
        await t('an air start\'s fallback said once for every kind, a hold\'s in its air line', () => {
            const twice = [];
            for (const k of M.vocab.firstOrderKinds) {
                openRow(air); tbSet(orderEl(air, 'kind'), k);
                const row = tbGrid().querySelector('tr.orderrow').textContent, n = row.split('the side\'s sea lane nearest the airfield to cover').length - 1;
                if (n !== 1) twice.push(`${k}: ${n}`);
            }
            ok(!twice.length, 'once each', twice);
        });
        // (A raid is set by the groups of ships his command has (LaneRaidOn: Mine); an air start has none.)
        await t('an air start\'s raid: never given, said', () => {
            openRow(air); tbSet(orderEl(air, 'kind'), 'raid');
            const row = tbGrid().querySelector('tr.orderrow').textContent;
            ok(/A raid is set by the groups of ships you command, and an air start commands none: the game never gives it/.test(row) && /the side's sea lane nearest the airfield to cover/.test(row), 'said, with what it gives instead', row.slice(0, 500));
        });
    } else skip('an air start\'s fallback', 'none in this campaign');
    // (The rings as the game's areas: a raid none (LaneRaidOn's area is on an enemy lane), a defence round its base.)
    await t('a raid has no ring; a defence\'s ring stands round its base, its own point the fallback\'s', () => {
        const enemy = C().bases.find(b => b.side !== M.tables.rows('careerStarts')[idx(plain)].side.id), ours = C().bases.find(b => b.side === M.tables.rows('careerStarts')[idx(plain)].side.id);
        const cs = M.clone(C().careerStarts);
        cs.starts[idx(plain)].firstOrder = { kind: 'raid', base: enemy.id, lat: plain.lat + 0.3, lon: plain.lon + 0.3 };
        M.model.set(C(), 'careerStarts', cs, 'test');
        openRow(plain);
        ok(M.draw.orderRing(M.tables.openStart()) === null, 'raid: none');
        // (As the game counts it: anywhere on the enemy's lanes into the port; the circle only marks the stretch nearest the group.)
        const rowText = tbGrid().querySelector('tr.orderrow').textContent;
        ok(/Sink the tonnage the order asks on the enemy's lanes into the port within the days, anywhere along them/.test(rowText)
           && rowText.includes(`The order's circle marks the stretch nearest your group, ${M.vocab.laneCorridorNm} nm round it.`) && !/distance plays no part|wide near your group/.test(rowText),
           'said as the game counts it: anywhere along the lanes; the circle, the corridor from the host, round the stretch', rowText.slice(0, 400));
        const cs2 = M.clone(C().careerStarts);
        cs2.starts[idx(plain)].firstOrder = { kind: 'defend', base: ours.id, lat: plain.lat + 0.3, lon: plain.lon + 0.3, radiusNm: 25 };
        M.model.set(C(), 'careerStarts', cs2, 'test');
        openRow(plain);
        const rg = M.draw.orderRing(M.tables.openStart());
        ok(rg && rg.r === 25 && Math.abs(rg.at[0] - ours.lat) < 1e-6 && Math.abs(rg.at[1] - cont(ours.lon)) < 1e-6, 'defend: round its base, at its distance', rg);
        const cs3 = M.clone(C().careerStarts);
        cs3.starts[idx(plain)].firstOrder = { kind: 'hold', lat: plain.lat + 0.3, lon: plain.lon + 0.3 };
        M.model.set(C(), 'careerStarts', cs3, 'test');
        openRow(plain);
        const rh = M.draw.orderRing(M.tables.openStart());
        ok(rh && rh.r === M.vocab.firstOrderDefaults.radiusNm && Math.abs(rh.at[0] - plain.lat - 0.3) < 1e-6, 'hold: round its place, the game\'s 60', rh);
    });
    // (A raid's port: one with an enemy lane into it (LaneInto), by the host's lanes; another warned.)
    await t('a raid offers only the ports an enemy lane runs into, once the lanes are known', async () => {
        await until(() => S.lanes.list && S.lanes.key === S.lanes.now, 60000, 'the host\'s lanes did not come');
        const sideId = M.tables.rows('careerStarts')[idx(plain)].side.id, lanes = S.lanes.list;
        const into = id => lanes.some(l => l.side !== sideId && l.to === id), laneless = C().bases.find(b => b.side !== sideId && !into(b.id));
        const cs = M.clone(C().careerStarts);
        cs.starts[idx(plain)].firstOrder = laneless ? { kind: 'raid', base: laneless.id } : { kind: 'raid' };
        M.model.set(C(), 'careerStarts', cs, 'test');
        openRow(plain);
        const offered = [...orderEl(plain, 'base').options].map(o => o.value).filter(v => v && v !== (laneless && laneless.id));
        ok(offered.length && offered.every(into), 'each offered port has an enemy lane into it', offered.filter(v => !into(v)));
        if (laneless) ok(new RegExp(`No enemy lane runs into ${reEsc(laneless.name)}: the game gives a hold of the area instead`).test(tbGrid().querySelector('tr.orderrow').textContent), 'a port with none: kept, warned');
    });
    await t('hours not whole: the game counts whole hours, said', () => {
        openRow(seaOrder); tbSet(orderEl(seaOrder, 'hours'), '12.5');
        ok(startOf(JSON.parse(json()), seaOrder).firstOrder.hours === 12.5 && /The game counts whole hours: 12.5 counts as 12/.test(tbGrid().querySelector('tr.orderrow').textContent), 'written, warned');
    });
    // (On land: moved within the host's 60 nm only, to a submarine's depth for a submarine start; else it stays ashore.)
    await t('a start dropped on land: the game\'s move to open water said, with its numbers', () => {
        const b = C().bounds, isLand = M.maps.isLand;
        let p = null;
        for (let la = b.latMin + 1; la < b.latMax - 1 && !p; la += 0.5) for (let lo = b.lonMin + 1; lo < b.lonMax - 1 && !p; lo += 0.5) if (isLand(la, lo) && isLand(la + 0.1, lo) && isLand(la, lo + 0.1)) p = [la, lo];
        if (!p) return skip('land', 'none');
        show(); S.say(''); M.tablesModule.moveStart(plain.id, p[0], p[1]);
        const snap = M.vocab.careerStartSnap, sub = plain.kind === 'sub';
        ok(snap && snap.nm === 60 && snap.subDepthM === 30 && snap.depthM === 20, 'the game\'s numbers, from the host', snap);
        ok(said().includes(`within ${snap.nm} nm (at least ${sub ? snap.subDepthM : snap.depthM} m deep`) && /with none that near it stays ashore/.test(said()), 'said', said());
    });
    // (Water shallower than the start needs, not land: moved by the game too (NavGrid.IsOpenWater on the same heightmap).)
    await t('a start dropped in shallow water: the game\'s move said; in deep water nothing', () => {
        const b = C().bounds, snap = M.vocab.careerStartSnap, need = plain.kind === 'sub' ? snap.subDepthM : snap.depthM;
        let shallow = null, deep = null;
        for (let la = b.latMin + 1; la < b.latMax - 1 && !(shallow && deep); la += 0.25)
            for (let lo = b.lonMin + 1; lo < b.lonMax - 1 && !(shallow && deep); lo += 0.25) {
                if (M.maps.isLand(la, lo)) continue;
                if (!shallow && !M.maps.openWater(la, lo, need)) shallow = [la, lo];
                if (!deep && M.maps.openWater(la, lo, 1000)) deep = [la, lo];
            }
        if (!shallow) return skip('shallow water', 'none found');
        show(); S.say(''); M.tablesModule.moveStart(plain.id, shallow[0], shallow[1]);
        ok(said().startsWith(`In water shallower than ${need} m`) && said().includes(`within ${snap.nm} nm`), 'said', said());
        if (deep) { S.say(''); M.tablesModule.moveStart(plain.id, deep[0], deep[1]); ok(!said(), 'deep water: nothing said', said()); }
    });
    // (Enter in a name box commits it, no line break.)
    await t('Enter in a start\'s name box commits it', () => {
        show();
        const box = tbGrid().querySelector('td.wrapname textarea');
        box.focus();
        const e = new F.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
        box.dispatchEvent(e);
        ok(e.defaultPrevented && F.document.activeElement !== box, 'no line break, the box left (its change written)');
    });
    // (Below 1500 px the list of tables folds away while Career starts stands beside the globe; TABLES ▾ lays it over the table.
    // ((P2c part 3) The button reads "TABLES ▾", one of the editor's own buttons, and a click on it again closes the list.)
    await t('the list of tables folds away beside the globe, and comes back whole', () => {
        show();
        const list = $p('tbList'), fold = $p('tbFold'), wide = F.innerWidth >= 1500;
        ok(fold.textContent === 'TABLES ▾' && fold.classList.contains('btn'), 'its words, no glyph; the editor\'s own button', fold.outerHTML);
        if (wide) return ok(F.getComputedStyle(list).display !== 'none', 'wide enough: the list stands beside the table');
        ok(F.getComputedStyle(list).display === 'none' && F.getComputedStyle(fold).display !== 'none', 'folded, its button shown');
        fold.click();
        ok(F.getComputedStyle(list).display !== 'none', 'a click opens it');
        const fb = fold.getBoundingClientRect(), top = F.document.elementFromPoint(fb.left + fb.width / 2, fb.top + fb.height / 2);
        ok(top === fold || fold.contains(top), 'the open list leaves the button in sight, to be clicked', top && (top.id || top.className));
        fold.click();
        ok(F.getComputedStyle(list).display === 'none', 'a click on the button again closes it');
        fold.click();
        const cut = [...list.querySelectorAll('.row span')].filter(s => s.scrollWidth > s.clientWidth + 1).map(s => s.textContent);
        ok(F.getComputedStyle(list).display !== 'none' && !cut.length && !list.querySelector('.part b').textContent.includes('\n') && list.querySelector('.part').getBoundingClientRect().height < 60,
           'shown over the table, every name whole', cut);
        tbGrid().dispatchEvent(new F.MouseEvent('mousedown', { bubbles: true }));
        ok(F.getComputedStyle(list).display === 'none', 'a press on the table folds it');
        fold.click();
        list.querySelector('.row[data-t="careerStarts"]').click();
        ok(F.getComputedStyle(list).display === 'none', 'a choice folds it again');
        M.tables.show('ranks');
        ok(F.getComputedStyle(list).display !== 'none' && F.getComputedStyle(fold).display === 'none', 'another table: the list beside it as before');
    });
    await t('PICK ON THE GLOBE shows it is waiting for the click, and Esc stops it', () => {
        noOrder(); openRow(plain); tbSet(orderEl(plain, 'kind'), 'hold');
        tbGrid().querySelector(`[data-orderpick="${idx(plain)}"]`).click();
        const on = tbGrid().querySelector(`[data-orderpick="${idx(plain)}"]`);
        ok(S.orderPick && on.classList.contains('on') && /CLICK THE GLOBE · ESC TO STOP/.test(on.textContent), 'lit, its words', on.outerHTML);
        $p('tables').dispatchEvent(new F.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
        const off = tbGrid().querySelector(`[data-orderpick="${idx(plain)}"]`);
        ok(!S.orderPick && off && !off.classList.contains('on') && /PICK ON THE GLOBE/.test(off.textContent), 'Esc: back as it was');
    });
    // (The squares over the forces at sea; every name of the starts whole in the globe that shows.)
    await t('the open start\'s squares are drawn over the forces at sea', () => {
        const f = C().forces.find(x => x.at && R.insideBounds(x.at[0], x.at[1]));
        if (!f) return skip('a force at sea', 'none');
        const cs = M.clone(C().careerStarts);
        Object.assign(cs.starts[idx(plain)], { lat: f.at[0], lon: f.at[1] });
        M.model.set(C(), 'careerStarts', cs, 'test');
        openRow(plain); look(f.at[0], f.at[1], 30);
        const kinds = S.hits.map(h => h.kind);
        ok(kinds.lastIndexOf('force') >= 0 && kinds.indexOf('startHandle') > kinds.lastIndexOf('force'), 'after the forces', [kinds.lastIndexOf('force'), kinds.indexOf('startHandle')]);
    });
    await t('every name of the starts drawn whole on the globe beside the window', () => {
        const cv = $p('over'), proto = F.CanvasRenderingContext2D.prototype, of = proto.fillText, names = new Set(starts().map(s => s.name));
        const isOurs = s => names.has(s) || / \(start\)$/.test(s) || / within \d/.test(s) || /^Raid the lanes into /.test(s);
        const bad = [];
        let drawn = 0;
        show();
        const right = $p('tables').getBoundingClientRect().right - $p('map').getBoundingClientRect().left;
        for (const s of starts()) {
            M.tables.openOrder(s.id, false);
            const f = s.kind === 'air' ? M.model.base(s.base) : s;
            for (const z of [18, 40]) {
                M.Globe.view.ppd = z;
                const box = $p('map').getBoundingClientRect();
                M.Globe.bring({ lat: f.lat, lon: cont(f.lon) }, (right + box.width) / 2, box.height / 2);
                const got = [];
                proto.fillText = function (t, x, y) { if (this.canvas === cv && isOurs(String(t))) { const w = this.measureText(t).width, l = this.textAlign === 'center' ? x - w / 2 : x; got.push([t, l, l + w, y]); } return of.apply(this, arguments); };
                try { M.draw.paint(); } finally { proto.fillText = of; }
                const [w, h] = M.Globe.size();
                for (const [t, x0, x1, y] of got) { drawn++; if (x0 < right || x1 > w || y < 0 || y > h) bad.push(`${t}@${z}: ${Math.round(x0)}-${Math.round(x1)}`); }
            }
        }
        ok(drawn > 0 && !bad.length, 'none off the globe or under the window', [drawn, bad.slice(0, 6)]);
    });
    // (At 1280 px the names read whole: the design page's 190 px, and the whole name as the box's title.)
    await t('the start names read whole in the window beside the globe', () => {
        show();
        // (A box of two lines: a long name wraps in it.)
        const inputs = [...tbGrid().querySelectorAll('td.txt [data-c="name"]')];
        ok(inputs.length === starts().length && inputs.every(el => el.title === el.value), 'each with its name as its title');
        const cut = inputs.filter(el => el.clientWidth < 180 || el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1).map(el => el.value);
        ok(!cut.length, 'none cut', cut);
        ok(tbGrid().scrollWidth <= tbGrid().clientWidth + 1, 'no sideways scroll', [tbGrid().scrollWidth, tbGrid().clientWidth]);
        tbSet(inputs[0], 'Two\nlines ');
        ok(C().careerStarts.starts[0].name === 'Two lines', 'a line break typed in it is written as a space: one line of text', C().careerStarts.starts[0].name);
    });
}

// ==== (Campaign editor 1.1, P2c, part 1) Places and per-object fields (the design page
// tools/GlobeEditor/places.html, parts A, B, C and G): Setup's seed, ticks, enemy AI, cable tap and map labels; a base's supply and war aims;
// an airfield's field in battle with its runway on the globe; the war plan and map labels tables. Each control edits the scene's copy, is one
// undo step and undo gives back the exact campaign; each refusal (the loader's, CampaignDefinition) changes nothing and says why. ====
// A handle drawn on the globe (S.hits) carried by the pointer to a point of the screen ([x, y] in the map's pixels, or by [dx, dy] with by).
function dragHit(kind, to, by) {
    const h = M.S.hits.find(x => x.kind === kind);
    if (!h) throw new Error(`No ${kind} drawn on the globe.`);
    const map = $p('map'), box = map.getBoundingClientRect(), a = [box.left + h.x, box.top + h.y];
    const b = by ? [a[0] + to[0], a[1] + to[1]] : [box.left + to[0], box.top + to[1]];
    mouse(map, 'mousemove', a[0], a[1], 0);
    mouse(map, 'mousedown', a[0], a[1]);
    mouse(map, 'mousemove', (a[0] + b[0]) / 2, (a[1] + b[1]) / 2);
    mouse(map, 'mousemove', b[0], b[1]);
    mouse(map, 'mouseup', b[0], b[1], 0);
    M.draw.paint();
}

async function placesTests() {
    const R = M.R, S = M.S, has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
    await until(() => M.R.allUnits().length > 0, 60000, 'the game\'s units did not come');
    const errors0 = errorsOf(await checkNow());
    const loads = async what => {
        const a = await checkNow();
        ok(errorsOf(a) === errors0, `${what}: the game loads it as before (its loader and Validate)`, (a.errors || []).map(e => e.text).filter(e => !errors0.includes(e)).slice(0, 4));
    };
    const viaWindow = (key, v) => () => { tool('setup'); setKey(key, v); };
    const viaModel = (key, v) => () => { tool('setup'); if (!M.campaign.setup.change({ dataset: { key }, value: v })) throw new Error(`The window takes no ${key}.`); };
    const opened = b => { tool('bases'); select('base', M.model.base(b.id)); M.draw.paint(); };
    const viaBase = (b, key, v) => () => { opened(b); setKey(key, v); };
    const baseModel = (b, key, v) => () => { opened(b); if (!M.bases.bases.change({ dataset: { key }, value: v })) throw new Error(`The window takes no ${key}.`); };
    const baseOf = (j, b) => j.bases.find(x => x.id === b.id);
    // (A refusal after a setup of its own: the setup's edits are not what is measured.)
    const refusedAfter = async (name, setup, act, want) => t(name, async () => {
        await setup();
        const before = json(), depth = M.model.depth();
        S.say('');
        let thrown = '';
        try { await act(); } catch (error) { thrown = error.message; }
        ok(json() === before && M.model.depth() === depth, `${name}: changes nothing`);
        const text = thrown || said();
        ok(want instanceof RegExp ? want.test(text) : text.includes(want), `${name}: says "${want}"`, `it said: "${text}"`);
    });

    // ---- Nothing written by looking ----
    await t('every new control shown changes nothing, and a save with no edit leaves campaign.json byte for byte', async () => {
        const before = await fileText(M.model.folder), depth = M.model.depth();
        tool('setup');
        const fl = q1('[data-key="ai.frontLat"]');
        fl.dispatchEvent(new F.FocusEvent('focusin', { bubbles: true }));
        M.draw.paint();
        fl.dispatchEvent(new F.FocusEvent('focusout', { bubbles: true }));
        const shown = [...C().bases.filter(b => b.kind === 'AirBase').slice(0, 25), ...C().bases.filter(b => b.kind !== 'AirBase').slice(0, 15)];
        for (const b of shown) opened(b);
        tool('tables'); M.tables.show('warPlan'); M.tables.show('labels');
        ok(json() === baseline && M.model.depth() === depth, 'the campaign as it loaded', firstDifference(JSON.parse(json()), JSON.parse(baseline)));
        S.setTool(null);
        const saved = await M.S.save();
        ok(saved && saved.ok, 'saved', saved && saved.errors);
        const after = await fileText(M.model.folder);
        ok(after === before, 'campaign.json byte for byte', after === before ? '' : firstDifference(JSON.parse(after), JSON.parse(before)) || 'the layout differs');
    });
    await t('the host gives each airbase model its variants and room, and no other land unit any', () => {
        const models = (M.vocab.airbaseModels || []).map(a => a.unit), withFacts = R.allUnits().filter(u => u.airbase);
        ok(withFacts.length === models.length && withFacts.every(u => models.includes(u.id) && u.kind === 'land'), 'one each, the models only', withFacts.map(u => u.id));
        ok(withFacts.every(u => u.airbase.variants.length > 0 && u.airbase.variants.some(v => v.id === 'Default') && u.airbase.room >= 0), 'each with its variants and room', withFacts.map(u => [u.id, u.airbase.variants.length, u.airbase.room]));
        const small = R.unitInfo('airfield_small_1');
        ok(small && small.airbase && small.airbase.room === 48 && small.airbase.variants.some(v => v.id === 'Variant5'), 'airfield_small_1: 48 aircraft, Variant5 among its variants', small && small.airbase);
        const v = M.vocab;
        ok(v.startShare && v.startShare.min === 0.3 && v.startShare.max === 0.6 && v.startShare.taken === 0.55 && v.fieldMostOffNm === 10 && v.fieldNoModelRoom === 48 && v.frontLatDefault === 25
            && v.warPlanDays === 10 && v.labelFontSize === 28, 'the defaults the page says, from the host', [v.startShare, v.fieldMostOffNm, v.fieldNoModelRoom, v.frontLatDefault, v.warPlanDays, v.labelFontSize]);
    });

    // ---- A: Setup's seed and ticks ----
    const seed0 = C().seed;
    await path('Random seed typed', viaWindow('seed', 'Test seed'), async j => { ok(j.seed === 'Test seed', 'the seed', j.seed); await loads('a seed'); });
    if (typeof seed0 === 'string' && seed0.trim()) {
        await path('Random seed emptied: the name again', viaWindow('seed', ' '), j => ok(!has(j, 'seed'), 'no seed in the file', j.seed));
        await t('KEEP TODAY\'S DRAWS is not offered with a seed set', () => { tool('setup'); ok(!q1('[data-act="keepDraws"]'), 'no button'); });
    } else {
        await path('KEEP TODAY\'S DRAWS writes the name in', () => { tool('setup'); press('[data-act="keepDraws"]'); }, j => ok(j.seed === j.name, 'the seed is the name', [j.seed, j.name]));
        await t('a blank seed on a campaign with none writes nothing', () => { tool('setup'); setKey('seed', '  '); ok(json() === baseline && M.model.depth() === 0, 'nothing written'); });
    }
    {
        const was = C().comingSoon === true;
        await path('the comingSoon tick', () => { tool('setup'); press('[data-tick="comingSoon"]'); }, j => {
            ok(was ? !has(j, 'comingSoon') : j.comingSoon === true, was ? 'taken out' : 'written true', j.comingSoon);
        });
    }
    // (No tutorial control in the editor: its key stays in the file as it is.)
    await t('Setup has no Tutorial tick', () => { tool('setup'); ok(!q1('[data-tick="tutorial"]') && !/allied fleets' losses are never made good/.test(body().textContent), 'no tick, no words of it'); });

    // ---- A: the enemy AI ----
    const ai0 = frozen(C().ai) || {};
    await t('Front latitude: the game\'s 25 shown when none is written', () => {
        tool('setup');
        const el = q1('[data-key="ai.frontLat"]');
        ok(el && el.placeholder === String(M.vocab.frontLatDefault) && el.value === (has(ai0, 'frontLat') ? String(ai0.frontLat) : ''), 'the field: its value, the game\'s 25 under it', el && [el.value, el.placeholder]);
        ok(/the game's: 25/.test(el.parentElement.textContent), 'said beside it', el.parentElement.textContent);
    });
    await path('Front latitude typed', viaWindow('ai.frontLat', '31.5'), async j => {
        ok(j.ai.frontLat === 31.5, 'the latitude', j.ai);
        ok(JSON.stringify(Object.keys(j.ai).filter(k => k !== 'frontLat')) === JSON.stringify(Object.keys(ai0).filter(k => k !== 'frontLat')), 'the AI\'s other keys kept', j.ai);
        await loads('a front latitude');
    });
    // ((P2c) Its last key taken out, the "ai" block goes with it.)
    if (has(ai0, 'frontLat')) await path('Front latitude emptied: the game\'s', viaWindow('ai.frontLat', ''), j => {
        ok(!has(j.ai || {}, 'frontLat'), 'taken out', j.ai);
        ok(Object.keys(ai0).length === 1 ? !has(j, 'ai') : has(j, 'ai'), 'an emptied "ai" goes, one with other keys stays', j.ai);
    });
    else await t('Front latitude emptied on a campaign with none writes nothing', () => { tool('setup'); setKey('ai.frontLat', ''); ok(json() === baseline, 'nothing written'); });
    await path('the "ai" block emptied by its last tick goes', () => { tool('setup'); press('[data-tick="ai.hold"]'); }, j => ok(!has(j, 'ai'), 'no "ai"', j.ai),
        { setup: () => M.model.set(C(), 'ai', { hold: true }, 'test') });
    await refused('Front latitude: not a number', viaModel('ai.frontLat', 'north'), 'number of degrees');
    await t('the front latitude is drawn on the globe only while its field is in use', () => {
        tool('setup');
        const el = q1('[data-key="ai.frontLat"]');
        ok(S.frontLine == null, 'none before');
        el.dispatchEvent(new F.FocusEvent('focusin', { bubbles: true }));
        ok(S.frontLine === (has(ai0, 'frontLat') ? ai0.frontLat : M.vocab.frontLatDefault), 'its latitude while the field is in use', S.frontLine);
        typeKey('ai.frontLat', '40');
        ok(S.frontLine === 40, 'it follows what is typed', S.frontLine);
        el.dispatchEvent(new F.FocusEvent('focusout', { bubbles: true }));
        ok(S.frontLine == null, 'gone when the field is left', S.frontLine);
        ok(json() === baseline, 'typing alone writes nothing');
    });
    await path('Game master tick', () => { tool('setup'); press('[data-tick="ai.gameMaster"]'); },
        j => ok(ai0.gameMaster === false ? !has(j.ai, 'gameMaster') : j.ai.gameMaster === false, 'off: false; back on: the key goes', j.ai));
    await path('Starts held tick', () => { tool('setup'); press('[data-tick="ai.hold"]'); },
        j => ok(ai0.hold === true ? !has(j.ai, 'hold') : j.ai.hold === true, 'on: true; off: the key goes', j.ai));
    await path('Crossings from: a port picked', () => { tool('setup'); press('[data-act="addCross"][data-arg="crossFrom"]'); press('[data-act="pickCross"]'); }, j => {
        const list = j.ai.crossFrom || [], id = list[list.length - 1], b = M.model.base(id);
        ok(list.length === (ai0.crossFrom || []).length + 1 && b && b.kind !== 'AirBase', 'one more, a port or naval base', list);
    });
    const port = C().bases.find(b => b.kind !== 'AirBase');
    await path('Crossings from: the last one taken out, the list goes', () => { tool('setup'); press(`[data-act="unCross"][data-arg="crossFrom|${port.id}"]`); },
        j => ok(!has(j.ai, 'crossFrom'), 'no crossFrom', j.ai), { setup: () => M.model.set(C().ai, 'crossFrom', [port.id], 'test') });
    const regions = (M.model.regions && M.model.regions.regions) || [];
    if (regions.length) {
        await path('Bound for: a sea region picked', () => { tool('setup'); press('[data-act="addCross"][data-arg="crossTo"]'); press('[data-act="pickCross"]'); }, j => {
            const list = j.ai.crossTo || [];
            ok(list.length === (ai0.crossTo || []).length + 1 && regions.some(r => r.id === list[list.length - 1]), 'a region of the campaign\'s, by its id', list);
        });
        await t('Bound for: the regions named as their file names them', () => {
            tool('setup'); press('[data-act="addCross"][data-arg="crossTo"]');
            const names = [...body().querySelectorAll('[data-act="pickCross"] .name')].map(n => n.textContent);
            ok(names.length && names.every(n => regions.some(r => r.name === n)), 'the regions\' names', names.slice(0, 5));
        });
    } else skip('Bound for: a sea region picked', 'no sea regions');

    // ---- A: the cable tap ----
    const tap0 = frozen(C().cableTap);
    if (tap0) {
        await path('Cable tap: its name', viaWindow('tap.name', 'Test cable'), j => ok(j.cableTap.name === 'Test cable' && j.cableTap.story === tap0.story, 'the name, the story kept', j.cableTap));
        await path('Cable tap: its sea', viaWindow('tap.sea', 'Test sea'), j => ok(j.cableTap.sea === 'Test sea', 'the sea', j.cableTap));
        await path('Cable tap: its name emptied, the order\'s title as the game words it', viaWindow('tap.name', ''), j => {
            ok(!has(j.cableTap, 'name'), 'taken out', j.cableTap);
            const text = body().textContent;
            ok(text.includes('The order reads "Tap the  cable"') && /its messages say "the enemy cable"/.test(text) && q1('[data-key="tap.name"]').placeholder === 'none', 'the gap in its title said, no made-up default', text.slice(0, 200));
        });
        await t('Cable tap: its place to two decimals, as stored', () => { tool('setup'); ok(body().textContent.includes(`${Math.abs(tap0.lat).toFixed(2)}° `), 'two decimals', tap0.lat); });
        await t('Cable tap with no story: the Texts window shows the game\'s own sentence', () => {
            M.model.edit(C().cableTap, 'test', o => { delete o.story; });
            tool('setup'); press('[data-act="tapStory"]');
            const ta = $p('txFields').querySelector('textarea');
            ok(ta && ta.placeholder === 'The enemy\'s cable can be tapped.' && /The enemy's cable can be tapped\./.test($p('txPaper').textContent), 'grey, in the box and on the paper', [ta && ta.placeholder, $p('txPaper').textContent.slice(0, 120)]);
        });
        await t('the cable tap on the globe: named as the game names it', () => {
            tool('setup'); look(tap0.lat, tap0.lon, 30);
            const h = S.hits.find(x => x.kind === 'tap');
            ok(h && h.name === `Cable tap: ${tap0.name}` && h.more.includes(`Tap the ${tap0.name} cable`), 'its name, its order\'s title', h && [h.name, h.more]);
            M.model.edit(C().cableTap, 'test', o => { delete o.name; });
            M.draw.paint();
            const n = S.hits.find(x => x.kind === 'tap');
            ok(n && n.name === 'Cable tap (no name)' && n.more.includes('Tap the  cable'), 'none: no made-up name', n && [n.name, n.more]);
        });
        await path('Cable tap: dragged on the globe', () => { tool('setup'); dragMap([tap0.lat, tap0.lon], [tap0.lat + 0.6, cont(tap0.lon) + 0.6], 60); },
            // (A pixel at 60 px a degree is 0.02° of latitude, and up to 0.06° of longitude at the Barents' 70°N.)
            j => ok(Math.abs(j.cableTap.lat - tap0.lat - 0.6) < 0.05 && Math.abs(cont(j.cableTap.lon) - cont(tap0.lon) - 0.6) < 0.12 && j.cableTap.story === tap0.story, 'where it was dropped', [j.cableTap.lat, j.cableTap.lon]));
        await refused('Cable tap: dropped outside the theatre', () => M.campaign.moveTap(C().bounds.latMax + 2, C().bounds.lonMin), R.OUTSIDE);
        await path('REMOVE THE TAP', () => { tool('setup'); press('[data-act="removeTap"]'); }, async j => { ok(!has(j, 'cableTap'), 'no cableTap', j.cableTap); await loads('no cable tap'); });
        await t('EDIT ITS STORY IN TEXTS opens the tap\'s story', () => {
            tool('setup'); press('[data-act="tapStory"]');
            const sel = $p('txList') && $p('txList').querySelector('.row.sel');
            ok(S.tool === 'texts' && M.texts.isOpen && sel && sel.dataset.i === 'cableTap', 'the Texts window, on the cable tap', sel && sel.dataset.i);
        });
    } else skip('Cable tap: its fields', 'none in this campaign');
    // ((P2c) A new tap: its name and sea asked in the page's own window and written with its place, on the sea.)
    const noTap = () => { if (C().cableTap) M.model.set(C(), 'cableTap', undefined, 'test'); };
    const b0 = C().bounds, seaRegions = (M.model.regions && M.model.regions.regions) || [];
    await path('ADD A CABLE TAP: its name and sea asked, written with its place on the sea', async () => {
        tool('setup'); press('[data-act="addTap"]');
        ok($p('dialog').classList.contains('open') && $p('dialogName'), 'the page\'s own window asks');
        $p('dialogName').value = 'Test cable'; $p('dialogName').dispatchEvent(new F.Event('input', { bubbles: true }));
        ok(/Tap the Test cable cable/.test($p('dialogShown').textContent), 'the order\'s title shown as it is typed', $p('dialogShown').textContent);
        const pick = $p('dialogPick'), sea = pick && [...pick.options].map(o => o.value).find(v => v);
        if (sea) pick.value = sea;
        $p('dialog').querySelector('[data-answer="0"]').click();
        await pause(30);
    }, j => {
        const t = j.cableTap, sea = seaRegions.length ? seaRegions.map(r => r.name) : [];
        ok(t && t.name === 'Test cable' && Object.keys(t).join() === (seaRegions.length ? 'name,sea,lat,lon' : 'name,lat,lon') && (!seaRegions.length || sea.includes(t.sea)), 'name, sea, place', t);
        ok(t && R.insideBounds(t.lat, t.lon) && !M.maps.isLand(t.lat, cont(t.lon)) && Math.round(t.lat * 100) === t.lat * 100, 'inside the theatre, on the sea, two decimals', t);
    }, { setup: noTap });
    await refusedAfter('ADD A CABLE TAP: CANCEL adds nothing', noTap, async () => { tool('setup'); press('[data-act="addTap"]'); $p('dialog').querySelector('[data-answer="1"]').click(); await pause(30); S.say('nothing', true); }, 'nothing');
    let landAt = null;
    for (let la = b0.latMin + 0.5; la < b0.latMax && !landAt; la += 0.5)
        for (let lo = b0.lonMin + 0.5; lo < b0.lonMax && !landAt; lo += 0.5)
            if (M.maps.isLand(la, lo) && M.maps.isLand(la + 0.1, lo) && M.maps.isLand(la, lo + 0.1) && M.maps.seaNear(la, lo, R.insideBounds)) landAt = [la, lo];
    if (landAt) await path('ADD A CABLE TAP over land: put on the nearest sea', async () => { tool('setup'); look(landAt[0], landAt[1], 20); await M.campaign.addTap({ name: 'Test cable', sea: '' }); },
        j => ok(j.cableTap && !M.maps.isLand(j.cableTap.lat, cont(j.cableTap.lon)) && M.L.nm(j.cableTap.lat, cont(j.cableTap.lon), landAt[0], landAt[1]) <= 151, 'on the sea within 150 nm', [j.cableTap, landAt]),
        { setup: noTap });
    else skip('ADD A CABLE TAP over land', 'no land in the theatre');
    let inland = null;
    for (let la = b0.latMin + 0.5; la < b0.latMax && !inland; la += 1)
        for (let lo = b0.lonMin + 0.5; lo < b0.lonMax && !inland; lo += 1)
            if (M.maps.isLand(la, lo) && !M.maps.seaNear(la, lo, R.insideBounds)) inland = [la, lo];
    // ((P2c) A tap on land is never refused (the loader asks only the bounds): put where the view is, Setup warning by the game's ring.)
    if (inland) await path('ADD A CABLE TAP far inland: put there after all, with a warning', async () => { tool('setup'); look(inland[0], inland[1], 20); await M.campaign.addTap({ name: 'Test', sea: '' }); },
        j => {
            ok(j.cableTap && M.maps.isLand(j.cableTap.lat, cont(j.cableTap.lon)), 'on land, where the view is', j.cableTap);
            ok(/On land, with no sea within 30 nm: no submarine can reach it\./.test(body().textContent) && q1('.note.warn'), 'Setup warns in sand', body().textContent.slice(0, 120));
        }, { setup: noTap });
    else skip('ADD A CABLE TAP far inland', 'no place 150 nm from the sea');
    if (landAt) await path('a cable tap dragged onto land: taken, with a warning', () => { tool('setup'); M.campaign.moveTap(landAt[0], landAt[1]); },
        j => ok(M.maps.isLand(j.cableTap.lat, cont(j.cableTap.lon)) && /On land/.test(body().textContent), 'on land, warned', j.cableTap),
        { setup: () => { if (!C().cableTap) M.model.set(C(), 'cableTap', { name: 'Test', lat: b0.latMin + 1, lon: b0.lonMin + 1 }, 'test'); } });
    await t('the dialog\'s live title keeps the gap of an empty name', () => {
        tool('setup'); noTap(); press('[data-act="addTap"]');
        const shown = $p('dialogShown');
        ok(shown.textContent === '"Tap the  cable"' && F.getComputedStyle(shown).whiteSpace.startsWith('pre'), 'two spaces, shown', [shown.textContent, F.getComputedStyle(shown).whiteSpace]);
        $p('dialog').querySelector('[data-answer="1"]').click();
    });
    await t('the Texts paper is headed with the order\'s title, the gap kept', () => {
        if (!C().cableTap) M.model.set(C(), 'cableTap', { lat: b0.latMin + 1, lon: b0.lonMin + 1 }, 'test');
        M.model.edit(C().cableTap, 'test', o => { delete o.name; });
        tool('setup'); press('[data-act="tapStory"]');
        const head = $p('txPaper').querySelector('.head');
        ok(head && head.textContent === 'TAP THE  CABLE' && F.getComputedStyle(head).whiteSpace.startsWith('pre'), 'what the player sees', head && head.textContent);
    });
    await t('the status line says Undone after an undo, never the step\'s own words', async () => {
        tool('setup');
        noTap();
        look(port.lat, port.lon, 20);      // (by a port: the sea is near)
        await M.campaign.addTap({ name: 'Test cable', sea: '' });
        ok(/drag it onto its cable/.test(said()), 'the add said its words', said());
        M.model.undo();
        ok(/^Undone: A cable tap/.test(said()), 'the undo said instead', said());
    });

    // ---- A: map labels ----
    await t('MAP LABELS: its count, and OPEN THE TABLE opens the labels', () => {
        tool('setup');
        const n = (C().labels || []).length;
        ok([...body().querySelectorAll('h4')].some(h => /map labels/i.test(h.textContent) && h.textContent.includes(`· ${n}`)), 'the count', n);
        press('[data-act="openLabels"]');
        ok(S.tool === 'tables' && M.tables.isOpen && M.tables.current() === 'labels', 'the Tables window on Map labels', [S.tool, M.tables.current()]);
    });

    // ---- B: a base's supply and war aims ----
    const plain = frozen(C().bases.find(b => b.kind !== 'AirBase' && !has(b, 'startShare') && !has(b, 'stores') && !(b.notObjectiveFor || []).length && !R.sideHeld(b)));
    const other = C().sides.find(s => s.id !== plain.side);
    await path('Stocks at the start typed', viaBase(plain, 'startShare', '75'), async j => { ok(baseOf(j, plain).startShare === 0.75, 'a share of 1', baseOf(j, plain)); await loads('stocks at the start'); });
    for (const bad of ['120', '-5']) await refused(`Stocks at the start ${bad} %`, viaBase(plain, 'startShare', bad), '0 to 100 %');
    await t('Stocks at the start: blank says the game\'s rule', () => {
        opened(plain);
        ok(/30 to 60 %, or 55 % if the base was taken before the start/.test(body().textContent), 'the draw, and a base taken before the start', body().textContent.slice(0, 300));
    });
    const shared = frozen(C().bases.find(b => typeof b.startShare === 'number' && b.startShare > 0));
    if (shared) {
        await t('Stocks at the start shown as a % of the target', () => { opened(shared); const el = q1('[data-key="startShare"]'); ok(el.value === String(R.sharePercent(shared.startShare)), 'its %', [el.value, shared.startShare]); });
        await path('Stocks at the start emptied: the game draws', viaBase(shared, 'startShare', ''), j => ok(!has(baseOf(j, shared), 'startShare'), 'taken out', baseOf(j, shared)));
    } else skip('Stocks at the start shown as a %', 'no base has one');
    const cls = M.vocab.supplyClasses[0];
    await path('Extra stores: a class added', viaBase(plain, 'addStore', cls), j => ok(JSON.stringify(baseOf(j, plain).stores) === JSON.stringify({ [cls]: 1 }), 'the class at 1', baseOf(j, plain).stores));
    const withStores = () => M.model.edit(M.model.base(plain.id), 'test', o => { o.stores = { [cls]: 5 }; });
    await path('Extra stores: a count typed', viaBase(plain, `store.${cls}`, '160'), j => ok(baseOf(j, plain).stores[cls] === 160, 'the count', baseOf(j, plain).stores), { setup: withStores });
    for (const bad of ['0', '2.5', ''])
        await refusedAfter(`Extra stores: a count of "${bad}"`, withStores, viaBase(plain, `store.${cls}`, bad), 'whole number above 0');
    await path('Extra stores: the last class taken out, the stores go', () => { opened(plain); press(`[data-act="unStore"][data-arg="${cls}"]`); },
        j => ok(!has(baseOf(j, plain), 'stores'), 'no stores', baseOf(j, plain)), { setup: withStores });
    await t('Extra stores: offered from the host\'s supply classes, never None', () => {
        opened(plain);
        const opts = [...q1('select[data-key="addStore"]').options].map(o => o.value).filter(Boolean);
        ok(JSON.stringify(opts) === JSON.stringify(M.vocab.supplyClasses) && !opts.includes('None'), 'the host\'s list', opts);
    });
    await path('Not a target for the other side', () => { opened(plain); press(`[data-tick="nof.${other.id}"]`); },
        async j => { ok(JSON.stringify(baseOf(j, plain).notObjectiveFor) === JSON.stringify([other.id]), 'that side', baseOf(j, plain).notObjectiveFor); await loads('not a target'); });
    await t('Not a target for: no tick for its own side', () => { opened(plain); ok(!q1(`[data-tick="nof.${plain.side}"]`) && q1(`[data-tick="nof.${other.id}"]`), 'the other side\'s only'); });
    await refused('Not a target for its own side', () => { opened(plain); M.bases.bases.click(null, { tick: `nof.${plain.side}` }); }, 'can\'t be spared from it');
    await path('Not a target: the last side unticked, the list goes', () => { opened(plain); press(`[data-tick="nof.${other.id}"]`); },
        j => ok(!has(baseOf(j, plain), 'notObjectiveFor'), 'no notObjectiveFor', baseOf(j, plain)), { setup: () => M.model.edit(M.model.base(plain.id), 'test', o => { o.notObjectiveFor = [other.id]; }) });
    await path('A side change takes the new side out of its "not a target"', () => M.bases.setSide(M.model.base(plain.id), other.id),
        j => ok(!has(baseOf(j, plain), 'notObjectiveFor') && baseOf(j, plain).side === other.id, 'never spared from its own side', baseOf(j, plain)),
        { setup: () => M.model.edit(M.model.base(plain.id), 'test', o => { o.notObjectiveFor = [other.id]; }) });
    const outposts0 = frozen(C().outposts);
    await path('Outpost of its side', () => { opened(plain); press('[data-tick="outpost"]'); }, async j => {
        const list = (j.outposts || {})[plain.side] || [];
        ok(list[list.length - 1] === plain.id && list.length === (((outposts0 || {})[plain.side]) || []).length + 1, 'the side\'s outposts, one more', j.outposts);
        await loads('an outpost');
    });
    await path('Outpost: the last one unticked, the list goes', () => { opened(plain); press('[data-tick="outpost"]'); },
        j => ok(!has(j, 'outposts') || !has(j.outposts, plain.side), 'no outposts of the side', j.outposts),
        { setup: () => M.model.set(C(), 'outposts', Object.assign({}, outposts0 || {}, { [plain.side]: [plain.id] }), 'test') });
    await t('Outposts: a base of the side\'s own only', () => ok(R.outpostRefused(M.model.base(plain.id), other.id) && !R.outpostRefused(M.model.base(plain.id), plain.side), 'the other side\'s refused'));
    // ((P2c) An airfield is an outpost through its port (EnemyLandingPlaces.Outpost): ticked and greyed, never written itself.)
    const linked = frozen(C().bases.find(b => b.kind === 'AirBase' && b.port && M.model.base(b.port) && M.model.base(b.port).side === b.side));
    if (linked) {
        const portOutpost = () => M.model.set(C(), 'outposts', Object.assign({}, outposts0 || {}, { [linked.side]: [linked.port] }), 'test');
        await t('Outpost: an airfield through its port shows ticked and greyed', () => {
            portOutpost(); opened(linked);
            const el = [...body().querySelectorAll('.check')].find(c => /Outpost of/.test(c.textContent));
            ok(el && el.classList.contains('on') && el.classList.contains('off') && !el.dataset.tick && el.textContent.includes(`through its port ${M.model.base(linked.port).name}`), 'ticked, greyed, its port named', el && el.outerHTML);
        });
        await refusedAfter('Outpost: an airfield through its port is not written itself', portOutpost, () => { opened(linked); M.bases.bases.click(null, { tick: 'outpost' }); }, 'through its port');
        await path('Outpost: its port ticked takes the airfield\'s own id out', () => { opened(M.model.base(linked.port)); press('[data-tick="outpost"]'); },
            j => ok(JSON.stringify(j.outposts[linked.side]) === JSON.stringify([...(((outposts0 || {})[linked.side]) || []).filter(id => id !== linked.id), linked.port]), 'the port alone', j.outposts),
            { setup: () => M.model.set(C(), 'outposts', Object.assign({}, outposts0 || {}, { [linked.side]: [...(((outposts0 || {})[linked.side]) || []), linked.id] }), 'test') });
    } else skip('Outpost: an airfield through its port', 'no airfield with a port of its side');
    await path('A side change takes the base out of its old side\'s outposts', () => M.bases.setSide(M.model.base(plain.id), other.id),
        j => ok(baseOf(j, plain).side === other.id && !((j.outposts || {})[plain.side] || []).includes(plain.id) && !((j.outposts || {})[other.id] || []).includes(plain.id), 'no outpost of either', j.outposts),
        { setup: () => M.model.set(C(), 'outposts', Object.assign({}, outposts0 || {}, { [plain.side]: [plain.id] }), 'test') });

    // ---- C: an airfield's field in battle ----
    const af = frozen(C().bases.find(b => b.kind === 'AirBase' && b.field && b.field.unit && b.port && typeof b.field.heading === 'number') || C().bases.find(b => b.kind === 'AirBase'));
    const fieldOf = j => baseOf(j, af).field || {};
    if (af.port) {
        await path('One marker with its port', () => { opened(af); press('[data-tick="colocated"]'); },
            async j => { ok(af.colocated ? !has(baseOf(j, af), 'colocated') : baseOf(j, af).colocated === true, af.colocated ? 'taken out' : 'true', baseOf(j, af)); await loads('colocated'); });
    }
    const lone = C().bases.find(b => b.kind === 'AirBase' && !b.port);
    if (lone) {
        await t('One marker with its port: no tick without a port', () => { opened(lone); ok(!q1('[data-tick="colocated"]'), 'none'); });
        await refused('One marker with its port, with none', () => { opened(lone); M.bases.bases.click(null, { tick: 'colocated' }); }, 'Only an airfield with a port');
    } else skip('One marker with its port, with none', 'every airfield has a port');
    await path('Airbase model picked', () => { opened(af); setKey('field.unit', otherOption('field.unit')); },
        async j => { ok(M.vocab.airbaseModels.some(m => m.unit === fieldOf(j).unit) && fieldOf(j).unit !== (af.field || {}).unit, 'another of the game\'s models', fieldOf(j)); await loads('a model'); });
    await refused('Airbase model: none of the game\'s', baseModel(af, 'field.unit', 'no_such_airbase'), 'none of the game\'s airbases');
    await t('Variant: the model\'s variants, from the host', () => {
        opened(af);
        const s = q1('select[data-key="field.variant"]'), unit = (af.field || {}).unit || 'airfield_small_1', want = R.unitInfo(unit).airbase.variants.map(v => v.id);
        ok(s && JSON.stringify([...s.options].map(o => o.value).filter(Boolean)) === JSON.stringify(want), 'a pick of its variants', s && [...s.options].map(o => o.value));
    });
    await path('Variant picked', () => { opened(af); setKey('field.variant', otherOption('field.variant')); }, j => ok(typeof fieldOf(j).variant === 'string' && fieldOf(j).variant.trim(), 'a variant', fieldOf(j)));
    await t('Variant: a blank name is never written', () => {
        opened(af);
        M.bases.bases.change({ dataset: { key: 'field.variant' }, value: '   ' });
        const v = (M.model.base(af.id).field || {}).variant;
        ok(v === undefined || String(v).trim() !== '', 'none, or a name: the game\'s Default or the nation\'s', M.model.base(af.id).field);
    });
    await path('Runway heading typed', viaBase(af, 'field.heading', '92'), async j => { ok(fieldOf(j).heading === 92, 'the heading, as written', fieldOf(j)); await loads('a heading'); });
    await path('Runway heading 360', viaBase(af, 'field.heading', '360'), j => ok(fieldOf(j).heading === 360, '360 taken', fieldOf(j)));
    for (const bad of ['361', '-1']) await refused(`Runway heading ${bad}`, viaBase(af, 'field.heading', bad), '0 to 360');
    await path('Aircraft room typed', viaBase(af, 'aircraftCapacity', '30'), async j => { ok(baseOf(j, af).aircraftCapacity === 30, 'the room', baseOf(j, af)); await loads('aircraft room'); });
    await refused('Aircraft room 2.5', viaBase(af, 'aircraftCapacity', '2.5'), 'whole number');
    // ((P2c) 0 or less: no loader rule refuses it; FieldLimits.Of reads it as blank, and the window says so.)
    for (const v of ['0', '-5'])
        await path(`Aircraft room ${v}: taken, read as blank`, viaBase(af, 'aircraftCapacity', v), j => {
            ok(baseOf(j, af).aircraftCapacity === +v, 'written', baseOf(j, af));
            const warn = q1('.note.warn');
            ok(warn && warn.textContent.startsWith(`${v}: the game reads this as blank: `) && warn.textContent.includes(q1('[data-key="aircraftCapacity"]').placeholder), 'said, with its real number', warn && warn.textContent);
        });
    await t('Aircraft room: blank is two thirds of the model\'s room', () => {
        opened(af);
        const unit = (af.field || {}).unit, room = unit && R.unitInfo(unit).airbase.room, want = unit ? Math.floor((room > 0 ? room : 48) * 2 / 3) : 32;
        ok(q1('[data-key="aircraftCapacity"]').placeholder === String(want), 'the game\'s number', [q1('[data-key="aircraftCapacity"]').placeholder, want]);
    });
    await t('the runway is drawn while the airfield is open, with its two handles', () => {
        opened(af); look(af.lat, af.lon, 200);
        ok(S.hits.some(h => h.kind === 'runwayMid') && S.hits.some(h => h.kind === 'runwayTurn'), 'its square and its ring');
        tool('setup'); M.draw.paint();
        ok(!S.hits.some(h => h.kind === 'runwayMid'), 'not in another tool');
    });
    await path('the runway\'s middle dragged by its square', () => { opened(af); look(af.lat, af.lon, 200); dragHit('runwayMid', [14, -10], true); }, j => {
        const f = fieldOf(j);
        ok(typeof f.lat === 'number' && typeof f.lon === 'number' && R.nmBetween(f.lat, f.lon, af.lat, cont(af.lon)) <= 10, 'both, within 10 nm of the base', f);
    });
    await refused('the runway\'s middle 12 nm out', () => { opened(af); M.bases.moveRunway(M.model.base(af.id), af.lat + 0.2, cont(af.lon)); }, 'within 10 nm');
    await path('the runway turned by its ring', () => {
        opened(af); look(af.lat, af.lon, 200);
        const mid = S.hits.find(h => h.kind === 'runwayMid'), ring = S.hits.find(h => h.kind === 'runwayTurn'), v = [ring.x - mid.x, ring.y - mid.y];
        dragHit('runwayTurn', [mid.x - v[1], mid.y + v[0]]);
    }, j => {
        const h0 = typeof (af.field || {}).heading === 'number' ? af.field.heading : 0, h = fieldOf(j).heading, d = Math.abs(((h - (h0 + 90)) % 360 + 540) % 360 - 180);
        ok(Number.isInteger(h) && h >= 0 && h < 360 && d <= 3, 'a quarter turn, a whole degree', [h0, h]);
    });
    // ((P2c) The heading's words off the runway and the base's tile at every heading: their box, 14 px high, set where runwayLabelAt
    // puts it, shares no point with the runway (5 px each side of its line, out to its ring) or the tile (11 px each way).)
    await t('the runway\'s heading words touch neither the runway nor the tile, at every heading', () => {
        const hit = [];
        for (let h = 0; h < 360; h++) {
            const dx = Math.sin(h * Math.PI / 180), dy = -Math.cos(h * Math.PI / 180), tw = 78, [cx, cy] = M.draw.runwayLabelAt(dx, dy, tw);
            for (let i = 0; i <= 12; i++) for (let k = 0; k <= 4; k++) {
                const x = cx - tw / 2 + tw * i / 12, y = cy - 7 + 14 * k / 4, along = x * dx + y * dy, across = -x * dy + y * dx;
                if ((Math.abs(across) <= 5 && Math.abs(along) <= M.draw.RUNWAY_REACH) || (Math.abs(x) <= 11 && Math.abs(y) <= 11)) { hit.push(h); i = 99; break; }
            }
        }
        ok(!hit.length, 'none', [...new Set(hit)].slice(0, 12));
    });
    await t('the runway\'s heading words drawn off the runway at Misawa-like headings', () => {
        for (const h of [0, 44, 46, 90, 135, 143, 180, 225, 315]) {
            M.model.edit(M.model.base(af.id), 'test', o => { o.field = Object.assign({}, o.field || {}, { heading: h }); });
            opened(af); look(af.lat, af.lon, 200);
            const turn = S.hits.find(x => x.kind === 'runwayTurn');
            ok(turn && turn.name.endsWith(`heading ${h}°`), `${h}°: drawn`, turn && turn.name);
        }
    });

    // ---- A and B: wording and layout ----
    await t('the stores say what they add', () => {
        tool('setup');
        opened(plain);
        ok(/filled to the higher total/.test(body().textContent) && !/topped up to more/.test(body().textContent), 'the stores');
    });
    await t('Random seed sits under Name, as the design page has it', () => {
        tool('setup');
        const fields = [...body().querySelectorAll('.field')], i = fields.findIndex(f => f.querySelector('[data-key="name"]'));
        ok(i >= 0 && fields[i + 1] && fields[i + 1].querySelector('[data-key="seed"]'), 'the next field', fields[i + 1] && fields[i + 1].textContent);
    });
    await t('Extra stores: two to a row, each chip as wide as the other', () => {
        M.model.edit(M.model.base(plain.id), 'test', o => { o.stores = { AntiShip: 160, Torpedo: 80, AntiSubmarine: 40, SurfaceToAir: 150, LandAttack: 16 }; });
        opened(plain);
        const chips = [...body().querySelectorAll('.chips.stores .st')].map(c => c.getBoundingClientRect());
        const rows = [...new Set(chips.map(r => Math.round(r.top)))];
        ok(chips.length === 5 && rows.length === 3 && chips.every(r => Math.abs(r.width - chips[0].width) < 1.5) && Math.abs(chips[0].top - chips[1].top) < 1, 'three rows of two, one width', chips.map(r => [Math.round(r.left), Math.round(r.top), Math.round(r.width)]));
        const cut = [...body().querySelectorAll('.chips.stores .st input')].filter(el => el.clientWidth < 34);
        ok(!cut.length, 'each count in sight');
        // (Every class's word whole, the longest of the host's list too.)
        M.model.edit(M.model.base(plain.id), 'test', o => { o.stores = Object.fromEntries(M.vocab.supplyClasses.map(k => [k, 1])); });
        opened(plain);
        const clipped = [...body().querySelectorAll('.chips.stores .st span')].filter(s => s.scrollWidth > s.clientWidth + 1).map(s => s.textContent);
        ok(!clipped.length, 'every class named whole', clipped);
    });
    // ((P2c) A base taken before the start (Opening) is no longer an outpost of the side that lost it: one step, said.)
    const takeable = frozen(C().bases.find(b => b.kind !== 'AirBase' && !b.captured && !R.baseGroup(b).some(x => x.captured) && !R.captureRefused(b, C().sides.find(s => s.id !== b.side).id)));
    if (takeable) {
        const by = C().sides.find(s => s.id !== takeable.side).id;
        await path('Opening: an outpost taken before the start leaves its old side\'s outposts', () => {
            tool('opening'); press('[data-act="addCaptured"]'); setKey('cf.base', takeable.id); setKey('cf.side', by); press('[data-act="capture"]');
        }, j => {
            ok(baseOf(j, takeable).side === by && baseOf(j, takeable).captured === true && !has(j, 'outposts'), 'taken, and no outposts left', [baseOf(j, takeable).side, j.outposts]);
            ok(/no longer an outpost of/.test(said()), 'said', said());
        }, { setup: () => M.model.set(C(), 'outposts', { [takeable.side]: [takeable.id] }, 'test') });
    } else skip('Opening: an outpost taken before the start', 'no base to take');
    await t('at 1100 px with changes not saved: two short lines, every figure whole', async () => {
        M.model.set(C(), 'seed', 'test', 'test');
        const frame = panel('page');
        frame.style.width = '1100px';
        try {
            await pause(60);
            const changes = $p('changes'), squeezed = [...F.document.querySelectorAll('#top .stat b, #top .stat span')].filter(s => s.scrollWidth > s.clientWidth + 1).map(s => s.textContent);
            ok(changes.textContent && changes.getBoundingClientRect().height > 20 && F.document.documentElement.scrollWidth <= 1100, 'the note on two lines, no sideways scroll', [changes.textContent, changes.getBoundingClientRect().height, F.document.documentElement.scrollWidth]);
            ok(!squeezed.length, 'every figure whole', squeezed);
        } finally { frame.style.width = ''; await pause(60); }
    });
    await t('the page at 1100 px: no sideways scroll, nothing in the top strip cut', async () => {
        const frame = panel('page');
        frame.style.width = '1100px';
        try {
            await pause(60);
            const de = F.document.documentElement, cut = [...F.document.querySelectorAll('#top .stat')].filter(s => s.scrollWidth > s.clientWidth + 1).length;
            ok(de.scrollWidth <= 1100 && !cut, 'fits', [de.scrollWidth, cut]);
        } finally { frame.style.width = ''; await pause(60); }
    });
    await t('Setup\'s theatre edges: each field wide enough for its number', () => {
        tool('setup');
        const narrow = ['b.latMax', 'b.latMin', 'b.lonMin', 'b.lonMax'].map(k => q1(`[data-key="${k}"]`)).filter(el => !el || el.clientWidth < 70);
        ok(!narrow.length, 'none cut', narrow.map(el => el && [el.dataset.key, el.clientWidth]));
    });

    // ---- G: the war plan and the map labels, in the Tables window ----
    const played = C().sides.find(R.playable), enemies = C().bases.filter(b => b.side !== played.id), mine = C().bases.find(b => b.side === played.id);
    const plan0 = frozen(C().warPlan) || [];
    const seedPlan = () => M.model.set(C(), 'warPlan', [{ side: played.id, target: enemies[0].id, hours: 0, days: 4 }, { side: played.id, target: enemies[1].id, hours: 24, days: 6 }], 'test');
    const planTable = () => { tool('tables'); M.tables.show('warPlan'); };
    await tablePath('War plan: a row added', () => $p('tbAdd').click(), j => {
        const e = j.warPlan[j.warPlan.length - 1];
        ok(j.warPlan.length === plan0.length + 1 && M.model.base(e.target).side !== e.side && R.playable(M.model.sideOf(e.side)), 'an enemy base, for a played side', e);
    }, { table: 'warPlan' });
    await tablePath('War plan: days emptied, the game\'s 10', () => tbSet(tbControl(0, 'days'), ''), j => ok(!has(j.warPlan[0], 'days'), 'taken out', j.warPlan[0]), { table: 'warPlan', setup: seedPlan });
    await tablePath('War plan: a name', () => tbSet(tbControl(1, 'name'), 'Test order'), j => ok(j.warPlan[1].name === 'Test order', 'the name', j.warPlan[1]), { table: 'warPlan', setup: seedPlan });
    // (The other side made played first, where the AI plays it alone: a war plan is a played side's.)
    const otherSide = C().sides.find(s => s.id !== played.id);
    await tablePath('War plan: the side changed takes the new side\'s enemy base', () => tbSet(tbControl(1, 'side'), otherSide.id),
        j => ok(j.warPlan[1].side === otherSide.id && M.model.base(j.warPlan[1].target).side !== otherSide.id, 'its target an enemy base of the new side', j.warPlan[1]),
        { table: 'warPlan', setup: () => { seedPlan(); M.model.edit(M.model.sideOf(otherSide.id), 'test', o => { delete o.aiOnly; delete o.comingSoon; }); } });
    // (Row 0's hours past row 1's: row 1 would come earlier than the entry before it.)
    for (const [what, c, v, want] of [['days 0', 'days', '0', 'above 0'], ['hours below 0', 'hours', '-1', '0 or more'], ['points below 0', 'points', '-1', 'not below 0'],
                                      ['an hour after the next entry\'s', 'hours', '30', 'earlier than the entry before it'], ['renown below 0', 'renown', '-3', 'not below 0']])
        await refusedAfter(`War plan: ${what}`, seedPlan, () => { planTable(); tbSet(tbControl(0, c), v); }, new RegExp(want, 'i'));
    await refusedAfter('War plan: the same base twice under one name', seedPlan, () => { planTable(); tbSet(tbControl(1, 'target'), enemies[0].id); }, 'same name');
    await refusedAfter('War plan: a base of its own side', seedPlan, () => { planTable(); const no = M.tables.rows('warPlan')[0].set('target', mine.id); if (no) S.say(no, true); }, 'choose an enemy base');
    const aiSide = C().sides.find(s => s.aiOnly);
    if (aiSide) await refusedAfter('War plan: for a side only the AI plays', seedPlan, () => { planTable(); const no = M.tables.rows('warPlan')[0].set('side', aiSide.id); if (no) S.say(no, true); }, 'played by the AI only');
    else skip('War plan: for a side only the AI plays', 'every side is played');
    await tablePath('War plan: the last entry taken out, the key goes', () => { tbClick('[data-x="0"]'); tbClick('[data-x="0"]'); }, j => ok(!has(j, 'warPlan'), 'no warPlan', j.warPlan),
        { table: 'warPlan', setup: seedPlan, steps: 2 });
    const labels0 = frozen(C().labels) || [];
    const seedLabel = () => { if (!labels0.length) M.model.set(C(), 'labels', [{ text: 'Seed label', lat: C().bounds.latMin + 1, lon: C().bounds.lonMin + 1 }], 'test'); };
    await tablePath('Map labels: a text typed', () => tbSet(tbControl(0, 'text'), 'Test sea'), j => ok(j.labels[0].text === 'Test sea' && j.labels[0].lat === (labels0[0] || C().labels[0]).lat, 'the text, the place kept', j.labels[0]), { table: 'labels', setup: seedLabel });
    await tablePath('Map labels: a size', () => tbSet(tbControl(0, 'fontSize'), '36'), j => ok(j.labels[0].fontSize === 36, 'the size', j.labels[0]), { table: 'labels', setup: seedLabel });
    await tablePath('Map labels: a place', () => tbSet(tbControl(0, 'lat'), String((C().bounds.latMin + C().bounds.latMax) / 2)), j => ok(j.labels[0].lat === (C().bounds.latMin + C().bounds.latMax) / 2, 'the latitude', j.labels[0]), { table: 'labels', setup: seedLabel });
    for (const bad of ['North; Sea', 'Sea # 1', 'Sea // 2', '[Sea]'])
        await refusedAfter(`Map labels: "${bad}"`, seedLabel, () => { tool('tables'); M.tables.show('labels'); tbSet(tbControl(0, 'text'), bad); }, '; # // [ or ]');
}

// ==== (Campaign editor 1.1, P2c part 2; the design pageplaces.html, part E) Traffic: the shipping lanes and airways (campaign.json
// "traffic" "lanes" and "airways"), drawn and reshaped like a patrol route. The loader's rules: a lane has two points or more (CD:675-679),
// a weight left out is 1 (CD:2077); nothing else is refused. ====
async function trafficTests() {
    const R = M.R, S = M.S, has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
    await until(() => M.R.allUnits().length > 0, 60000, 'the game\'s units did not come');
    const T0 = frozen(C().traffic) || {}, lanes0 = T0.lanes || [], ways0 = T0.airways || [];
    const tab = k => { tool('traffic'); press(`[data-act="trafficTab"][data-arg="${k}"]`); };
    const choose = (k, i) => { tab(k); press(`[data-act="pickLine"][data-arg="${i}"]`); };
    const lineOf = (j, k, i) => ((j.traffic || {})[k] || [])[i];
    const c = openSquare(0.6, C().bounds.lonMax > 180 ? [[33, 180]] : []);
    if (!c) return ok(false, 'a stretch of open sea', 'none found');
    const pts = square(c, 0.6).slice(0, 3);
    await t('Traffic is on the rail under SEA, after Patrol routes', () => {
        const order = [...$p('rail').children].map(e => e.dataset && e.dataset.tool || e.textContent);
        const i = order.indexOf('traffic');
        ok(i > order.indexOf('SEA') && i === order.indexOf('patrols') + 1 && i < order.indexOf('FORCES'), 'its place', order);
    });
    await t('looking at every line changes nothing, and a no-edit save leaves campaign.json byte for byte', async () => {
        const before = await fileText(M.model.folder), depth = M.model.depth();
        for (const k of ['lanes', 'airways']) {
            tab(k);
            ok(body().textContent.includes(`${k === 'lanes' ? 'Shipping lanes' : 'Airways'} · ${(T0[k] || []).length}`), `${k}: its count on the tab`);
            for (let i = 0; i < (T0[k] || []).length; i++) { choose(k, i); M.draw.paint(); }
        }
        ok(json() === baseline && M.model.depth() === depth, 'the campaign as it loaded', firstDifference(JSON.parse(json()), JSON.parse(baseline)));
        S.setTool(null);
        const saved = await M.S.save();
        ok(saved && saved.ok, 'saved', saved && saved.errors);
        const after = await fileText(M.model.folder);
        ok(after === before, 'campaign.json byte for byte', after === before ? '' : firstDifference(JSON.parse(after), JSON.parse(before)) || 'the layout differs');
    });
    await t('the list: each line with its points; the chosen one orange with its handles, the others grey', () => {
        const k = lanes0.length ? 'lanes' : 'airways', list = T0[k] || [];
        if (!list.length) return skip('a line', 'no traffic');
        choose(k, 0);
        const rows = [...body().querySelectorAll('[data-act="pickLine"]')];
        ok(rows.length === list.length && rows.every((r, i) => r.textContent.includes(`${(list[i].points || []).length} point`)), 'a row each, its points counted');
        const l = list[0];
        look(l.points[0][0], l.points[0][1], 20);
        ok(S.hits.filter(h => h.kind === 'trafficPoint').length >= 1 && S.hits.every(h => h.kind !== 'trafficPoint' || h.ref < l.points.length), 'its points are handles');
        ok(list.length < 2 && ways0.length + lanes0.length < 2 || S.hits.some(h => h.kind === 'traffic'), 'the others can be clicked');
        tool('patrols'); M.draw.paint();
        ok(!S.hits.some(h => h.kind === 'trafficPoint' || h.kind === 'traffic'), 'not drawn in another tool');
    });
    await t('a grey line clicked on the globe is chosen', () => {
        const k = lanes0.length > 1 ? 'lanes' : 'airways', list = T0[k] || [];
        if (list.length < 2) return skip('two lines', 'too few');
        choose(k, 0);
        // (Its first leg's middle: a click there chooses it; its ends may be another line's airports.)
        const l = list.slice(1).find(x => (x.points || []).length >= 2), p = [(l.points[0][0] + l.points[1][0]) / 2, (cont(l.points[0][1]) + cont(l.points[1][1])) / 2];
        clickMap(p[0], p[1], 20);
        ok(S.selected && S.selected.kind === 'traffic' && S.selected.ref !== C().traffic[k][0], 'another line chosen', S.selected && S.selected.ref.name);
    });
    // (A new line: its points clicked, Enter.)
    for (const k of ['lanes', 'airways'])
        await path(`New ${k === 'lanes' ? 'lane' : 'airway'}: its points clicked, Enter`, () => {
            tab(k); press('[data-act="newLine"]');
            ok(S.trafficMode === 'points', 'clicking its points');
            for (const p of pts) clickMap(p[0], p[1], 20);
            ok(noteText().some(n => n.includes('3 points')), 'the window counts them', noteText());
            key('Enter');
        }, j => {
            const list = j.traffic[k], l = list[list.length - 1];
            ok(list.length === (T0[k] || []).length + 1 && JSON.stringify(Object.keys(l)) === '["name","points"]' && l.points.length === 3 && l.points.every((p, i) => at(p, pts[i], CLICK_DEG)), 'a name and its points, no weight', l);
            ok(S.selected && S.selected.ref === C().traffic[k][list.length - 1] && !S.trafficMode, 'chosen, the drawing over');
            ok(JSON.stringify(Object.keys(j.traffic)) === JSON.stringify(Object.keys(T0).concat(T0[k] ? [] : [k])), 'the traffic block\'s other keys kept, in order', Object.keys(j.traffic));
        });
    await refused('New lane with one point: refused, as the game refuses it', () => { tab('lanes'); press('[data-act="newLine"]'); clickMap(pts[0][0], pts[0][1], 20); key('Enter'); }, 'two points or more');
    await path('New airway with one point: taken, said', () => { tab('airways'); press('[data-act="newLine"]'); clickMap(pts[0][0], pts[0][1], 20); key('Enter'); },
        j => { ok(j.traffic.airways[j.traffic.airways.length - 1].points.length === 1, 'one point', j.traffic.airways); ok(/no leg for an airliner/.test(said()), 'said', said()); });
    await t('Backspace takes a point back, Esc drops the line', () => {
        tab('lanes'); press('[data-act="newLine"]');
        for (const p of pts) clickMap(p[0], p[1], 20);
        key('Backspace');
        ok(S.trafficDraft.points.length === 2, 'two left');
        key('Escape');
        ok(!S.trafficMode && json() === baseline, 'dropped, nothing written');
    });
    await path('the first lane of a campaign with no traffic: the block made', () => { tab('lanes'); press('[data-act="newLine"]'); for (const p of pts) clickMap(p[0], p[1], 20); key('Enter'); },
        j => ok(JSON.stringify(Object.keys(j.traffic)) === '["lanes"]' && j.traffic.lanes.length === 1, 'traffic with its lanes alone', j.traffic),
        { setup: () => M.model.set(C(), 'traffic', undefined, 'test') });
    // (The chosen line's points.)
    const seedLane = () => M.model.set(C(), 'traffic', Object.assign({}, C().traffic || {}, { lanes: [{ name: 'Seed lane', weight: 2, points: pts.map(p => [p[0], p[1]]) }] }), 'test');
    const seedWay = (extra = {}) => M.model.set(C(), 'traffic', Object.assign({}, C().traffic || {}, { airways: [Object.assign({ name: 'Seed way', points: pts.map(p => [p[0], p[1]]) }, extra)] }), 'test');
    await path('a point dragged', () => { choose('lanes', 0); look(pts[1][0], pts[1][1], 30); dragHit('trafficPoint', [40, 0], true); },
        j => { const l = lineOf(j, 'lanes', 0); ok(l.points.length === 3 && l.points.filter((p, i) => !at(p, pts[i], 0.05)).length === 1, 'one point moved', l.points); },
        { setup: seedLane });
    await path('Delete on a point takes it out', () => {
        choose('airways', 0); look(pts[1][0], pts[1][1], 30);
        const h = S.hits.find(x => x.kind === 'trafficPoint' && x.ref === 1), box = $p('map').getBoundingClientRect();
        mouse($p('map'), 'mousemove', box.left + h.x, box.top + h.y, 0);
        key('Delete');
    }, j => ok(lineOf(j, 'airways', 0).points.length === 2, 'two left', lineOf(j, 'airways', 0)), { setup: () => seedWay() });
    await t('a lane keeps two points: Delete refused', () => {
        M.model.set(C(), 'traffic', Object.assign({}, C().traffic || {}, { lanes: [{ name: 'Two', points: pts.slice(0, 2).map(p => [p[0], p[1]]) }] }), 'test');
        const before = json(), depth = M.model.depth();
        choose('lanes', 0); S.say('');
        M.traffic.removeTrafficPoint(0);
        ok(json() === before && M.model.depth() === depth && /at least two points/.test(said()), 'nothing changed, said', said());
    });
    await path('a click on a leg puts a point there', () => {
        choose('lanes', 0);
        const mid = [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2];
        clickMap(mid[0], mid[1], 30);
    }, j => { const l = lineOf(j, 'lanes', 0); ok(l.points.length === 4 && at(l.points[1], [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2], CLICK_DEG), 'the second point now', l.points); }, { setup: seedLane });
    // (The card.)
    await path('Name typed', () => { choose('lanes', 0); setKey('line.name', 'Test lane'); }, j => ok(lineOf(j, 'lanes', 0).name === 'Test lane', 'the name'), { setup: seedLane });
    await path('Name emptied: left out', () => { choose('lanes', 0); setKey('line.name', ' '); }, j => ok(!has(lineOf(j, 'lanes', 0), 'name'), 'no name', lineOf(j, 'lanes', 0)), { setup: seedLane });
    await path('Weight typed', () => { choose('lanes', 0); setKey('line.weight', '3.5'); }, j => ok(lineOf(j, 'lanes', 0).weight === 3.5, '3.5'), { setup: seedLane });
    await path('Weight emptied: the game\'s 1', () => { choose('lanes', 0); setKey('line.weight', ''); }, j => ok(!has(lineOf(j, 'lanes', 0), 'weight'), 'left out', lineOf(j, 'lanes', 0)), { setup: seedLane });
    await refused('Weight not a number', () => { choose('lanes', 0); M.traffic.trafficPanel.change({ dataset: { key: 'line.weight' }, value: 'heavy' }); }, 'That is a number');
    await t('Weight: blank shows the game\'s, 0 or less is said', () => {
        seedLane(); choose('lanes', 0);
        ok(q1('[data-key="line.weight"]').placeholder === String(M.vocab.laneWeight), 'the game\'s 1 under it');
        setKey('line.weight', '0');
        ok(/A weight of 0 brings no traffic/.test(body().textContent) && lineOf(JSON.parse(json()), 'lanes', 0).weight === 0, 'taken, said');
        // (Below 0 it takes traffic away: SeaTraffic sums weight × nearness.)
        setKey('line.weight', '-1');
        ok(/A weight below 0 takes traffic away from the waters near it/.test(body().textContent) && lineOf(JSON.parse(json()), 'lanes', 0).weight === -1, 'below 0: taken, said as the game does it');
    });
    // (The chosen line, its squares and name over the forces at sea; its name beside the line, never on it; every name whole inside the
    // globe's screen; the windows' places not read on every paint.)
    await t('the chosen line and its squares are drawn over the forces at sea', () => {
        const f = C().forces.find(x => x.at);
        if (!f) return skip('a force at sea', 'none');
        seedLane(); choose('lanes', 0);
        const near = [f.at[0], cont(f.at[1])];
        M.model.edit(C().traffic.lanes[0], 'test', o => { o.points[1] = [near[0], near[1]]; });
        look(near[0], near[1], 30);
        const hs = S.hits, lastForce = hs.map(h => h.kind).lastIndexOf('force'), firstPoint = hs.findIndex(h => h.kind === 'trafficPoint');
        ok(lastForce >= 0 && firstPoint > lastForce, 'the squares come after the forces', [lastForce, firstPoint]);
        const box = $p('map').getBoundingClientRect(), p = hs.find(h => h.kind === 'trafficPoint' && h.ref === 1);
        mouse($p('map'), 'mousemove', box.left + p.x, box.top + p.y, 0);
        ok(S.hovered && S.hovered.kind === 'trafficPoint', 'the pointer finds the square, not the force', S.hovered && S.hovered.kind);
    });
    await t('the chosen line\'s name beside it, every traffic name whole on the globe', () => {
        const k = lanes0.length ? 'lanes' : 'airways', list = T0[k] || [], cv = $p('over');
        const proto = F.CanvasRenderingContext2D.prototype, of = proto.fillText;
        let bad = [], drawn = 0;
        for (let i = 0; i < Math.min(list.length, 8); i++) {
            choose(k, i);
            const l = C().traffic[k][i], p = l.points[Math.floor((l.points.length - 1) / 2)];
            for (const z of [12, 30]) {
                look(p[0], p[1], z);
                const got = [];
                // (label() hands fillText the words' left end.)
                proto.fillText = function (s, x, y) { if (this.canvas === cv && s === (l.name || '(no name)')) got.push([x, x + this.measureText(s).width, y]); return of.apply(this, arguments); };
                try { M.draw.paint(); } finally { proto.fillText = of; }
                const [w, h] = M.Globe.size(), panelLeft = $p('panel').getBoundingClientRect().left - $p('map').getBoundingClientRect().left;
                for (const [x0, x1, y] of got) {
                    drawn++;
                    if (x0 < 0 || x1 > Math.min(w, panelLeft) || y < 0 || y > h) bad.push(`${l.name}@${z} off the globe`);
                    // (Off its own line: no leg of it, as drawn on screen, passes through the words' box.)
                    // (The line as drawn: straight in latitude and longitude between its points.)
                    const P = [0, 0, 0], pts = l.points;
                    for (let j = 0; j + 1 < pts.length; j++)
                        for (let s = 0; s <= 60; s++) {
                            const la = pts[j][0] + (pts[j + 1][0] - pts[j][0]) * s / 60, lo = cont(pts[j][1]) + (cont(pts[j + 1][1]) - cont(pts[j][1])) * s / 60;
                            M.Globe.project(la, lo, P);
                            if (P[2] > 0.05 && P[0] > x0 && P[0] < x1 && Math.abs(P[1] - y) < 6) { bad.push(`${l.name}@${z} on its line`); s = 99; j = 99; }
                        }
                }
            }
        }
        ok(drawn > 0 && !bad.length, 'drawn, beside the line and inside the globe', [drawn, bad.slice(0, 5)]);
    });
    // (At 1280 px with changes not saved and no Check yet, the top strip's SAVE is whole.)
    await t('at 1280 px with changes not saved: SAVE whole, no sideways scroll', async () => {
        for (let i = 0; i < 4; i++) M.model.set(C(), 'seed', 'test' + i, 'test');
        const frame = panel('page');
        frame.style.width = '1280px';
        try {
            await pause(60);
            const save = $p('save'), de = F.document.documentElement;
            ok(save.getBoundingClientRect().right <= F.innerWidth && save.scrollWidth <= save.clientWidth && de.scrollWidth <= 1280, 'SAVE in sight', [save.getBoundingClientRect().right, F.innerWidth, de.scrollWidth]);
        } finally { frame.style.width = ''; await pause(60); }
    });
    await t('the windows\' places are read once, not on every paint', () => {
        seedLane(); choose('lanes', 0); M.draw.paint();
        const proto = F.Element.prototype, of = proto.getBoundingClientRect;
        let n = 0;
        proto.getBoundingClientRect = function () { n++; return of.apply(this, arguments); };
        try { for (let i = 0; i < 5; i++) M.draw.paint(); } finally { proto.getBoundingClientRect = of; }
        ok(n === 0, 'none read by five paints', n);
    });
    await path('Closed for the war: a lane\'s tick', () => { choose('lanes', 0); press('[data-tick="suspended"]'); }, j => ok(lineOf(j, 'lanes', 0).suspended === true, 'true'), { setup: seedLane });
    await t('Closed for the war: not offered for an airway (the game reads it for lanes only)', () => { seedWay(); choose('airways', 0); ok(!q1('[data-tick="suspended"]'), 'no tick'); });
    // (An airway's airliners.)
    await t('an airway with no airliners: the general list said', () => { seedWay(); choose('airways', 0); ok(body().textContent.includes('None listed: the campaign\'s general airliner list.'), 'said'); });
    await t('+ airliner offers the game\'s civilian aircraft, then only the squadrons each has', () => {
        seedWay(); choose('airways', 0); press('[data-act="addAirliner"]');
        const units = [...q1('select[data-key="airliner.unit"]').options].map(o => o.value).filter(Boolean);
        ok(units.length && units.every(id => id.startsWith('civ_') && R.unitInfo(id).kind === 'air'), 'civilian aircraft only', units);
        const u = R.unitInfo('civ_707') || R.unitInfo(units[0]);
        setKey('airliner.unit', u.id);
        if (u.squadrons >= 1) {
            const sq = [...q1('select[data-key="airliner.squadron"]').options].map(o => o.value).filter(Boolean);
            ok(sq.length === u.squadrons && sq[0] === 'Squadron1' && sq[sq.length - 1] === `Squadron${u.squadrons}`, `Squadron1 to Squadron${u.squadrons}`, sq);
        }
    });
    const air = R.airlinerUnits().find(u => u.squadrons >= 2);
    if (air) await path('+ airliner: an aircraft and one of its squadrons', () => { choose('airways', 0); press('[data-act="addAirliner"]'); setKey('airliner.unit', air.id); setKey('airliner.squadron', 'Squadron2'); },
        j => { const l = lineOf(j, 'airways', 0); ok(JSON.stringify(l.airliners) === JSON.stringify([`${air.id}/Squadron2`]), 'written as the game reads it', l); ok(body().textContent.includes(`${air.id} · Squadron 2`), 'its chip'); },
        { setup: () => seedWay() });
    else skip('+ airliner', 'no civilian aircraft with two squadrons');
    await path('an airliner taken off; the last one takes the key out', () => { choose('airways', 0); press('[data-act="unAirliner"][data-arg="0"]'); },
        j => ok(!has(lineOf(j, 'airways', 0), 'airliners'), 'no airliners', lineOf(j, 'airways', 0)), { setup: () => seedWay({ airliners: ['civ_707/Squadron1'] }) });
    await t('an airliner the game lacks: its chip marked, never refused', () => {
        seedWay({ airliners: ['civ_nothing/Squadron1'] }); choose('airways', 0);
        const chip = body().querySelector('.chip.badchip');
        ok(chip && /This game has no civ_nothing/.test(chip.title), 'marked', chip && chip.outerHTML);
    });
    // (Deleting.)
    await path('Delete lane: the last lane takes its list out', () => { choose('lanes', 0); press('[data-act="deleteLine"]'); },
        j => ok(!has(j.traffic || {}, 'lanes'), 'no lanes', j.traffic), { setup: seedLane });
    await path('Delete airway: the last line takes "traffic" out', () => { choose('airways', 0); press('[data-act="deleteLine"]'); },
        j => ok(!has(j, 'traffic'), 'no traffic', j.traffic), { setup: () => M.model.set(C(), 'traffic', { airways: [{ name: 'Only', points: pts.slice(0, 2).map(p => [p[0], p[1]]) }] }, 'test') });
    if (lanes0.length) await path('a shipped lane deleted', () => { choose('lanes', 0); press('[data-act="deleteLine"]'); },
        j => ok(j.traffic.lanes.length === lanes0.length - 1 && j.traffic.lanes[0].name === (lanes0[1] || {}).name, 'one fewer, the rest in order', j.traffic.lanes.length));
}

// ==== (Campaign editor 1.1, P2c part 3; the design pageplaces.html, part F) Shapes: the sides' territories (campaign.json "territories",
// a tool under WAR) and the land war's start areas ("landWar" "startAreas", in the Land tool), drawn and reshaped like a sea sector's area.
// The loader's rules: a territory of a known side with three [lat, lon] points or more, its points never checked against the bounds
// (CD:573-580); a start area of a known side with three points or more, every one inside the bounds (CD:1106-1109). ====
async function shapesTests() {
    const R = M.R, S = M.S, has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
    const sides = C().sides, T0 = frozen(C().territories) || {}, A0 = frozen((C().landWar || {}).startAreas) || [];
    const tabOf = i => { tool('territories'); press(`[data-act="territoryTab"][data-arg="${i}"]`); };
    const chooseT = (side, i) => { tabOf(side); press(`[data-act="pickShape"][data-arg="${i}"]`); M.draw.paint(); };
    const chooseA = i => { tool('land'); press(`[data-act="pickShape"][data-arg="${i}"]`); M.draw.paint(); };
    const c = openSquare(0.6, C().bounds.lonMax > 180 ? [[33, 180]] : []);
    if (!c) return ok(false, 'a stretch of open sea', 'none found');
    const pts = square(c, 0.6);
    const loads = async what => { const a = await checkNow(); ok(a.ok, `${what}: the game loads it`, (a.errors || []).map(e => e.text).slice(0, 3)); };
    const hovering = (kind, ref) => { const h = S.hits.find(x => x.kind === kind && x.ref === ref), box = $p('map').getBoundingClientRect(); mouse($p('map'), 'mousemove', box.left + h.x, box.top + h.y, 0); };
    const drawShape = (points, closeWith = 'Enter') => {
        press('[data-act="drawShape"]');
        for (const p of points) clickMap(p[0], p[1], 20);
        if (closeWith === 'Enter') key('Enter');
        else { const [x, y] = screenOf(...points[points.length - 1]); mouseN($p('map'), 'mousedown', x, y, 1, 2); mouseN($p('map'), 'mouseup', x, y, 0, 2); }
    };
    const seedT = () => M.model.set(C(), 'territories', Object.assign({}, C().territories || {}, { [sides[0].id]: [{ name: 'Seed land', polygon: pts.map(p => [p[0], p[1]]) }] }), 'test');
    const seedA = () => M.model.set(C().landWar, 'startAreas', [{ name: 'Seed area', side: sides[1].id, polygon: pts.map(p => [p[0], p[1]]) }], 'test');

    await t('Territories is on the rail under WAR, after Opening moves', () => {
        const order = [...$p('rail').children].map(e => e.dataset && e.dataset.tool || e.textContent);
        const i = order.indexOf('territories');
        ok(i > order.indexOf('WAR') && i === order.indexOf('opening') + 1, 'its place', order);
    });
    await t('looking at every territory and start area changes nothing, and a no-edit save leaves campaign.json byte for byte', async () => {
        const before = await fileText(M.model.folder), depth = M.model.depth();
        sides.forEach((s, k) => { tabOf(k); (T0[s.id] || []).forEach((_, i) => { chooseT(k, i); press('[data-act="reshapeShape"]'); }); });
        if (C().landWar) A0.forEach((_, i) => chooseA(i));
        ok(json() === baseline && M.model.depth() === depth, 'the campaign as it loaded', firstDifference(JSON.parse(json()), JSON.parse(baseline)));
        S.setTool(null);
        const saved = await M.S.save();
        ok(saved && saved.ok, 'saved', saved && saved.errors);
        const after = await fileText(M.model.folder);
        ok(after === before, 'campaign.json byte for byte', after === before ? '' : firstDifference(JSON.parse(after), JSON.parse(before)) || 'the layout differs');
    });
    await t('the window: a tab per side named as the campaign names it, the list with its points, a card with Name and RESHAPE', () => {
        tabOf(0);
        const tabs = [...body().querySelectorAll('[data-act="territoryTab"]')].map(b => b.textContent);
        ok(JSON.stringify(tabs) === JSON.stringify(sides.map(s => s.name)), 'the sides\' names', tabs);
        sides.forEach((s, k) => {
            tabOf(k);
            const list = T0[s.id] || [], rows = [...body().querySelectorAll('[data-act="pickShape"]')];
            ok(body().textContent.includes(`Territories · ${list.length}`) && rows.length === list.length && rows.every((r, i) => r.textContent.includes(`${list[i].polygon.length} points`)), `${s.name}: a row each, its points counted`);
        });
        const k = sides.findIndex(s => (T0[s.id] || []).length);
        if (k < 0) return skip('a territory', 'none');
        chooseT(k, 0);
        ok(q1('[data-key="shape.name"]').value === T0[sides[k].id][0].name && q1('[data-act="reshapeShape"]').textContent === 'RESHAPE ON THE GLOBE', 'its name and RESHAPE ON THE GLOBE');
        ok(!q1('[data-key="shape.side"]'), 'no side field: a territory is its list\'s');
        // (Every tab name whole, or whole as its tooltip.)
        ok([...body().querySelectorAll('[data-act="territoryTab"]')].every(b => b.scrollWidth <= b.clientWidth + 1 || b.title === b.textContent), 'the tab names whole or as tooltips');
    });
    await t('the chosen one orange with its handles, over the forces; the others in their side\'s colour, the other side\'s dashed and without handles', () => {
        const k = sides.findIndex(s => (T0[s.id] || []).length);
        if (k < 0) return skip('a territory', 'none');
        const f = C().forces.find(x => x.at);
        chooseT(k, 0);
        const r = C().territories[sides[k].id][0];
        if (f) M.model.edit(r, 'test', o => { o.polygon[0] = [f.at[0], cont(f.at[1])]; });
        look(r.polygon[0][0], r.polygon[0][1], 20);
        const kinds = S.hits.map(h => h.kind), handles = S.hits.filter(h => h.kind === 'shapePoint');
        ok(handles.length >= 1 && handles.every(h => h.ref < r.polygon.length), 'its points are handles');
        if (f) ok(kinds.lastIndexOf('force') >= 0 && kinds.indexOf('shapePoint') > kinds.lastIndexOf('force'), 'drawn after the forces at sea', [kinds.lastIndexOf('force'), kinds.indexOf('shapePoint')]);
        ok(!S.hits.some(h => h.kind === 'territory' && h.ref === r), 'not offered again to be chosen');
        tool('patrols'); M.draw.paint();
        ok(!S.hits.some(h => h.kind === 'shapePoint' || h.kind === 'territory'), 'not drawn in another tool');
        // (The canvas's strokes: the other side's dashed.)
        tabOf(k);
        const proto = F.CanvasRenderingContext2D.prototype, of = proto.setLineDash;
        let dashed = 0;
        proto.setLineDash = function (d) { if (d && d.length && d[0] === 5 && d[1] === 4) dashed++; return of.apply(this, arguments); };
        try { M.draw.paint(); } finally { proto.setLineDash = of; }
        const others = sides.filter((_, i) => i !== k).reduce((n, s) => n + (T0[s.id] || []).length, 0);
        ok(!others || dashed >= 1, 'the other side\'s outlines dashed', dashed);
    });
    await t('a territory of the other side clicked on the globe is chosen, its tab shown', () => {
        const k = sides.findIndex(s => (T0[s.id] || []).length), o = sides.findIndex((s, i) => i !== k && (T0[s.id] || []).length);
        if (k < 0 || o < 0) return skip('both sides\' territories', 'too few');
        tabOf(k);
        const r = C().territories[sides[o].id].find(x => x.polygon.length >= 3), p = r.polygon[0];
        clickMap(p[0], p[1], 30);
        ok(S.selected && S.selected.kind === 'territory' && S.selected.ref === r && S.territoryTab === o, 'chosen, its side\'s tab', S.selected && S.selected.ref.name);
    });
    // (A new territory: its points clicked, Enter or a double click.)
    await path('Draw a territory: its points clicked, Enter', () => { tabOf(0); drawShape(pts); }, async j => {
        const list = j.territories[sides[0].id], r = list[list.length - 1];
        ok(list.length === (T0[sides[0].id] || []).length + 1 && JSON.stringify(Object.keys(r)) === '["name","polygon"]' && r.polygon.length === 4 && r.polygon.every((p, i) => at(p, pts[i], CLICK_DEG)), 'a name and its points', r);
        ok(S.selected && S.selected.ref === C().territories[sides[0].id][list.length - 1] && !S.shapeMode, 'chosen, the drawing over');
        await loads('a new territory');
    });
    await path('Draw a territory: a double click closes it', () => { tabOf(1); drawShape(pts.slice(0, 3), 'double'); },
        j => { const list = j.territories[sides[1].id]; ok(list[list.length - 1].polygon.length === 3, 'three points', list[list.length - 1]); });
    await refused('Draw a territory with two points: refused, as the game refuses it', () => { tabOf(0); drawShape(pts.slice(0, 2)); }, 'three points or more');
    await t('Backspace takes a point back, Esc drops the territory', () => {
        tabOf(0); press('[data-act="drawShape"]');
        for (const p of pts) clickMap(p[0], p[1], 20);
        ok(noteText().some(n => n.includes('4 points')), 'the window counts them', noteText());
        key('Backspace');
        ok(S.shapeDraft.points.length === 3, 'three left');
        key('Escape');
        ok(!S.shapeMode && json() === baseline, 'dropped, nothing written');
    });
    await path('the first territory of a campaign with none: the block made', () => { tabOf(1); drawShape(pts); },
        j => ok(JSON.stringify(Object.keys(j.territories)) === JSON.stringify([sides[1].id]) && j.territories[sides[1].id].length === 1, 'territories with its side\'s list alone', j.territories),
        { setup: () => M.model.set(C(), 'territories', undefined, 'test') });
    // (The chosen one's points.)
    const tOf = j => j.territories[sides[0].id][0];
    await path('a point dragged', () => { chooseT(0, 0); look(pts[1][0], pts[1][1], 30); dragHit('shapePoint', [40, 0], true); },
        j => ok(tOf(j).polygon.filter((p, i) => !at(p, pts[i], 0.05)).length === 1, 'one point moved', tOf(j).polygon), { setup: seedT });
    {
        const b = C().bounds, out = [b.latMax + 1.5, (b.lonMin + b.lonMax) / 2];
        await path('a point dragged outside the theatre: taken (the loader never checks a territory\'s points against it)', () => {
            chooseT(0, 0);
            look(b.latMax - 0.5, out[1], 20);
            dragHit('shapePoint', (() => { const P = [0, 0, 0]; M.Globe.project(out[0], cont(out[1]), P); return [P[0], P[1]]; })(), false);
        }, async j => { ok(tOf(j).polygon[0][0] > b.latMax, 'outside', tOf(j).polygon[0]); await loads('a territory past the theatre'); },
        { setup: () => { seedT(); M.model.edit(C().territories[sides[0].id][0], 'test', o => { o.polygon[0] = [b.latMax - 0.5, out[1]]; }); } });
    }
    await path('Delete on a point takes it out', () => { chooseT(0, 0); look(pts[1][0], pts[1][1], 30); hovering('shapePoint', 1); key('Delete'); },
        j => ok(tOf(j).polygon.length === 3, 'three left', tOf(j)), { setup: seedT });
    await t('a territory keeps three points: Delete refused', () => {
        M.model.set(C(), 'territories', { [sides[0].id]: [{ name: 'Three', polygon: pts.slice(0, 3).map(p => [p[0], p[1]]) }] }, 'test');
        const before = json(), depth = M.model.depth();
        chooseT(0, 0); S.say('');
        M.shapes.removeShapePoint(0);
        ok(json() === before && M.model.depth() === depth && /at least 3 points/.test(said()), 'nothing changed, said', said());
    });
    await path('a click on an edge puts a point there', () => {
        chooseT(0, 0);
        const mid = [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2];
        clickMap(mid[0], mid[1], 30);
    }, j => ok(tOf(j).polygon.length === 5 && at(tOf(j).polygon[1], [(pts[0][0] + pts[1][0]) / 2, (pts[0][1] + pts[1][1]) / 2], CLICK_DEG), 'the second point now', tOf(j).polygon), { setup: seedT });
    // (The card.)
    await path('Name typed', () => { chooseT(0, 0); setKey('shape.name', 'Test land'); }, j => ok(tOf(j).name === 'Test land' && Object.keys(tOf(j))[0] === 'name', 'the name, first', tOf(j)), { setup: seedT });
    await path('Name emptied: left out', () => { chooseT(0, 0); setKey('shape.name', ' '); }, j => ok(!has(tOf(j), 'name'), 'no name', tOf(j)), { setup: seedT });
    // (A war end "all land" names a territory of its loser: a rename takes it along, a delete leaves it naming none, each in the same step.)
    const seedEnd = () => {
        seedT();
        if (!C().landWar) return false;
        M.model.set(C().landWar, 'ends', (C().landWar.ends || []).concat([{ loser: sides[0].id, rule: 'allLand', name: 'Test end', countries: [], territory: 'Seed land' }]), 'test');
        return true;
    };
    const endOf = j => (j.landWar.ends || []).find(e => e.name === 'Test end');
    if (C().landWar) {
        await path('a territory renamed: the war end naming it follows, one step', () => { chooseT(0, 0); setKey('shape.name', 'Renamed land'); },
            j => { ok(endOf(j).territory === 'Renamed land', 'the end names it as now', endOf(j)); ok(/name.? it as Renamed land/.test(said()), 'said', said()); }, { setup: seedEnd });
        await path('a territory deleted: the war end naming it names none, one step', () => { chooseT(0, 0); press('[data-act="deleteShape"]'); },
            j => { ok(!has(endOf(j), 'territory'), 'no territory', endOf(j)); ok(/no territory's bases/.test(said()), 'said', said()); }, { setup: seedEnd });
    } else skip('war ends naming a territory', 'no land war');
    const shippedEnd = frozen(C().landWar && (C().landWar.ends || []).find(e => e.territory && (T0[e.loser] || []).filter(x => x.name === e.territory).length === 1));
    if (shippedEnd) await path(`a shipped territory renamed: ${shippedEnd.name} follows`, () => {
        const k = sides.findIndex(s => s.id === shippedEnd.loser), i = T0[shippedEnd.loser].findIndex(x => x.name === shippedEnd.territory);
        chooseT(k, i); setKey('shape.name', `${shippedEnd.territory} test`);
    }, j => ok(j.landWar.ends.find(e => e.name === shippedEnd.name).territory === `${shippedEnd.territory} test`, 'the end follows', [j.landWar.ends, S.selected && S.selected.ref.name, said()]));
    // (Deleting.)
    await path('Delete: the last territory of a side takes its list out, and "territories" with the last', () => { chooseT(0, 0); press('[data-act="deleteShape"]'); },
        j => ok(!has(j, 'territories'), 'no territories', j.territories), { setup: () => M.model.set(C(), 'territories', { [sides[0].id]: [{ name: 'Only', polygon: pts.map(p => [p[0], p[1]]) }] }, 'test') });
    if ((T0[sides[0].id] || []).length > 1) await path('a shipped territory deleted', () => { chooseT(0, 0); press('[data-act="deleteShape"]'); },
        j => ok(j.territories[sides[0].id].length === T0[sides[0].id].length - 1 && j.territories[sides[0].id][0].name === T0[sides[0].id][1].name, 'one fewer, the rest in order'));

    // (What was refused stays no longer than its shape or its tool.)
    await t('a refusal of a territory\'s points goes from the status line when it is deleted, or the tool is left', () => {
        M.model.set(C(), 'territories', { [sides[0].id]: [{ name: 'Three', polygon: pts.slice(0, 3).map(p => [p[0], p[1]]) }] }, 'test');
        chooseT(0, 0); M.shapes.removeShapePoint(0);
        ok(/at least 3 points/.test(said()), 'said', said());
        press('[data-act="deleteShape"]');
        ok(!/at least 3 points/.test(said()), 'gone with the territory', said());
        M.model.undo();
        chooseT(0, 0); M.shapes.removeShapePoint(0);
        tool('patrols');
        ok(!/at least 3 points/.test(said()), 'gone with the tool', said());
        // (Another window's words are left as they are.)
        tool('territories'); S.say('Something else', true); tool('patrols');
        ok(said() === 'Something else', 'another refusal stays', said());
    });
    // (The chosen territory's name keeps off the landings' arrows.)
    await t('the chosen territory\'s name lies on no landing arrow', () => {
        const arrows = (C().invasions || []).map(i => { const f = M.model.force(i.landing), b = M.model.base(i.target); return f && f.at && b ? [[f.at[0], cont(f.at[1])], [b.lat, cont(b.lon)]] : null; }).filter(Boolean);
        if (!arrows.length) return skip('a landing arrow', 'none');
        const cv = $p('over'), proto = F.CanvasRenderingContext2D.prototype, of = proto.fillText, bad = [];
        let drawn = 0;
        sides.forEach((s, k) => (T0[s.id] || []).forEach((r, i) => {
            chooseT(k, i);
            const mid = M.shapes.centreOf(C().territories[s.id][i]);
            look(mid[0], mid[1], 12);
            const got = [];
            proto.fillText = function (w, x, y) { if (this.canvas === cv && w.startsWith(`${r.name} (`)) got.push([x, x + this.measureText(w).width, y]); return of.apply(this, arguments); };
            try { M.draw.paint(); } finally { proto.fillText = of; }
            const P = [0, 0, 0];
            for (const [x0, x1, y] of got) {
                drawn++;
                for (const [a, b] of arrows)
                    for (let q = 0; q <= 60; q++) {
                        const la = a[0] + (b[0] - a[0]) * q / 60, lo = a[1] + (b[1] - a[1]) * q / 60;
                        M.Globe.project(la, lo, P);
                        if (P[2] > 0.05 && P[0] > x0 && P[0] < x1 && Math.abs(P[1] - y) < 6) { bad.push(`${r.name}`); q = 99; }
                    }
            }
        }));
        ok(drawn > 0 && !bad.length, 'drawn, off the arrows', [drawn, [...new Set(bad)].slice(0, 5)]);
    });
    // ((The design page places.html, part F) The Territories window ends with the start areas the Land tool edits.)
    await t('the Territories window lists the start areas; a click opens the Land tool with one chosen', () => {
        tabOf(0);
        if (!C().landWar) return ok(!/start areas/i.test(body().textContent), 'none without a land war');
        const rows = [...body().querySelectorAll('[data-act="openStartArea"]')];
        ok(body().textContent.includes(`In the Land tool: start areas · ${A0.length}`) && rows.length === A0.length
           && rows.every((r, i) => r.textContent.includes(A0[i].name) && r.textContent.includes(`${A0[i].polygon.length} points`)), 'a row each: name, side, points', rows.map(r => r.textContent));
        if (!A0.length) return;
        rows[A0.length - 1].click();
        ok(S.tool === 'land' && S.selected && S.selected.kind === 'startArea' && S.selected.ref === C().landWar.startAreas[A0.length - 1] && q1('[data-key="shape.name"]').value === A0[A0.length - 1].name,
           'the Land tool, that start area chosen', [S.tool, S.selected && S.selected.kind]);
    });

    // ---- The Land tool's start areas ----
    if (!C().landWar) return skip('start areas', 'no land war');
    // (The side's whole name in the start area's card.)
    await t('the start area card\'s side reads whole', () => {
        seedA(); chooseA(0);
        const sel = q1('[data-key="shape.side"]'), m = F.document.createElement('canvas').getContext('2d');
        m.font = F.getComputedStyle(sel).font;
        const widest = Math.max(...[...sel.options].map(o => m.measureText(o.text).width));
        ok(widest + 30 <= sel.clientWidth, 'the longest side\'s name fits its pick', [widest, sel.clientWidth]);
    });
    const aOf = j => j.landWar.startAreas[0];
    await t('the Land tool lists the start areas with their side and points; the card has Name, Side and RESHAPE', () => {
        tool('land');
        const rows = [...body().querySelectorAll('[data-act="pickShape"]')];
        ok(body().textContent.includes(`Start areas · ${A0.length}`) && rows.length === A0.length && rows.every((r, i) => r.textContent.includes(`${A0[i].polygon.length} points`)), 'a row each', rows.map(r => r.textContent));
        if (!A0.length) return;
        chooseA(0);
        ok(q1('[data-key="shape.name"]').value === A0[0].name && q1('[data-key="shape.side"]').value === A0[0].side && q1('[data-act="reshapeShape"]'), 'its name, its side, RESHAPE');
        ok([...body().querySelectorAll('[data-act="pickShape"] span.name')].every(s => s.scrollWidth <= s.clientWidth + 1), 'every name whole');
    });
    await path('Draw a start area: inside the theatre, Enter', () => { tool('land'); drawShape(pts); }, async j => {
        const a = j.landWar.startAreas[j.landWar.startAreas.length - 1];
        ok(JSON.stringify(Object.keys(a)) === '["name","side","polygon"]' && a.side === sides[0].id && a.polygon.length === 4, 'name, side, points', a);
        await loads('a new start area');
    });
    await refused('a start area\'s point outside the theatre: refused, as the game refuses it', () => {
        tool('land'); press('[data-act="drawShape"]');
        const b = C().bounds;
        M.shapes.shapeClick({ lat: b.latMax + 1, lon: (b.lonMin + b.lonMax) / 2 });
        ok(S.shapeDraft && S.shapeDraft.points.length === 0, 'no point taken');
    }, 'inside the campaign\'s map');
    await refused('a start area\'s point dragged outside the theatre: refused', () => { chooseA(0); M.shapes.moveShapePoint(0, C().bounds.latMax + 1, (C().bounds.lonMin + C().bounds.lonMax) / 2); }, 'inside the campaign\'s map');
    await path('a start area\'s side changed', () => { chooseA(0); setKey('shape.side', sides[0].id); }, j => ok(aOf(j).side === sides[0].id && JSON.stringify(Object.keys(aOf(j))) === '["name","side","polygon"]', 'its side, in its place', aOf(j)), { setup: seedA });
    await path('a start area\'s name typed', () => { chooseA(0); setKey('shape.name', 'Test area'); }, j => ok(aOf(j).name === 'Test area', 'the name'), { setup: seedA });
    await path('a start area\'s point dragged', () => { chooseA(0); look(pts[2][0], pts[2][1], 30); dragHit('shapePoint', [0, 30], true); },
        j => ok(aOf(j).polygon.filter((p, i) => !at(p, pts[i], 0.05)).length === 1, 'one moved', aOf(j).polygon), { setup: seedA });
    await path('Delete: the last start area takes "startAreas" out', () => { chooseA(0); press('[data-act="deleteShape"]'); },
        j => ok(!has(j.landWar, 'startAreas'), 'no startAreas', Object.keys(j.landWar)), { setup: seedA });
    await t('the chosen start area\'s name drawn whole on the globe, off the window, the tiles and its squares', () => {
        const cv = $p('over'), proto = F.CanvasRenderingContext2D.prototype, of = proto.fillText, bad = [];
        let drawn = 0;
        for (let i = 0; i < A0.length; i++) {
            chooseA(i);
            const r = C().landWar.startAreas[i], mid = M.shapes.centreOf(r);
            for (const z of [12, 30, 60]) {
                look(mid[0], mid[1], z);
                const got = [];
                proto.fillText = function (s, x, y) { if (this.canvas === cv && s.startsWith(`${r.name} (`)) got.push([x, x + this.measureText(s).width, y]); return of.apply(this, arguments); };
                try { M.draw.paint(); } finally { proto.fillText = of; }
                const [w, h] = M.Globe.size(), panelLeft = $p('panel').getBoundingClientRect().left - $p('map').getBoundingClientRect().left;
                const squares = S.hits.filter(x => x.kind === 'shapePoint');
                for (const [x0, x1, y] of got) {
                    drawn++;
                    if (x0 < 0 || x1 > Math.min(w, panelLeft) || y < 0 || y > h) bad.push(`${r.name}@${z} off the globe`);
                    if (squares.some(q => q.x + 4 > x0 && q.x - 4 < x1 && Math.abs(q.y - y) < 10)) bad.push(`${r.name}@${z} on a square`);
                }
            }
        }
        ok(!A0.length || (drawn > 0 && !bad.length), 'drawn, whole, off the squares', [drawn, bad.slice(0, 5)]);
    });
    await t('the windows\' places are read once, not on every paint', () => {
        chooseA(0); M.draw.paint();
        const proto = F.Element.prototype, of = proto.getBoundingClientRect;
        let n = 0;
        proto.getBoundingClientRect = function () { n++; return of.apply(this, arguments); };
        try { for (let i = 0; i < 5; i++) M.draw.paint(); } finally { proto.getBoundingClientRect = of; }
        ok(n === 0, 'none read by five paints', n);
    });
}

// ==== (Campaign editor 1.1, P2d part 3; the design pagetools/GlobeEditor/landwar.html, part D) The Fronts tool under LAND: the land war's
// regions (area, start line, pockets, cities, ports, tempo, attacker, the war starting there) and its mainland places. Each change one undo step,
// undo the exact text; each refusal the loader's (CampaignDefinition, CD:1163-1165 and CD:1180-1242), changing nothing. ====
async function frontsTests() {
    const R = M.R, S = M.S, F2 = new Proxy({}, { get: (_, k) => M.fronts[k] }), has =(o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
    const W = () => C().landWar;
    if (!W()) return skip('the Fronts tool', 'no land war');
    const sides = C().sides, G0 = frozen(W().regions) || [], P0 = frozen(W().mainland) || [];
    const map = () => $p('map');
    const hitOf = (kind, ref) => S.hits.find(h => h.kind === kind && (ref === undefined || h.ref === ref));
    const hover = (kind, ref) => { const h = hitOf(kind, ref); if (!h) throw new Error(`No ${kind} ${ref} drawn.`); const box = map().getBoundingClientRect(); mouse(map(), 'mousemove', box.left + h.x, box.top + h.y, 0); return h; };
    // (A handle carried by [dx, dy] pixels.)
    const carry = (kind, ref, by) => {
        const h = hitOf(kind, ref);
        if (!h) throw new Error(`No ${kind} ${ref} drawn.`);
        const box = map().getBoundingClientRect(), a = [box.left + h.x, box.top + h.y], b = [a[0] + by[0], a[1] + by[1]];
        mouse(map(), 'mousemove', a[0], a[1], 0);
        mouse(map(), 'mousedown', a[0], a[1]);
        mouse(map(), 'mousemove', (a[0] + b[0]) / 2, (a[1] + b[1]) / 2);
        mouse(map(), 'mousemove', b[0], b[1]);
        mouse(map(), 'mouseup', b[0], b[1], 0);
        M.draw.paint();
    };
    const tabTo = tab => { tool('fronts'); if (S.frontTab !== tab) press(`[data-act="frontTab"][data-arg="${tab}"]`); M.draw.paint(); };
    const chooseF = i => { tabTo('fronts'); press(`[data-act="pickFront"][data-arg="${i}"]`); M.draw.paint(); };
    const short = id => String(M.model.sideName(id) || id).split(/[ /]/)[0];
    const loads = async what => { const a = await checkNow(); ok(a.ok, `${what}: the game loads it`, (a.errors || []).map(e => e.text).slice(0, 3)); };
    // (A front of the test's own in open sea: a square of side 1.2 degrees, a city in its middle (no station there).)
    const c = openSquare(0.7, C().bounds.lonMax > 180 ? [[33, 180]] : []);
    if (!c) return ok(false, 'a stretch of open sea', 'none found');
    const sq = square(c, 0.6).map(p => [R.round(p[0]), R.round(cont(p[1]))]);
    const seed = (extra = {}) => {
        const item = Object.assign({ id: 'test_front', name: 'Test front', area: sq.map(p => p.slice()) }, extra);
        M.model.insert(M.model.list(W(), 'regions', 'test'), item, 'test');
        return W().regions.length - 1;
    };
    const mine = () => W().regions.find(r => r.id === 'test_front');
    const ofJ = j => j.landWar.regions.find(r => r.id === 'test_front');
    const seedChosen = (extra) => { const i = seed(extra); chooseF(i); look(c[0], c[1], 30); };

    await t('Fronts is on the rail under LAND, after Railways', () => {
        const order = [...$p('rail').children].map(e => e.dataset && e.dataset.tool || e.textContent);
        const i = order.indexOf('fronts');
        ok(i > order.indexOf('LAND') && i === order.indexOf('rail') + 1 && i < order.indexOf('WAR'), 'its place', order);
    });
    await t('opening every front, its RESHAPEs and the mainland tab changes nothing, and a no-edit save leaves campaign.json byte for byte', async () => {
        const before = await fileText(M.model.folder), depth = M.model.depth();
        G0.forEach((r, i) => {
            chooseF(i);
            press('[data-act="frontReshape"][data-arg="area"]');
            if (r.startLine) press('[data-act="frontReshape"][data-arg="line"]');
            (r.pockets || []).forEach((_, k) => press(`[data-act="frontReshape"][data-arg="${k}"]`));
        });
        tabTo('mainland');
        P0.forEach((_, i) => press(`[data-act="pickPlace"][data-arg="${i}"]`));
        ok(json() === baseline && M.model.depth() === depth, 'the campaign as it loaded', firstDifference(JSON.parse(json()), JSON.parse(baseline)));
        S.setTool(null);
        const saved = await M.S.save();
        ok(saved && saved.ok, 'saved', saved && saved.errors);
        const after = await fileText(M.model.folder);
        ok(after === before, 'campaign.json byte for byte', after === before ? '' : firstDifference(JSON.parse(after), JSON.parse(before)) || 'the layout differs');
    });
    await t('the window: two tabs with their counts, a row a front (units, who attacks or the war starting there), the tiles', () => {
        tabTo('fronts');
        const tabs = [...body().querySelectorAll('[data-act="frontTab"]')].map(b => b.textContent);
        ok(tabs[0] === `Fronts · ${G0.length}` && tabs[1] === `Mainland places · ${P0.length}`, 'the tabs', tabs);
        const rows = [...body().querySelectorAll('[data-act="pickFront"]')];
        ok(rows.length === G0.length && rows.every((row, i) => {
            const r = G0[i], n = (r.divisions || []).length, words = `${n} unit${n === 1 ? '' : 's'}${r.startFront ? ' · war starts here' : r.attacker ? ` · ${short(r.attacker)} attacks` : ''}`;
            return row.textContent === `${r.name}${words}`;
        }), 'a row each', rows.map(x => x.textContent));
        ok(q1('[data-act="drawFront"]') && q1('[data-act="deleteFront"]') === null && body().querySelector('.tile.off'), 'Draw a front, and Delete grey until a front is chosen');
        ok([...body().querySelectorAll('[data-act="pickFront"] span.name')].every(s => s.scrollWidth <= s.clientWidth + 1), 'every name whole');
    });
    await t('each front\'s card shows what the file has: name, area, the tick, attacker, tempo, start line, pockets, cities, ports', () => {
        G0.forEach((r, i) => {
            chooseF(i);
            const text = body().textContent;
            ok(q1('[data-key="front.name"]').value === r.name, `${r.name}: its name`);
            ok(text.includes(`Area${r.area.length} points`) && q1('[data-act="frontReshape"][data-arg="area"]'), `${r.name}: its area's points, RESHAPE`);
            ok(q1('[data-tick="front.start"]').classList.contains('on') === !!r.startFront && text.includes('The war starts here: its divisions, no garrison'), `${r.name}: the tick`);
            ok(q1('[data-key="front.attacker"]').value === (r.attacker || ''), `${r.name}: the attacker`);
            // (Left out, the side on the other's ground pushes, else both hold (CD:1461-1462): the empty choice says so.)
            ok(q1('[data-key="front.attacker"] option[value=""]').textContent === 'by ground held', `${r.name}: the empty attacker reads "by ground held"`);
            ok(q1('[data-key="front.tempo"]').value === (has(r, 'tempo') ? String(r.tempo) : '') && q1('[data-key="front.tempo"]').placeholder === String(M.vocab.landWarSettings.regionTempo)
               && text.includes(`days · the game's: ${M.vocab.landWarSettings.regionTempo}`) && text.includes('The days a well-supplied, clearly superior side takes to overrun it.'), `${r.name}: the tempo, the game's default, the sub line`);
            if (r.startLine) ok(text.includes(`${r.startLine.points.length} points`) && text.includes(`Left of it: ${short(r.startLine.left)}. Right of it: ${short(r.startLine.right)}.`) && q1('[data-act="frontSwap"]'), `${r.name}: the start line, its sides`);
            if (r.startLine) {
                // (Its points and RESHAPE, SWAP SIDES, DELETE on the one row at 1280 px, nothing past the card.)
                const tops = ['[data-act="frontReshape"][data-arg="line"]', '[data-act="frontSwap"]', '[data-act="frontLineDelete"]'].map(s => q1(s).getBoundingClientRect());
                const card = q1('.frontCard').getBoundingClientRect();
                ok(tops.every(b => Math.abs(b.top - tops[0].top) < 1) && tops[2].right <= card.right + 1, `${r.name}: the start line's buttons on one row, inside the card`, tops.map(b => [b.top, b.right, card.right]));
            }
            else ok(q1('[data-act="frontDraw"][data-arg="line"]'), `${r.name}: DRAW for a start line`);
            ok(body().querySelectorAll('[data-act="frontPocketDelete"]').length === (r.pockets || []).length && text.includes(`POCKETS · ${(r.pockets || []).length || 'NONE'}`), `${r.name}: a card a pocket`);
            const chips = [...body().querySelectorAll('[data-key^="front.cityName."]')].map(x => x.value);
            ok(JSON.stringify(chips) === JSON.stringify((r.cities || []).map(x => x.name)) && text.includes(`CITIES · ${(r.cities || []).length} · WEIGHT`), `${r.name}: a chip a city`, chips);
            ok([...body().querySelectorAll('[data-key^="front.cityWeight."]')].every((x, k) => x.value === String(r.cities[k].weight)), `${r.name}: their weights`);
            ok(!body().querySelector('[data-key^="front.cityTier."]') === !(r.cities || []).some(x => x.tier != null), `${r.name}: a tier pick only where the file has one`);
            for (const s of sides) {
                const want = ((r.ports || {})[s.id] || []).map(id => (M.model.base(id) || {}).name || id);
                const sel = q1(`[data-key="front.port.${s.id}"]`), got = [...sel.closest('.chips').querySelectorAll('.chip')].map(x => x.textContent.replace('×', ''));
                ok(JSON.stringify(got) === JSON.stringify(want), `${r.name}: ${short(s.id)}'s ports`, got);
                ok([...sel.options].filter(o => o.value).every(o => M.model.base(o.value) && M.model.base(o.value).kind !== 'AirBase'), `${r.name}: ${short(s.id)}: no air base offered`);
                ok([...sel.options].filter(o => o.value).length === C().bases.filter(b => b.kind !== 'AirBase' && !((r.ports || {})[s.id] || []).includes(b.id)).length, `${r.name}: ${short(s.id)}: every port and naval base not feeding it yet`);
            }
            ok(/Refusals as the game's/.test(text), `${r.name}: the grey refusals line`);
        });
    });
    await t('on the globe: the chosen front orange with its points as squares over the forces, its cities and ports; the others thin outlines', () => {
        G0.forEach((r, i) => {
            chooseF(i);
            const mid = F2.centreOf(W().regions[i]);
            look(mid[0], mid[1], 14);
            const kinds = S.hits.map(h => h.kind), squares = S.hits.filter(h => h.kind === 'frontPoint');
            ok(squares.length >= 3 && squares.every(h => h.ref < r.area.length), `${r.name}: its area's points are squares`, squares.length);
            const f = C().forces.find(x => x.at);
            if (f && kinds.includes('force')) ok(kinds.indexOf('frontPoint') > kinds.lastIndexOf('force'), `${r.name}: drawn after the forces`);
            const cityHits = S.hits.filter(h => h.kind === 'frontCity' || h.kind === 'frontCityFixed');
            ok(cityHits.length >= 1 || !(r.cities || []).length, `${r.name}: its cities drawn`, cityHits.length);
            ok(cityHits.every(h => (h.kind === 'frontCityFixed') === !!M.L.stationOfCity(h.ref)), `${r.name}: a city with a station fixed, one without a handle`);
            ok(G0.length < 2 || S.hits.some(h => h.kind === 'landRegion' && h.ref !== W().regions[i]), `${r.name}: the other fronts drawn`);
            ok(!S.hits.some(h => h.kind === 'landRegion' && h.ref === W().regions[i]), `${r.name}: not offered again to be chosen`);
        });
        tool('patrols'); M.draw.paint();
        ok(!S.hits.some(h => h.kind === 'frontPoint' || h.kind === 'landRegion'), 'not drawn in another tool');
    });
    if (G0.length > 1) await t('another front clicked on the globe is chosen', () => {
        chooseF(0);
        const other = W().regions[1], a = other.area[0], b = other.area[1], mid = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
        look(mid[0], mid[1], 30);
        const h = hitOf('landRegion', other);
        if (!h) return skip('the other front in sight', 'not drawn there');
        const box = map().getBoundingClientRect();
        mouse(map(), 'mousemove', box.left + h.x, box.top + h.y, 0);
        if (!S.hovered || S.hovered.kind !== 'landRegion') return skip('the other front\'s edge free of other things', S.hovered && S.hovered.kind);
        mouse(map(), 'mousedown', box.left + h.x, box.top + h.y);
        mouse(map(), 'mouseup', box.left + h.x, box.top + h.y, 0);
        ok(F2.chosenRegion() === other, 'chosen', S.selected && S.selected.kind);
    });

    // ---- A shipped front's area ----
    {
        const r0 = G0[0];
        // (A point whose taking out the loader would take: none of the front's cities, pockets or start line's inner points left outside.)
        const free = r0.area.findIndex((_, i) => !F2.areaRefused(W().regions[0], r0.area.filter((q, k) => k !== i)));
        await path(`${r0.name}: an area point dragged outward, undo the exact text`, () => {
            chooseF(0);
            const p = r0.area[free >= 0 ? free : 0], mid = F2.centreOf(W().regions[0]);
            look(p[0], p[1], 30);
            const out = [cont(p[1]) - mid[1], p[0] - mid[0]], n = Math.hypot(out[0], out[1]) || 1;
            carry('frontPoint', free >= 0 ? free : 0, [out[0] / n * 12, -out[1] / n * 12]);
        }, j => ok(j.landWar.regions[0].area.filter((q, i) => !at(q, r0.area[i], 0.005)).length === 1 && j.landWar.regions[0].area.length === r0.area.length, 'one point moved', said()));
        if (free >= 0) await path(`${r0.name}: Delete on an area point takes it out`, () => {
            chooseF(0); look(r0.area[free][0], r0.area[free][1], 30); hover('frontPoint', free); key('Delete');
        }, j => ok(j.landWar.regions[0].area.length === r0.area.length - 1, 'one fewer'));
        await path(`${r0.name}: a click on an edge of its area puts a point there`, () => {
            chooseF(0);
            const a = r0.area[0], b = r0.area[1];
            clickMap((a[0] + b[0]) / 2, (cont(a[1]) + cont(b[1])) / 2, 40);
        }, j => ok(j.landWar.regions[0].area.length === r0.area.length + 1, 'one more', said()));
        await refused(`${r0.name}: an area point dragged outside the campaign's map (CD:1185-1186)`, () => {
            chooseF(0); F2.moveFrontPoint(0, C().bounds.latMax + 2, (C().bounds.lonMin + C().bounds.lonMax) / 2);
        }, 'inside the campaign\'s map');
    }

    // ---- A front of the test's own ----
    await path('Draw a front: its points clicked, Enter, its name asked; a unique id made from the name', async () => {
        tabTo('fronts');
        press('[data-act="drawFront"]');
        for (const p of sq) clickMap(p[0], p[1], 30);
        ok(noteText().some(n => n.includes('A new front: 4 points.')), 'the window counts them', noteText());
        key('Enter');
        await until(() => $p('dialog').classList.contains('open'), 5000, 'no name question');
        ok(!$p('dialogShown') && !/Points/.test($p('dialog').textContent), 'the name question asks the name alone (no Points line)', $p('dialog').textContent);
        await answer('Test New Front');
    }, async j => {
        const r = j.landWar.regions[j.landWar.regions.length - 1];
        ok(JSON.stringify(Object.keys(r)) === '["id","name","area"]' && r.id === 'test_new_front' && r.name === 'Test New Front' && r.area.length === 4 && r.area.every((p, i) => at(p, sq[i], CLICK_DEG)), 'id, name, its points', r);
        ok(F2.chosenRegion() === W().regions[W().regions.length - 1] && !S.frontMode, 'chosen, the drawing over');
        await loads('a new front');
    });
    await path('Draw a front with a name another has: its id made unique', async () => {
        tabTo('fronts'); press('[data-act="drawFront"]');
        for (const p of sq) clickMap(p[0], p[1], 30);
        key('Enter'); await answer('Test front');
    }, j => ok(j.landWar.regions[j.landWar.regions.length - 1].id === 'test_front_2', 'test_front_2', j.landWar.regions.map(r => r.id)), { setup: () => seed() });
    await path('Draw a front: a double click ends it', async () => {
        tabTo('fronts'); press('[data-act="drawFront"]');
        for (const p of sq.slice(0, 3)) clickMap(p[0], p[1], 30);
        const [x, y] = screenOf(...sq[2]); mouseN(map(), 'mousedown', x, y, 1, 2); mouseN(map(), 'mouseup', x, y, 0, 2);
        await answer('Test triangle');
    }, j => ok(j.landWar.regions[j.landWar.regions.length - 1].area.length === 3, 'three points'));
    await refused('Draw a front with two points (CD:1185-1186)', () => { tabTo('fronts'); press('[data-act="drawFront"]'); for (const p of sq.slice(0, 2)) clickMap(p[0], p[1], 30); key('Enter'); }, 'three points or more');
    await refused('a new front\'s point outside the campaign\'s map (CD:1185-1186)', () => {
        tabTo('fronts'); press('[data-act="drawFront"]');
        F2.frontClick({ lat: C().bounds.latMax + 1, lon: (C().bounds.lonMin + C().bounds.lonMax) / 2 });
        ok(S.frontDraft.points.length === 0, 'no point taken');
    }, 'inside the campaign\'s map');
    await t('Backspace takes a point back, Esc drops the new front', () => {
        tabTo('fronts'); press('[data-act="drawFront"]');
        for (const p of sq) clickMap(p[0], p[1], 30);
        key('Backspace');
        ok(S.frontDraft.points.length === 3, 'three left');
        key('Escape');
        ok(!S.frontMode && json() === baseline, 'dropped, nothing written');
    });
    await path('Delete a front holding nothing: gone, no question', () => { chooseF(W().regions.length - 1); press('[data-act="deleteFront"]'); },
        j => ok(!j.landWar.regions.some(r => r.id === 'test_front') && !$p('dialog').classList.contains('open'), 'gone'), { setup: () => seed() });
    await path(`Delete ${G0[0].name}: warned of its land units and cities, DELETE takes it`, async () => {
        chooseF(0); press('[data-act="deleteFront"]');
        await until(() => $p('dialog').classList.contains('open'), 5000, 'no question');
        const text = $p('dialog').textContent, n = (G0[0].divisions || []).length;
        ok((!n || text.includes(`${n} land unit`)) && (!(G0[0].cities || []).length || text.includes('key cit')), 'its words name what goes', text.slice(0, 300));
        await answer(null, 0);
    }, j => ok(j.landWar.regions.length === G0.length - 1 && !j.landWar.regions.some(r => r.id === G0[0].id), 'gone'));
    await t(`Delete ${G0[0].name}: CANCEL keeps it`, async () => {
        chooseF(0); press('[data-act="deleteFront"]');
        await answer(null, 1);
        ok(json() === baseline, 'nothing written');
    });
    // (A small landing whose beach lies in the front is named too: the game leaves it out (EnemyLandingPlaces.cs:80, :150, :166-173).)
    await t('Delete a front with an enemy small landing on its beach: the question names it', async () => {
        seed();
        M.model.set(C(), 'enemyDistractions', (C().enemyDistractions || []).concat([{ name: 'Test raid', kind: 'landing', beach: { name: 'Test beach', region: 'test_front', lat: c[0], lon: R.round(cont(c[1])) } }]), 'test');
        chooseF(W().regions.findIndex(r => r.id === 'test_front')); press('[data-act="deleteFront"]');
        await until(() => $p('dialog').classList.contains('open'), 5000, 'no question');
        ok(/landing on Test beach lands in it: the game then leaves it out/.test($p('dialog').textContent), 'the beach named', $p('dialog').textContent.slice(0, 300));
        await answer(null, 1);
    });
    // (The test's own front seeded first, outside what is measured; then chosen, and the act measured.)
    const chooseMine = () => { chooseF(W().regions.findIndex(r => r.id === 'test_front')); look(c[0], c[1], 30); };
    const seeding = extra => (typeof extra === 'function' ? extra() : seed(extra));
    const fpath = (name, extra, act, check) => path(name, async () => { chooseMine(); await act(); }, check, { setup: () => seeding(extra) });
    const frefused = (name, extra, act, want) => t(name, async () => {
        seeding(extra);
        chooseMine();
        const before = json(), depth = M.model.depth();
        S.say('');
        let thrown = '';
        try { await act(); } catch (error) { thrown = error.message; }
        ok(json() === before && M.model.depth() === depth, `${name}: changes nothing`);
        const text = thrown || said();
        ok(want instanceof RegExp ? want.test(text) : text.includes(want), `${name}: says "${want}"`, `it said: "${text}"`);
    });
    const withEnd = extra => () => { seed(extra); M.model.set(W(), 'ends', (W().ends || []).concat([{ name: 'Test end', loser: sides[0].id, rule: 'capital', city: 'Test City' }]), 'test'); };
    await frefused('Delete a front a reinforcement pool is sent to (CD:1157-1160)', () => {
        seed();
        M.model.set(W(), 'pools', (W().pools || []).concat([{ name: 'Test pool', front: 'test_front' }]), 'test');
    }, () => press('[data-act="deleteFront"]'), 'Test pool are sent to Test front');
    await frefused('Delete a front holding the capital a war end names (CD:1172-1173)', withEnd({ cities: [{ name: 'Test City', lat: c[0], lon: R.round(cont(c[1])), weight: 1 }] }),
        () => press('[data-act="deleteFront"]'), 'Test City is the capital of the war end Test end');
    // (Its card.)
    await fpath('Name typed', {}, () => setKey('front.name', 'Renamed front'), j => ok(ofJ(j).name === 'Renamed front' && ofJ(j).id === 'test_front', 'the name, its id as it was'));
    await frefused('Name emptied (CD:1183-1184)', {}, () => setKey('front.name', '  '), 'A front needs a name');
    await fpath('the tick: the war starts here', {}, () => press('[data-tick="front.start"]'), j => ok(ofJ(j).startFront === true, 'startFront true'));
    await fpath('the tick off: left out', { startFront: true }, () => press('[data-tick="front.start"]'), j => ok(!has(ofJ(j), 'startFront'), 'left out'));
    await fpath('Attacker chosen', {}, () => setKey('front.attacker', sides[1].id), j => ok(ofJ(j).attacker === sides[1].id, 'its attacker'));
    await fpath('Attacker none: left out', { attacker: sides[0].id }, () => setKey('front.attacker', ''), j => ok(!has(ofJ(j), 'attacker'), 'left out'));
    await fpath('Tempo typed', {}, () => setKey('front.tempo', '12'), j => ok(ofJ(j).tempo === 12, 'its tempo'));
    await fpath('Tempo emptied: the game\'s', { tempo: 20 }, () => setKey('front.tempo', ''), j => ok(!has(ofJ(j), 'tempo'), 'left out'));
    await frefused('Tempo 0 (CD:1229-1230)', {}, () => setKey('front.tempo', '0'), '1 to 365 days');
    await frefused('Tempo 366 (CD:1229-1230)', {}, () => setKey('front.tempo', '366'), '1 to 365 days');
    await frefused('Attacker not a side (CD:1231-1232)', {}, () => {
        const sel = q1('[data-key="front.attacker"]'), o = F.document.createElement('option'); o.value = 'nobody'; sel.appendChild(o);
        setKey('front.attacker', 'nobody');
    }, 'a side of this campaign');
    // (The start line.)
    const line3 = [[R.round(c[0] - 0.9), R.round(cont(c[1]))], [R.round(c[0]), R.round(cont(c[1]) + 0.1)], [R.round(c[0] + 0.9), R.round(cont(c[1]))]];
    await fpath('Start line drawn: its ends may lie outside, its sides the attacker\'s on its left', { attacker: sides[1].id }, () => {
        press('[data-act="frontDraw"][data-arg="line"]');
        for (const p of line3) clickMap(p[0], p[1], 30);
        key('Enter');
    }, async j => {
        const l = ofJ(j).startLine;
        ok(l && l.points.length === 3 && l.left === sides[1].id && l.right === sides[0].id && JSON.stringify(Object.keys(l)) === '["points","left","right"]', 'points, left, right', l);
        ok(body().textContent.includes(`Left of it: ${short(sides[1].id)}. Right of it: ${short(sides[0].id)}.`), 'the window says which side is on each hand');
        await loads('a start line');
    });
    await frefused('Start line of one point (CD:1187-1191)', {}, () => { press('[data-act="frontDraw"][data-arg="line"]'); clickMap(c[0], c[1], 30); key('Enter'); }, 'two points or more');
    await frefused('Start line with a point between its ends outside the area (CD:1192-1194)', {}, () => {
        press('[data-act="frontDraw"][data-arg="line"]');
        for (const p of [line3[0], [c[0], cont(c[1]) + 1.2], line3[2]]) clickMap(p[0], p[1], 30);
        key('Enter');
    }, 'point 2 is outside the area');
    const LINE = () => ({ startLine: { points: line3.map(p => p.slice()), left: sides[0].id, right: sides[1].id } });
    await fpath('SWAP SIDES', LINE(), () => press('[data-act="frontSwap"]'), j => {
        const l = ofJ(j).startLine;
        ok(l.left === sides[1].id && l.right === sides[0].id && JSON.stringify(Object.keys(l)) === '["points","left","right"]', 'its sides changed hands, in their places', l);
    });
    await fpath('Start line: a point dragged (RESHAPE)', LINE(), () => { press('[data-act="frontReshape"][data-arg="line"]'); look(c[0], c[1], 30); carry('frontPoint', 1, [8, 0]); },
        j => ok(ofJ(j).startLine.points.filter((p, i) => !at(p, line3[i], 0.005)).length === 1, 'one point moved', ofJ(j).startLine));
    await frefused('Start line: its middle point dragged outside the area (CD:1192-1194)', LINE(), () => {
        press('[data-act="frontReshape"][data-arg="line"]'); F2.moveFrontPoint(1, c[0], cont(c[1]) + 1.5);
    }, 'outside the area');
    await fpath('Start line DELETE', LINE(), () => press('[data-act="frontLineDelete"]'), j => ok(!has(ofJ(j), 'startLine'), 'left out'));
    // (Pockets.)
    const small = square(c, 0.3).map(p => [R.round(p[0]), R.round(cont(p[1]))]);
    await fpath('+ DRAW A POCKET: inside the area, the attacker\'s side', { attacker: sides[1].id }, () => {
        press('[data-act="frontDraw"][data-arg="pocket"]');
        for (const p of small) clickMap(p[0], p[1], 30);
        key('Enter');
    }, async j => {
        const k = (ofJ(j).pockets || [])[0];
        ok(k && JSON.stringify(Object.keys(k)) === '["name","side","polygon"]' && k.side === sides[1].id && k.polygon.length === 4 && k.name === 'Test front pocket', 'name, side, polygon', k);
        ok(F2.target() === 0, 'its points the squares now');
        await loads('a pocket');
    });
    await frefused('a pocket\'s point outside the area (CD:1195-1198)', {}, () => {
        press('[data-act="frontDraw"][data-arg="pocket"]');
        F2.frontClick({ lat: c[0] + 1.5, lon: cont(c[1]) });
        ok(S.frontDraft.points.length === 0, 'no point taken');
    }, 'inside its front\'s area');
    await frefused('a pocket of two points (CD:1195-1198)', {}, () => { press('[data-act="frontDraw"][data-arg="pocket"]'); for (const p of small.slice(0, 2)) clickMap(p[0], p[1], 30); key('Enter'); }, 'three points or more');
    const POCKET = () => ({ pockets: [{ name: 'Test pocket', side: sides[0].id, polygon: small.map(p => p.slice()) }] });
    await fpath('a pocket\'s side changed', POCKET(), () => setKey('front.pocketSide.0', sides[1].id), j => ok(ofJ(j).pockets[0].side === sides[1].id, 'its side'));
    await frefused('a pocket of no known side (CD:1195-1198)', POCKET(), () => {
        const sel = q1('[data-key="front.pocketSide.0"]'), o = F.document.createElement('option'); o.value = 'nobody'; sel.appendChild(o);
        setKey('front.pocketSide.0', 'nobody');
    }, 'a side of this campaign');
    await fpath('a pocket\'s point dragged', POCKET(), () => { press('[data-act="frontReshape"][data-arg="0"]'); look(c[0], c[1], 30); carry('frontPoint', 0, [6, -6]); },
        j => ok(ofJ(j).pockets[0].polygon.filter((p, i) => !at(p, small[i], 0.005)).length === 1, 'one point moved', ofJ(j).pockets[0]));
    await frefused('an area point dragged so a pocket reaches outside it (CD:1197)', POCKET(), () => F2.moveFrontPoint(2, c[0], cont(c[1])), 'would reach outside the area');
    await fpath('a pocket DELETE: the last takes "pockets" out', POCKET(), () => press('[data-act="frontPocketDelete"][data-arg="0"]'), j => ok(!has(ofJ(j), 'pockets'), 'left out'));
    // (Cities.)
    const near = [R.round(c[0] + 0.45), R.round(cont(c[1]) + 0.45)];
    const CITY = (extra = {}) => ({ cities: [Object.assign({ name: 'Test City', lat: near[0], lon: near[1], weight: 2 }, extra)] });
    await fpath('+ city: placed by a click inside the area, the game\'s weight', {}, () => {
        press('[data-act="frontCityAdd"]'); clickMap(c[0], c[1], 30);
    }, async j => {
        const k = (ofJ(j).cities || [])[0];
        ok(k && JSON.stringify(Object.keys(k)) === '["name","lat","lon","weight"]' && k.name === 'New city' && k.weight === M.vocab.landWarSettings.cityWeight && at([k.lat, k.lon], c, CLICK_DEG), 'name, place, weight', k);
        await loads('a front\'s city');
    });
    await frefused('+ city: a click outside the area (CD:1199-1201)', {}, () => { press('[data-act="frontCityAdd"]'); F2.frontPlaceClick({ lat: c[0] + 1.5, lon: cont(c[1]) }); }, 'stands inside its area');
    await fpath('a city\'s weight edited', CITY(), () => setKey('front.cityWeight.0', '3.5'), j => ok(ofJ(j).cities[0].weight === 3.5 && JSON.stringify(Object.keys(ofJ(j).cities[0])) === '["name","lat","lon","weight"]', 'its weight, in its place'));
    await frefused('a city\'s weight below 0 (CD:1199-1201)', CITY(), () => setKey('front.cityWeight.0', '-1'), '0 or more');
    await fpath('a city renamed', CITY(), () => setKey('front.cityName.0', 'Test Town'), j => ok(ofJ(j).cities[0].name === 'Test Town', 'its name'));
    await frefused('a city named blank (CD:1199-1201)', CITY(), () => setKey('front.cityName.0', ' '), 'A city needs a name');
    const otherCity = M.model.index().cities.find(k => k && k.name && k.name !== 'Test City');
    if (otherCity) await frefused(`a city named as ${otherCity.name}, a key city already (CD:1204-1205, CD:1277-1278)`, CITY(), () => setKey('front.cityName.0', otherCity.name), 'is a key city already');
    await fpath('a city\'s tier where the file has one', CITY({ tier: 'major' }), () => setKey('front.cityTier.0', 'capital'), j => ok(ofJ(j).cities[0].tier === 'capital', 'its tier'));
    await frefused('a city\'s tier not of the three (CD:1202-1203)', CITY({ tier: 'major' }), () => {
        const sel = q1('[data-key="front.cityTier.0"]'), o = F.document.createElement('option'); o.value = 'huge'; sel.appendChild(o);
        setKey('front.cityTier.0', 'huge');
    }, 'Capital, major or minor');
    await fpath('a city with no station dragged inside the area', CITY(), () => { look(near[0], near[1], 30); carry('frontCity', mine().cities[0], [0, 8]); },
        j => ok(ofJ(j).cities[0].lat < near[0] - 0.1 && ofJ(j).cities[0].lat > c[0], 'moved south, inside', ofJ(j).cities[0]));
    await frefused('a city dragged outside the area (CD:1199-1201)', CITY(), () => F2.moveFrontCity(mine().cities[0], c[0] + 1.5, cont(c[1])), 'inside Test front\'s area');
    await frefused('an area point dragged so a city is outside it (CD:1199-1201)', CITY(), () => F2.moveFrontPoint(2, c[0], cont(c[1])), 'Test City would be outside the area');
    await fpath('a city ×: the last takes "cities" out', CITY(), () => press('[data-act="frontCityX"][data-arg="0"]'), j => ok(!has(ofJ(j), 'cities'), 'left out'));
    await frefused('a city × that a war end names its capital (CD:1172-1173)', withEnd(CITY()), () => press('[data-act="frontCityX"][data-arg="0"]'), 'is the capital of the war end Test end');
    const fixed = G0.map((r, i) => [i, (r.cities || []).findIndex(k => M.L.stationOfCity(W().regions[i].cities[(r.cities || []).indexOf(k)]))]).find(([, k]) => k >= 0);
    if (fixed) await t('a city with a station is not dragged (it is a dot, named by the pointer)', () => {
        const [i, k] = fixed, city = W().regions[i].cities[k];
        chooseF(i); look(city.lat, city.lon, 30);
        const h = hitOf('frontCityFixed', city);
        ok(h && !hitOf('frontCity', city), 'drawn fixed');
        if (!h) return;
        hover('frontCityFixed', city);
        if (!S.hovered || S.hovered.ref !== city) return skip('the city free of other handles under the pointer', S.hovered && S.hovered.kind);
        dragMap([city.lat, city.lon], [city.lat - 0.3, city.lon], 30);
        ok(json() === baseline, 'nothing moved');
    });
    const loose = G0.map((r, i) => [i, (r.cities || []).findIndex((k, n) => !M.L.stationOfCity(W().regions[i].cities[n]))]).find(([, k]) => k >= 0);
    if (loose) await path(`a shipped front's city with no station dragged: ${G0[loose[0]].cities[loose[1]].name}`, () => {
        const [i, k] = loose, city = W().regions[i].cities[k];
        chooseF(i); look(city.lat, city.lon, 30); carry('frontCity', city, [5, 5]);
    }, j => { const was = G0[loose[0]].cities[loose[1]], now = j.landWar.regions[loose[0]].cities[loose[1]]; ok(now.name === was.name && !at([now.lat, now.lon], [was.lat, was.lon], 0.005), 'moved', now); });
    // (Ports.)
    const port = C().bases.find(b => b.kind !== 'AirBase'), air = C().bases.find(b => b.kind === 'AirBase');
    if (port) await fpath(`a port added: ${port.name} feeds ${short(sides[0].id)}`, {}, () => setKey(`front.port.${sides[0].id}`, port.id),
        j => ok(JSON.stringify(ofJ(j).ports) === JSON.stringify({ [sides[0].id]: [port.id] }), 'its ports', ofJ(j).ports));
    if (port) await fpath('a port ×: the last takes "ports" out', { ports: { [sides[0].id]: [port.id] } }, () => press(`[data-act="frontPortX"][data-arg="${sides[0].id}"]`), j => ok(!has(ofJ(j), 'ports'), 'left out'));
    if (air) await frefused(`an air base as a port (${air.name}) (CD:1210-1212)`, {}, () => {
        const sel = q1(`[data-key="front.port.${sides[0].id}"]`);
        ok(![...sel.options].some(o => o.value === air.id), 'not offered');
        const o = F.document.createElement('option'); o.value = air.id; sel.appendChild(o);
        setKey(`front.port.${sides[0].id}`, air.id);
    }, 'not an air base');
    // (The chosen part's points: kept to the loader's least.)
    await frefused('an area point Delete leaving two (CD:1185-1186)', { area: sq.slice(0, 3).map(p => p.slice()) }, () => F2.removeFrontPoint(0), 'at least 3 points');
    await t('a front made whole in the window (line, pocket, city, port, tempo, attacker): the game loads it, and a save writes it', async () => {
        seedChosen({ startFront: true, tempo: 20, attacker: sides[1].id, startLine: { points: line3.map(p => p.slice()), left: sides[1].id, right: sides[0].id },
                     pockets: [{ name: 'Test pocket', side: sides[0].id, polygon: small.map(p => p.slice()) }], cities: [{ name: 'Test City', lat: near[0], lon: near[1], weight: 2 }],
                     ports: port ? { [sides[0].id]: [port.id] } : undefined });
        if (!port) delete mine().ports;
        await loads('the whole front');
    });

    // ---- Mainland places ----
    await t('Mainland places: the list, its words true to LandFronts, the tiles', () => {
        tabTo('mainland');
        const rows = [...body().querySelectorAll('[data-act="pickPlace"]')];
        ok(rows.length === P0.length && rows.every((row, i) => row.textContent.startsWith(F2.placeName(P0[i]))), 'a row each, named by the city near it or its place', rows.map(x => x.textContent));
        // (A place with no city near it shows its coordinates once.)
        ok(rows.every((row, i) => F2.placeName(P0[i]).startsWith('near ') || row.textContent === F2.placeName(P0[i])), 'coordinates once', rows.map(x => x.textContent));
        ok(noteText()[0] === 'A dot on each mainland. Land joined by land to one of them is mainland; any other piece of land is an island, whose supply comes only through its ports and from its country\'s island supply.', 'the line', noteText()[0]);
        ok(q1('[data-act="addPlace"]') && !q1('[data-act="deletePlace"]'), 'Add a place, and Delete grey until one is chosen');
    });
    const inMap = [R.round((C().bounds.latMin + C().bounds.latMax) / 2), R.round((C().bounds.lonMin + C().bounds.lonMax) / 2)];
    await path('Mainland: a place added by a click', () => { tabTo('mainland'); press('[data-act="addPlace"]'); clickMap(c[0], c[1], 30); },
        async j => {
            ok(j.landWar.mainland.length === P0.length + 1 && at(j.landWar.mainland[P0.length], c, CLICK_DEG), 'one more, where clicked', j.landWar.mainland.slice(-1));
            // (The new place chosen in the window: its row lit and in sight, Delete ready.)
            const row = q1(`[data-act="pickPlace"][data-arg="${P0.length}"]`);
            ok(row && row.classList.contains('sel') && q1('[data-act="deletePlace"]'), 'its row chosen, Delete ready');
            const a = row && row.getBoundingClientRect(), box = row && (row.closest('.tlist') || body()).getBoundingClientRect(), w = body().getBoundingClientRect();
            ok(a && a.top >= Math.max(box.top, w.top) - 1 && a.bottom <= Math.min(box.bottom, w.bottom) + 1, 'its row in sight', a && [a.top, a.bottom, box.top, box.bottom]);
            await loads('a mainland place');
        });
    await refused('Mainland: a place outside the campaign\'s map (CD:1163-1165)', () => { tabTo('mainland'); press('[data-act="addPlace"]'); F2.frontPlaceClick({ lat: C().bounds.latMax + 1, lon: inMap[1] }); }, 'inside the campaign\'s map');
    const seedPlace = () => M.model.set(W(), 'mainland', (W().mainland || []).concat([[c[0], R.round(cont(c[1]))]]), 'test');
    await path('Mainland: a place dragged', () => { tabTo('mainland'); look(c[0], c[1], 30); carry('mainlandPoint', P0.length, [20, 0]); },
        j => ok(cont(j.landWar.mainland[P0.length][1]) > cont(c[1]) + 0.3, 'moved east', j.landWar.mainland[P0.length]), { setup: seedPlace });
    await t('Mainland: a place dragged outside the map is refused (CD:1163-1165)', () => {
        seedPlace(); tabTo('mainland');
        const before = json(), depth = M.model.depth();
        S.say('');
        F2.moveMainland(P0.length, C().bounds.latMax + 1, inMap[1]);
        ok(json() === before && M.model.depth() === depth && said().includes('inside the campaign\'s map'), 'nothing changed, the loader\'s reason', said());
    });
    await path('Mainland: Delete on a place takes it out', () => { tabTo('mainland'); look(c[0], c[1], 30); hover('mainlandPoint', P0.length); key('Delete'); },
        j => ok((j.landWar.mainland || []).length === P0.length, 'one fewer'), { setup: seedPlace });
    await path('Mainland: a place chosen, the Delete tile', () => { tabTo('mainland'); press(`[data-act="pickPlace"][data-arg="${P0.length}"]`); press('[data-act="deletePlace"]'); },
        j => ok((j.landWar.mainland || []).length === P0.length, 'one fewer'), { setup: seedPlace });
    await path('Mainland: the last place taken out takes "mainland" out', () => { tabTo('mainland'); press('[data-act="pickPlace"][data-arg="0"]'); press('[data-act="deletePlace"]'); },
        j => ok(!has(j.landWar, 'mainland'), 'left out', Object.keys(j.landWar)), { setup: () => M.model.set(W(), 'mainland', [[c[0], R.round(cont(c[1]))]], 'test') });

    // ---- Drawing ----
    await t('the chosen front\'s labels lie inside the globe, off the window and its squares', () => {
        const cv = $p('over'), proto = F.CanvasRenderingContext2D.prototype, of = proto.fillText, bad = [];
        let drawn = 0;
        G0.forEach((r, i) => {
            chooseF(i);
            const mid = F2.centreOf(W().regions[i]);
            for (const z of [10, 20, 40]) {
                look(mid[0], mid[1], z);
                const got = [], names = new Set((r.cities || []).map(k => `${k.name} · ${k.weight}`).concat([`${r.name} · area ${r.area.length} points`]));
                proto.fillText = function (s, x, y) { if (this.canvas === cv && names.has(s)) got.push([s, x, x + this.measureText(s).width, y]); return of.apply(this, arguments); };
                try { M.draw.paint(); } finally { proto.fillText = of; }
                const [w, h] = M.Globe.size(), panelLeft = $p('panel').getBoundingClientRect().left - map().getBoundingClientRect().left;
                const squares = S.hits.filter(x => x.kind === 'frontPoint');
                for (const [s, x0, x1, y] of got) {
                    drawn++;
                    if (x0 < 0 || x1 > Math.min(w, panelLeft) || y < 0 || y > h) bad.push(`${s}@${z} off the globe`);
                    if (squares.some(q => q.x + 4 > x0 && q.x - 4 < x1 && Math.abs(q.y - y) < 8)) bad.push(`${s}@${z} on a square`);
                }
            }
        });
        ok(drawn > 0 && !bad.length, 'drawn, whole, off the squares', [drawn, bad.slice(0, 6)]);
    });
    await t('the windows\' places are read once, not on every paint', () => {
        chooseF(0); M.draw.paint();
        const proto = F.Element.prototype, of = proto.getBoundingClientRect;
        let n = 0;
        proto.getBoundingClientRect = function () { n++; return of.apply(this, arguments); };
        try { for (let i = 0; i < 5; i++) M.draw.paint(); } finally { proto.getBoundingClientRect = of; }
        ok(n === 0, 'none read by five paints', n);
    });
    await t('a refusal goes from the status line when the tool is left', () => {
        seedChosen(); setKey('front.tempo', '0');
        ok(/1 to 365/.test(said()), 'said', said());
        tool('patrols');
        ok(!/1 to 365/.test(said()), 'gone with the tool', said());
    });
}

// ==== Run ====
const PER_SCENE = { gone: goneTests, load: loadTests, rules: rulesTests, bases: basesTests, forces: forcesTests, fleets: fleetsTests, land: landTests, rail: railTests, front: frontTests,
    notes: notesTests, quicksave: quicksaveTests, editfile: editFileTests, undo: undoTests, bridge: bridgeTests, dateline: datelineTests, speed: speedTests, texts: textsTests, sea: seaTests,
    // (The save group edits the first force's name behind the page's back, which a route saved by the patrols group would trip over:
    // it runs before the groups that save the sea's work.)
    save: saveTests, sectors: sectorsTests, straits: straitsTests, crossings: crossingsTests, supply: supplyTests, patrols: patrolsTests, opening: openingTests, campaign: campaignTests,
    // (Setup saves copies of its own; a new campaign leaves the scene's copy for one it makes, and comes back.)
    setup: setupTests, new: newTests, p1: p1Tests, p2a: p2aTests, tables: tablesTests, places: placesTests, traffic: trafficTests, shapes: shapesTests, fronts: frontsTests };

async function main() {
    const unknown = only.find(g => !GROUPS.includes(g));
    if (unknown) throw new Error(`No group "${unknown}": ${GROUPS.join(', ')}.`);
    const info = (await host('/api/info')).json;
    if (!info || info.host !== 'dev') throw new Error('These tests run on the developers\' host only (tools/EditorHost), never the game\'s.');
    const scenes = [['Hold the Gap', HOLD_THE_GAP, 'gap'], ['Pacific', PACIFIC, 'asia']];
    for (const [name, from, short] of scenes) {
        scene = name;
        sceneFrom = from;
        sceneShort = short;
        const wanted = Object.keys(PER_SCENE).filter(g => !only.length || only.includes(g));
        if (!wanted.length) continue;
        group = 'start';
        currentTest = `copying ${from}`;
        progress();
        const folder = await copyOf(from, short);
        sceneCopy = folder;
        await openPage(folder);
        for (const g of wanted) {
            group = g;
            try { await PER_SCENE[g](); } catch (error) { ok(false, 'the group stopped', `${error.message} ${String(error.stack).split('\n').slice(1, 4).join(' ')}`); await openPage(folder); }
        }
    }
    scene = ''; group = 'page';
    ok([...testEnv.store.keys()].every(k => k.startsWith('dcm-editor-')), 'the page kept what it keeps in the test store', [...testEnv.store.keys()]);
    ok(testEnv.realUntouched(), 'the browser\'s own storage (the person\'s quicksaves, notes, last campaign) was never touched');
    ok(!testEnv.pageErrors.length, 'the page threw nothing in the whole run', testEnv.pageErrors.slice(0, 5));
}

// The copies this run made, deleted: a run leaves the drafts folder as it found it. (The page under test is sent away from its campaign
// first, so nothing of it writes to a folder that is going.)
async function cleanUp() {
    R.removed = [];
    R.notRemoved = [];
    if (new URLSearchParams(location.search).get('keep')) return;
    if (M && M.model.C) M.model.markSaved();
    testEnv.leaving = true;
    panel('page').src = 'about:blank';
    M = null;
    for (const folder of R.folders) {
        const key = folder.startsWith('mine.') ? folder : 'mine.' + folder;
        try {
            const r = await host('/api/delete?folder=' + encodeURIComponent(key), '');
            if (r.status === 200 && r.json && r.json.ok) R.removed.push(folder); else R.notRemoved.push(`${folder}: ${r.status} ${r.text.slice(0, 160)}`);
        } catch (error) { R.notRemoved.push(`${folder}: ${error.message}`); }
    }
    scene = ''; group = 'page';
    ok(!R.notRemoved.length, 'the run deleted every copy it made', R.notRemoved);
}

function finish() {
    R.finished = true;
    if (M && M.model.C) M.model.markSaved();
    panel('testSummary').textContent = R.failed ? `FAIL ${R.failed}` : 'PASS';
    panel('testSummary').className = R.failed ? 'fail' : 'pass';
    const removed = !R.removed ? '' : new URLSearchParams(location.search).get('keep') ? `\nKept the ${R.folders.length} test copies (?keep).`
        : `\nRemoved ${R.removed.length} of the ${R.folders.length} test copies it made.`;
    panel('testCounts').textContent = `${R.passed} passed, ${R.failed} failed, ${R.skipped} skipped.\n` + Object.entries(R.groups).map(([g, c]) => `${g}: ${c.passed}/${c.passed + c.failed}${c.skipped ? ` (${c.skipped} skipped)` : ''}`).join(' · ') + removed;
}

main().catch(error => ok(false, 'the run stopped', `${error.message} ${error.stack}`))
    .then(cleanUp).catch(error => ok(false, 'the clean-up stopped', error.message)).finally(finish);
