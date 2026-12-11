// The campaign editor's tests. tests/run.html loads the real page and its scripts, then this, which runs by itself and leaves its verdict in
// window.testResults { passed, failed, failures, skipped, finished }. Every test drives the page the way a person does (real buttons, fields and pointer
// events) or the way an agent does (bridge.js run()), and measures what comes out: km, degrees, hexes, pixels. A failing test is a defect of the editor: fix
// the editor, not the test. The numbers the tests hold it to are below. Open http://localhost:8771/tests/run.html (serve.ps1 -Port 8771): about five minutes.
(() => {
'use strict';

const HOLD_THE_GAP = 'atlantic_1972_hold_the_gap', PACIFIC = 'east_asia_1985';
const ON_LINE_KM = 0.1;            // A line passes this close to each station and city on it: "exactly".
const LAST_HEXES_KM = 75;          // The last three hexes before a station, where a hook would show.
const CHORD_KM = 12.5;             // Half a hex: the step the line's heading is measured over, so a staircase of hexes doesn't count as a turn.
const HOOK_TURN = 90;              // Degrees: no turn this sharp in the last hexes.
const BACKTRACK_KM = 2;            // Walking away from a station, the line never comes back closer by more than this.
const SPIKE_TURN = 120;            // Degrees: no line running on through a station turns back this hard at it.
const VISITS_HEX_KM = 15;          // A line stays this close to the centre of every hex of its chain: neither string-pulled nor over-smoothed.
const LEAVES_HEXES_KM = 20;        // No point of a line is further than this from the hexes of its chain.
const CENTRE_KM = 6;               // Away from stations a line runs this close to the hex centres.
const JUMP_KM = 55;                // No two points of a line are further apart than this: a tear, as at the date line. (Fixed points in neighbouring hexes reach 53.)
const RAIL_REACH = 4, FEED_HEXES = 8;
const FRAME_MS = 33, REFRESH_MS = 100, STROKE_END_MS = 250;
const CORPS_KM = 300;              // Half the units of a corps stand within this of its middle.
const GOLD = [217, 194, 122], WHITE = [242, 239, 230];

const R = { passed: 0, failed: 0, failures: [], skipped: [], measured: {}, finished: false };
let scene = 'page', blankEdit = '', baseline = null, currentTest = '';
const pristine = {};
let fixtureText = '';

// --- Reporting -----------------------------------------------------------------------------------------------------------------------

const label = what => `${scene}: ${what}`;

function progress() {
    $('testCounts').textContent = `${R.passed} passed, ${R.failed} failed. ${scene}: ${currentTest}`;
    window.testProgress = { passed: R.passed, failed: R.failed, scene, test: currentTest };
}

function ok(condition, what, detail) {
    if (condition) { R.passed++; return true; }
    R.failed++;
    const text = detail === undefined ? label(what) : `${label(what)} -- ${typeof detail === 'string' ? detail : JSON.stringify(detail)}`;
    R.failures.push(text);
    $('testFailures').append(element('div', { className: 'f' }, element('b', { textContent: label(what) }), detail === undefined ? null : element('div', { textContent: text.slice(label(what).length + 4, 900) })));
    return false;
}

const skip = (what, why) => { const text = `${label(what)} -- ${why}`; R.skipped.push(text); };

const canon = v => Array.isArray(v) ? v.map(canon) : v && typeof v === 'object' ? Object.fromEntries(Object.keys(v).sort().map(k => [k, canon(v[k])])) : v;

function firstDifference(a, b, path = '') {
    if (JSON.stringify(canon(a)) === JSON.stringify(canon(b))) return null;
    if (a && b && typeof a === 'object' && typeof b === 'object') {
        for (const k of new Set([...Object.keys(a), ...Object.keys(b)])) {
            const d = firstDifference(a[k], b[k], `${path}/${k}`);
            if (d) return d;
        }
    }
    return `${path}: ${JSON.stringify(a)?.slice(0, 160)} against ${JSON.stringify(b)?.slice(0, 160)}`;
}

const same = (a, b, what) => ok(JSON.stringify(canon(a)) === JSON.stringify(canon(b)), what, firstDifference(a, b) || undefined);

// (Timers stall in a hidden pane; messages don't.)
const tick = () => new Promise(done => { const m = new MessageChannel(); m.port1.onmessage = () => { m.port1.close(); done(); }; m.port2.postMessage(0); });

// --- Loading -------------------------------------------------------------------------------------------------------------------------

async function whenReady(id) {
    const from = performance.now();
    while (!(ready && data?.id === id)) {
        await tick();
        if (performance.now() - from > 90000) throw new Error(`${id} did not load.`);
    }
}

const realLoaded = window.DCM_LOADED;
window.DCM_LOADED = d => { pristine[d.id] ||= JSON.stringify(d); realLoaded(d); };

// A page load through the script tag, as the page does it.
async function openPage(id) {
    ready = false;
    $('campaign').value = id;
    open(id);
    await whenReady(id);
}

// The same, quicker: the campaign as it came from disk, and an empty slot unless asked to keep it.
async function reload(keepSlot) {
    const id = data.id;
    if (!keepSlot) localStorage.removeItem(`dcm-editor-${id}`);
    ready = false;
    window.DCM_LOADED(JSON.parse(pristine[id]));
    await whenReady(id);
}

function calm() {
    drag = null; pan = null; stroke = null; target = null; mouse = null; mode = null; lineFrom = null; selected = null;
    canvas.style.cursor = '';
    brush.side = 'blue'; brush.size = 4;
    $('search').value = '';
    for (const box of document.querySelectorAll('#layers input')) box.checked = true;
    window.prompt = () => { throw new Error('An unexpected prompt.'); };
    window.confirm = () => true;
    setTab('forces');
    fit();
}

const editText = () => JSON.stringify(edit());

async function baseState(fixture) {
    await reload();
    // (The last paint's depots outlive a reload: its own test shows that. The rest start from the real ones.)
    ownerStamp++;
    if (fixture) { applyEdit(JSON.parse(fixtureText)); undoStack = []; }
    refresh();
    baseline = { fixture, text: editText() };
    blankEdit = baseline.text;
    calm();
}

async function t(name, fn) {
    currentTest = name;
    progress();
    try { await fn(); }
    catch (error) { ok(false, `${name}: threw`, `${error.message} ${String(error.stack).split('\n').slice(1, 4).join(' ')}`); }
    let dirtied = true;
    try { dirtied = undoStack.length > 0 || editText() !== baseline?.text || orphanCount() > 0 || !ready; } catch { /* reload */ }
    if (dirtied) await baseState(baseline?.fixture);
    else calm();
    await tick();
}

// --- Driving the page ----------------------------------------------------------------------------------------------------------------

function fire(element_, type, x, y, button = 0) {
    element_.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, button, buttons: 1, pointerId: 1, pointerType: 'mouse' }));
}

function look(lat, lon, zoom = 4) {
    OPS.view({ lat, lon, zoom });
    const r = canvas.getBoundingClientRect(), [x, y] = toScreen(lat, lon);
    return [r.left + x, r.top + y];
}

function clickMap(lat, lon, zoom) {
    const [x, y] = look(lat, lon, zoom);
    fire(canvas, 'pointermove', x, y);
    fire(canvas, 'pointerdown', x, y);
    fire(canvas, 'pointerup', x, y);
}

function dragRow(row, lat, lon, zoom) {
    const box = row.getBoundingClientRect();
    fire(row, 'pointerdown', box.left + 5, box.top + 5);
    const [x, y] = look(lat, lon, zoom);
    fire(canvas, 'pointermove', x, y);
    fire(canvas, 'pointerup', x, y);
}

const rowsIn = () => [...document.querySelectorAll('#list .row')];

function rowOf(tabName, name) {
    setTab(tabName);
    $('search').value = '';
    list();
    const row = rowsIn().find(r => r.querySelector('.n').textContent === name);
    if (!row) throw new Error(`No row "${name}" in ${tabName}.`);
    return row;
}

const labelled = name => [...$('inspector').querySelectorAll('label')].filter(l => l.textContent === name).map(l => l.nextElementSibling);

function setField(name, value, which = 0) {
    const input = labelled(name)[which];
    if (!input) throw new Error(`No field ${name}.`);
    if (input.type === 'checkbox') input.checked = value; else input.value = value;
    input.dispatchEvent(new Event('change'));
}

const otherOption = (name, which = 0) => {
    const input = labelled(name)[which];
    return input ? [...input.options].map(o => o.value).find(v => v && v !== input.value) : undefined;
};

function press(text) {
    const b = [...document.querySelectorAll('#inspector button, #tools button')].find(x => x.textContent === text);
    if (!b) throw new Error(`No button ${text}.`);
    if (b.disabled) throw new Error(`Button ${text} is disabled.`);
    b.click();
}

const key = k => window.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true }));

async function bridge(command) {
    const r = await run(command);
    if (!r.ok) throw new Error(`${command.op}: ${r.error}`);
    return r.value;
}

function onlyLayers(...names) {
    for (const box of document.querySelectorAll('#layers input')) box.checked = names.includes(box.id);
}

function pixelAt(lat, lon) {
    draw();
    const [x, y] = toScreen(lat, lon), d = devicePixelRatio || 1;
    return [...ctx.getImageData(Math.round(x * d), Math.round(y * d), 1, 1).data].slice(0, 3);
}

const isColour = (rgb, want) => rgb.every((v, i) => Math.abs(v - want[i]) <= 8);

function canvasPixels() {
    draw();
    return ctx.getImageData(0, 0, canvas.width, canvas.height).data;
}

// --- Measuring -----------------------------------------------------------------------------------------------------------------------

const hexAt = c => [cells.centres[c * 2], cells.centres[c * 2 + 1]];
const kmBetween = (a, b) => nm(a[0], a[1], b[0], b[1]) * 1.852;
const placeOf = o => [o.lat, o.lon];

// Hops from the sources over the hexes `pass` lets through: -1 past the limit.
function hopsFrom(sources, pass, limit = 1e9) {
    const hops = new Int32Array(cells.n).fill(-1), queue = [...sources];
    for (const s of sources) hops[s] = 0;
    for (let q = 0; q < queue.length; q++) {
        if (hops[queue[q]] >= limit) continue;
        for (const n of cells.neighbours[queue[q]]) if (hops[n] < 0 && pass(n)) { hops[n] = hops[queue[q]] + 1; queue.push(n); }
    }
    return hops;
}

// A flat km grid about a place: good enough over a few hundred km, and whole across the date line.
function kmGrid(origin) {
    const k = Math.cos(origin[0] * Math.PI / 180), lon0 = continuous(origin[1]);
    return p => [(continuous(p[1]) - lon0) * 111.195 * k, (p[0] - origin[0]) * 111.195];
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

function lineFacts() {
    return drawnLines().lines.map(l => {
        const hexes = [];
        for (const [a, b] of l.pairs) { const part = trackChain(node(a), node(b)); hexes.push(...(hexes.length ? part.slice(1) : part)); }
        const set = new Set(hexes);
        const stations = war().rail.nodes.filter(n => !n.bend && (l.pairs.flat().includes(n.id) || set.has(nodeCell(n))));
        return { points: l.points, pairs: l.pairs, hexes, set, stations, name: `${node(l.pairs[0][0])?.name} to ${node(l.pairs[l.pairs.length - 1][1])?.name}` };
    });
}

// The line walked outward from the vertex nearest a place: km along it and the point there, about every vertex.
function legOut(points, from, step, flat, km) {
    const leg = [[0, ...flat(points[from])]];
    let s = 0;
    for (let i = from + step; i >= 0 && i < points.length; i += step) {
        const [x, y] = flat(points[i]), last = leg[leg.length - 1];
        s += Math.hypot(x - last[1], y - last[2]);
        leg.push([s, x, y]);
        if (s >= km) break;
    }
    return leg;
}

const atArc = (leg, s) => {
    for (let i = 1; i < leg.length; i++) {
        if (leg[i][0] < s) continue;
        const k = (s - leg[i - 1][0]) / (leg[i][0] - leg[i - 1][0] || 1);
        return [leg[i - 1][1] + k * (leg[i][1] - leg[i - 1][1]), leg[i - 1][2] + k * (leg[i][2] - leg[i - 1][2])];
    }
    return null;
};

const turnBetween = (a, b) => { const d = Math.abs(Math.atan2(a[1], a[0]) - Math.atan2(b[1], b[0])) * 180 / Math.PI; return d > 180 ? 360 - d : d; };

// What the line does in its last hexes either side of a place: its worst turn, how far it comes back, and how hard it turns at the place itself.
function approach(place, points) {
    const flat = kmGrid(place);
    let at = 0, near = 1e9;
    points.forEach((p, i) => { const [x, y] = flat(p), d = Math.hypot(x, y); if (d < near) { near = d; at = i; } });
    const legs = [legOut(points, at, -1, flat, LAST_HEXES_KM), legOut(points, at, 1, flat, LAST_HEXES_KM)];
    let worstTurn = 0, back = 0;
    const headings = legs.map(leg => {
        const out = [];
        for (let s = 0; ; s += CHORD_KM) {
            const a = atArc(leg, s), b = atArc(leg, s + CHORD_KM);
            if (!a || !b) break;
            out.push([b[0] - a[0], b[1] - a[1]]);
        }
        for (let i = 1; i < out.length; i++) worstTurn = Math.max(worstTurn, turnBetween(out[i - 1], out[i]));
        let far = 0;
        for (const [, x, y] of leg) { const r = Math.hypot(x, y); far = Math.max(far, r); back = Math.max(back, far - r); }
        return out;
    });
    const through = headings[0][0] && headings[1][0] ? 180 - turnBetween(headings[0][0], headings[1][0]) : 0;
    return { worstTurn, back, through };
}

// --- Page, once ----------------------------------------------------------------------------------------------------------------------

function pageTests() {
    const boxes = [...document.querySelectorAll('#layers input')], names = boxes.map(b => b.id);
    for (const id of ['showBases', 'showFleets', 'showForces', 'showLand', 'showRail', 'showSides', 'showCities', 'showDepots', 'showGrid', 'showSectors', 'showNames', 'showBorders']) ok(names.includes(id), `layer ${id} exists`);
    const off = boxes.filter(b => !b.defaultChecked).map(b => b.id);
    ok(!off.length, 'all map layers are on by default', off);
    ok(window.localStorage === testEnv.memory, 'the tests run on a store in memory, not the browser\'s');
}

// --- What must hold of any state of a campaign -----------------------------------------------------------------------------------------

async function lists() {
    await t('lists are alphabetical', () => {
        for (const [name, count] of [['fleets', (C.fleets || []).length], ['forces', C.forces.length], ['bases', C.bases.length], ['land', divisions.length], ['rail', 1]]) {
            setTab(name);
            const names = rowsIn().map(r => r.querySelector('.n').textContent), wrong = names.findIndex((n, i) => i && names[i - 1].localeCompare(n) > 0);
            if (count) ok(names.length >= count, `${name} list shows everything`, `${names.length} rows of ${count}`);
            ok(wrong < 0, `${name} list is alphabetical`, wrong < 0 ? undefined : `${names[wrong - 1]} before ${names[wrong]}`);
        }
    });
    await t('lists in the panel are alphabetical', () => {
        const base = C.bases.map(b => [b, forcesAt(b.id)]).sort((a, b) => b[1].length - a[1].length)[0][0];
        select('base', base);
        const names = [...$('inspector').querySelectorAll('.row .n')].map(n => n.textContent), wrong = names.findIndex((n, i) => i && names[i - 1].localeCompare(n) > 0);
        ok(wrong < 0, `forces here at ${base.name} are alphabetical`, wrong < 0 ? undefined : `${names[wrong - 1]} before ${names[wrong]}`);
    });
    await t('a rename keeps the list sorted', () => {
        const f = C.forces[0];
        select('force', f);
        setField('Name', 'Mmm a new name');
        const names = rowsIn().map(r => r.querySelector('.n').textContent), at = names.indexOf('Mmm a new name');
        ok(at >= 0 && names.every((n, i) => !i || names[i - 1].localeCompare(n) <= 0), 'a renamed force moves to its place in the list', at);
    });
}

async function tags() {
    await t('node tags', () => {
        const nodes = war().rail.nodes, wrong = [];
        for (const n of nodes) {
            const shown = tagsOf(n);
            if (shown.some(tag => !['city', 'port', 'station'].includes(tag))) wrong.push(`${n.name}: ${shown}`);
            if (new Set(shown).size !== shown.length) wrong.push(`${n.name} repeats: ${shown}`);
            if (n.bend && n.tags?.length) wrong.push(`waypoint ${n.id} has tags`);
            if (n.kind !== undefined) wrong.push(`${n.name} keeps kind ${n.kind}`);
        }
        ok(!wrong.length, 'tags are city, port and station only, no hub', wrong.slice(0, 10));
        const station = nodes.filter(n => tagsOf(n).includes('station') !== (links().some(l => l.includes(n.id)) || railHexes().has(nodeCell(n)) || (war().rail.crossings || []).some(c => c.a === n.id || c.b === n.id)));
        ok(!station.length, '"station" is there exactly when a track reaches or runs through the hex', station.map(n => n.name).slice(0, 10));
        const noPort = nodes.filter(n => !n.bend && !tagsOf(n).includes('port') && C.bases.some(b => b.kind !== 'AirBase' && cellAt(b.lat, b.lon) === nodeCell(n)));
        ok(!noPort.length, 'a node on a port\'s hex is tagged port', noPort.map(n => n.name).slice(0, 10));
    });
    await t('the node panel offers city and port, never hub or station', () => {
        const n = war().rail.nodes.find(x => !x.bend);
        select('rail', n);
        const shown = [...$('inspector').querySelectorAll('label')].map(l => l.textContent);
        ok(labelled('City').length === 1 && labelled('Port').length === 1, 'city and port tick boxes');
        ok(!shown.some(s => /^(hub|station)$/i.test(s)), 'no hub or station tick box', shown);
    });
    await t('list colours are the tags', () => {
        setTab('rail');
        const wrong = [];
        for (const row of rowsIn()) {
            const name = row.querySelector('.n').textContent, tagText = row.querySelector('.w').textContent, colour = getComputedStyle(row.querySelector('.dot')).backgroundColor.match(/\d+/g).map(Number);
            const want = tagText.includes('station') ? GOLD : WHITE;
            if (!isColour(colour, want)) wrong.push(`${name} (${tagText}): ${colour}`);
        }
        ok(!wrong.length, 'in the Nodes list stations are gold, the rest white', wrong.slice(0, 10));
        const waypoints = rowsIn().filter(r => /^(Waypoint|bend)/.test(r.querySelector('.n').textContent));
        ok(!waypoints.length, 'waypoints are not in the Nodes list');
    });
    await t('map colours are the tags', () => {
        onlyLayers('showRail', 'showCities');
        const nodeHexes = new Set(war().rail.nodes.map(nodeCell));
        const wrong = [];
        const sample = (place, want, name) => {
            OPS.view({ lat: place[0], lon: place[1], zoom: 2 });
            const rgb = pixelAt(...place);
            if (!isColour(rgb, want)) wrong.push(`${name}: ${rgb}`);
        };
        const stations = war().rail.nodes.filter(n => !n.bend && tagsOf(n).includes('station')), lone = war().rail.nodes.filter(n => !n.bend && !tagsOf(n).includes('station'));
        for (const n of stations.slice(0, 12)) sample(nodePlace(n), GOLD, `station ${n.name}`);
        for (const n of lone.slice(0, 12)) sample(nodePlace(n), WHITE, `node ${n.name}, no track`);
        const cities = cityList.filter(k => cellAt(k.lat, k.lon) >= 0 && !nodeHexes.has(cellAt(k.lat, k.lon)));
        for (const k of cities.filter(k => railHexes().has(cellAt(k.lat, k.lon))).slice(0, 12)) sample(placeOf(k), GOLD, `city ${k.name} on a track`);
        for (const k of cities.filter(k => !railHexes().has(cellAt(k.lat, k.lon))).slice(0, 12)) sample(placeOf(k), WHITE, `city ${k.name}, no track`);
        ok(!wrong.length, 'on the map stations are gold, what no track reaches white', wrong.slice(0, 12));
        const stationHexes = new Set(war().rail.nodes.filter(n => !n.bend).map(nodeCell)), underWaypoints = [];
        for (const k of cityList.filter(k => cellAt(k.lat, k.lon) >= 0 && nodeHexes.has(cellAt(k.lat, k.lon)) && !stationHexes.has(cellAt(k.lat, k.lon)))) {
            OPS.view({ lat: k.lat, lon: k.lon, zoom: 2 });
            if (!isColour(pixelAt(k.lat, k.lon), GOLD)) underWaypoints.push(k.name);
        }
        ok(!underWaypoints.length, 'a city with a waypoint on its hex is still drawn, gold', underWaypoints);
    });
}

async function nodes() {
    await t('one node per hex', () => {
        const doubles = OPS.doubles();
        ok(!doubles.length, 'no hex holds two nodes', doubles.slice(0, 10));
    });
    await t('nodes stand at the true place', () => {
        const wrong = [];
        for (const n of war().rail.nodes.filter(x => !x.bend)) {
            const c = nodeCell(n), place = nodePlace(n), own = [...cityList, ...C.bases.filter(b => b.kind !== 'AirBase')].filter(p => cellAt(p.lat, p.lon) === c);
            if (c < 0) wrong.push(`${n.name}: on no hex`);
            else if (own.length && !own.some(p => kmBetween(place, placeOf(p)) <= ON_LINE_KM)) wrong.push(`${n.name}: ${Math.min(...own.map(p => kmBetween(place, placeOf(p)))).toFixed(1)} km from ${own.map(p => p.name).join(', ')}`);
        }
        ok(!wrong.length, 'a node stands at its city or port', wrong.slice(0, 12));
    });
    await t('waypoints stand on hex centres', () => {
        const wrong = war().rail.nodes.filter(n => n.bend && kmBetween(nodePlace(n), hexAt(nodeCell(n))) > 0.01);
        ok(!wrong.length, 'waypoints are at their hex\'s centre', wrong.map(n => n.id).slice(0, 10));
    });
}

async function railway() {
    const facts = () => lineFacts();
    await t('tracks follow the hexes', () => {
        const blocked = drawnLines().blocked.map(([p, q]) => `${p.name} to ${q.name}`);
        ok(!blocked.length, 'every link has a land route', blocked.slice(0, 10));
        const notAdjacent = [];
        for (const [a, b] of links()) {
            if (!node(a) || !node(b)) { notAdjacent.push(`${a}-${b}: no such node`); continue; }
            const chain = trackChain(node(a), node(b));
            if (!chain) continue;
            for (let i = 1; i < chain.length; i++) if (!cells.neighbours[chain[i - 1]].includes(chain[i])) notAdjacent.push(`${a}-${b}`);
        }
        ok(!notAdjacent.length, 'a link is a chain of neighbouring hexes', notAdjacent.slice(0, 10));
    });
    await t('a line passes through every station and city on it', () => {
        const missed = [];
        for (const line of facts()) {
            for (const n of line.stations) { const km = kmToLine(nodePlace(n), line.points); if (km > ON_LINE_KM) missed.push(`${n.name} ${km.toFixed(2)} km off ${line.name}`); }
            for (const k of cityList) if (line.set.has(cellAt(k.lat, k.lon))) { const km = kmToLine(placeOf(k), line.points); if (km > ON_LINE_KM) missed.push(`city ${k.name} ${km.toFixed(2)} km off ${line.name}`); }
            for (const b of C.bases.filter(x => x.kind !== 'AirBase')) if (line.set.has(cellAt(b.lat, b.lon)) && !cityList.some(k => cellAt(k.lat, k.lon) === cellAt(b.lat, b.lon))) { const km = kmToLine(placeOf(b), line.points); if (km > ON_LINE_KM) missed.push(`port ${b.name} ${km.toFixed(2)} km off ${line.name}`); }
        }
        ok(!missed.length, `no line misses a station or city by more than ${ON_LINE_KM} km`, `${missed.length} missed: ${missed.slice(0, 14).join('; ')}`);
    });
    await t('no hook at a station', () => {
        const hooks = [], backs = [], spikes = [], measured = [];
        for (const line of facts()) {
            const places = [...new Map([...line.stations.map(n => [n.name, nodePlace(n)]), ...cityList.filter(k => line.set.has(cellAt(k.lat, k.lon))).map(k => [k.name, placeOf(k)])]).entries()];
            for (const [name, place] of places) {
                const a = approach(place, line.points);
                measured.push(a.worstTurn);
                if (a.worstTurn >= HOOK_TURN) hooks.push(`${name} ${a.worstTurn.toFixed(0)} deg on ${line.name}`);
                if (a.back > BACKTRACK_KM) backs.push(`${name} ${a.back.toFixed(1)} km on ${line.name}`);
                if (a.through >= SPIKE_TURN) spikes.push(`${name} ${a.through.toFixed(0)} deg on ${line.name}`);
            }
        }
        ok(measured.length > 0, 'stations were measured');
        ok(!hooks.length, `no turn of ${HOOK_TURN} degrees in the last ${LAST_HEXES_KM} km before a station`, `${hooks.length}: ${hooks.slice(0, 14).join('; ')}`);
        ok(!backs.length, `leaving a station a line comes back no more than ${BACKTRACK_KM} km`, `${backs.length}: ${backs.slice(0, 14).join('; ')}`);
        ok(!spikes.length, `no line running through a station turns back ${SPIKE_TURN} degrees`, `${spikes.length}: ${spikes.slice(0, 14).join('; ')}`);
    });
    await t('lines keep to their hexes', () => {
        const strung = [], wandered = [], tears = [], offCentre = [];
        for (const line of facts()) {
            const pinned = new Set();
            line.hexes.forEach((c, i) => { if (pinIn(c) || i === 0 || i === line.hexes.length - 1) for (let k = -TRACK_APPROACH - 2; k <= TRACK_APPROACH + 2; k++) pinned.add(i + k); });
            line.hexes.forEach((c, i) => {
                const km = kmToLine(hexAt(c), line.points);
                if (km > VISITS_HEX_KM) strung.push(`${line.name} misses a hex by ${km.toFixed(1)} km`);
                else if (!pinned.has(i) && km > CENTRE_KM) offCentre.push(`${line.name} ${km.toFixed(1)} km off a centre`);
            });
            const centres = line.hexes.map(hexAt);
            for (const p of line.points.filter((_, i) => i % 3 === 0)) {
                const km = Math.min(...centres.map(h => kmBetween(p, h)));
                if (km > LEAVES_HEXES_KM) { wandered.push(`${line.name} ${km.toFixed(1)} km from its hexes`); break; }
            }
            for (let i = 1; i < line.points.length; i++) { const km = kmBetween(line.points[i - 1], line.points[i]); if (km > JUMP_KM) { tears.push(`${line.name} ${km.toFixed(1)} km`); break; } }
            for (let i = 1; i < line.points.length; i++) if (Math.abs(continuous(line.points[i - 1][1]) - continuous(line.points[i][1])) > 90) { tears.push(`${line.name} jumps across the map`); break; }
        }
        ok(!strung.length, `a line visits every hex of its chain, within ${VISITS_HEX_KM} km`, `${strung.length}: ${strung.slice(0, 10).join('; ')}`);
        ok(!offCentre.length, `away from stations a line runs on the hex centres, within ${CENTRE_KM} km`, `${offCentre.length}: ${offCentre.slice(0, 10).join('; ')}`);
        ok(!wandered.length, `a line never leaves its hexes by more than ${LEAVES_HEXES_KM} km`, wandered.slice(0, 10));
        ok(!tears.length, 'no line is torn', tears.slice(0, 10));
    });
    await t('the eraser finds a line where it is drawn', () => {
        const misses = [];
        for (const line of facts()) {
            for (let i = 0; i < line.points.length; i += 4) {
                if (i && i >= line.points.length - 1) break;
                OPS.view({ lat: line.points[i][0], lon: line.points[i][1], zoom: 4 });
                const [x, y] = toScreen(...line.points[i]);
                if (!lineAt(x, y)) { misses.push(line.name); break; }
            }
        }
        ok(!misses.length, 'clicking a drawn line with the eraser hits it', `${misses.length} lines: ${misses.slice(0, 10).join('; ')}`);
    });
}

async function supply() {
    await t('depots', () => {
        const list_ = depots();
        ok(list_.length > 0, 'there are depots');
        const wrong = [], far = [];
        for (const side of C.sides.map(s => s.id)) {
            const mine = list_.filter(d => d.side === side), own = c => cells.owner[c] === side;
            // (A port counts as rail: coast with no track is fed by sea.)
            const rail = []; for (const c of railHexes()) if (own(c)) rail.push(c);
            for (const b of C.bases) { const c = cellAt(b.lat, b.lon); if (b.kind !== 'AirBase' && c >= 0 && own(c) && !rail.includes(c)) rail.push(c); }
            const fromRail = hopsFrom(rail, own), depth = behindFront(side);
            for (const d of mine) {
                if (cells.owner[d.cell] !== side) wrong.push(`depot on the wrong side at ${d.lat},${d.lon}`);
                if (depth[d.cell] === 0) wrong.push(`depot on the front at ${d.lat},${d.lon}`);
                if (fromRail[d.cell] < 0 || fromRail[d.cell] > RAIL_REACH) far.push(`${side} ${d.lat},${d.lon}: ${fromRail[d.cell] < 0 ? 'no rail or port on its land' : fromRail[d.cell] + ' hexes'}`);
            }
        }
        ok(!wrong.length, 'depots stand behind their side\'s front', wrong.slice(0, 10));
        ok(!far.length, `depots are within ${RAIL_REACH} hexes of rail or a port`, `${far.length} of ${list_.length}: ${far.slice(0, 10).join('; ')}`);
    });
    await t('supply areas', () => {
        const list_ = depots(), overlaps = [];
        let wrongFeed = 0, unfed = 0;
        for (const side of C.sides.map(s => s.id)) {
            const mine = list_.filter(d => d.side === side), own = c => cells.owner[c] === side, hops = hopsFrom(mine.map(d => d.cell), own, FEED_HEXES);
            for (let i = 0; i < cells.n; i++) {
                if (!own(i)) continue;
                if (depotFed[i] > FEED_HEXES) wrongFeed++;
                if (hops[i] >= 0 && depotFed[i] !== hops[i]) wrongFeed++;
                if (hops[i] < 0 && depotFed[i] >= 0) unfed++;
            }
            const areas = mine.map(d => hopsFrom([d.cell], own, FEED_HEXES));
            for (let a = 0; a < mine.length; a++) {
                for (let b = a + 1; b < mine.length; b++) {
                    let shared = 0;
                    for (let i = 0; i < cells.n; i++) if (areas[a][i] >= 0 && areas[b][i] >= 0) shared++;
                    if (shared) overlaps.push(`${side} ${mine[a].lat},${mine[a].lon} and ${mine[b].lat},${mine[b].lon}: ${shared} hexes`);
                }
            }
        }
        ok(!wrongFeed, `a depot feeds its side's land out to ${FEED_HEXES} hexes and no further`, `${wrongFeed} hexes`);
        ok(!unfed, 'no hex is fed from further than that', `${unfed} hexes`);
        ok(!overlaps.length, `no two depots' ${FEED_HEXES}-hex areas overlap`, `${overlaps.length} pairs: ${overlaps.slice(0, 8).join('; ')}`);
    });
    await t('supply decreases with distance', () => {
        const picture = supplyLayer().getContext('2d').getImageData(0, 0, cells.w, cells.h).data, byHops = new Map();
        for (let i = 0; i < cells.n; i++) {
            if (depotFed[i] < 0 || byHops.has(depotFed[i])) continue;
            const k = cells.starts[i + 1];
            if (k < cells.starts[i + 2]) byHops.set(depotFed[i], picture[cells.pixels[k] * 4 + 3]);
        }
        const steps = [...byHops.keys()].sort((a, b) => a - b), alpha = steps.map(s => byHops.get(s));
        ok(steps[steps.length - 1] === FEED_HEXES, `the supply picture reaches ${FEED_HEXES} hexes`, steps);
        ok(alpha.every((a, i) => !i || a < alpha[i - 1]), 'each hex further has less supply', alpha);
    });
    await t('depots in the edit', () => {
        same(edit().depots, depots().map(d => ({ side: d.side, lat: d.lat, lon: d.lon, cell: cells.ids[d.cell] })), 'the edit lists the depots as shown');
    });
}

async function units() {
    await t('units stand on hexes', () => {
        const lost = placed().filter(d => unitCell(d) < 0);
        ok(!lost.length, 'every placed unit stands on a hex', lost.map(d => d.name).slice(0, 10));
        const off = placed().filter(d => { const c = unitCell(d); return c >= 0 && kmBetween(unitPlace(d), hexAt(c)) > 0.01; });
        ok(!off.length, 'units are drawn at the hex centre', off.map(d => d.name).slice(0, 10));
        const none = divisions.length - placed().length;
        ok(!none, 'every land unit has a place', `${none} without`);
    });
}

async function keysAndFleets() {
    await t('edit keys are unique', () => {
        for (const [name, { key: k }] of Object.entries(LISTS)) {
            const all = LISTS[name].get().map(i => i[k]), twice = all.filter((v, i) => all.indexOf(v) !== i);
            ok(!twice.length, `${name} keys are unique`, twice.slice(0, 8));
        }
    });
    await t('fleets have a fleet base', () => {
        if (!(C.fleets || []).length) return skip('fleets', 'none in this campaign');
        const wrong = C.fleets.filter(f => { const b = C.bases.find(x => x.id === f.base); return !b || b.side !== f.side; });
        ok(!wrong.length, 'each fleet has a fleet base of its side', wrong.map(f => f.name));
        setTab('fleets');
        ok(rowsIn().length === C.fleets.length, 'the Fleets list shows every fleet');
        const shown = rowsIn().every(r => C.bases.some(b => b.name === r.querySelector('.w').textContent));
        ok(shown, 'the Fleets list shows each fleet base');
        const f = C.fleets[0], force = C.forces.find(x => x.side === f.side);
        select('fleet', f);
        ok(labelled('Fleet base').length === 1, 'a fleet\'s panel has a fleet base');
        ok(!/home ?port/i.test($('inspector').textContent), 'a fleet has no "home port"');
        select('force', force);
        ok(labelled('Fleet').length === 1 && labelled('Fleet base').length === 1, 'a force\'s panel shows its fleet and fleet base');
        ok(!/home ?port/i.test($('inspector').textContent), 'a force has no "home port"');
        select('base', C.bases.find(b => b.id === f.base));
        ok(/FLEET BASE OF/.test($('inspector').textContent), 'a fleet base says so');
    });
    await t('layers change the picture', () => {
        const differs = id => { const on = canvasPixels().slice(); $(id).checked = false; const off = canvasPixels(); $(id).checked = true; let n = 0; for (let i = 0; i < on.length; i += 4) if (on[i] !== off[i] || on[i + 1] !== off[i + 1] || on[i + 2] !== off[i + 2]) n++; return n; };
        for (const id of ['showBases', 'showFleets', 'showForces', 'showLand', 'showRail', 'showSides', 'showCities', 'showDepots', 'showSectors', 'showNames', 'showBorders']) ok(differs(id) > 0, `the ${id} layer shows on the map`);
        const c = Math.floor(cells.n / 2);
        OPS.view({ lat: cells.centres[c * 2], lon: cells.centres[c * 2 + 1], zoom: 1 });
        ok(differs('showGrid') > 0, 'the hex grid shows on the map');
    });
}

// --- Every way to change something ---------------------------------------------------------------------------------------------------

async function path(name, act, check, o = {}) {
    await t(name, async () => {
        const steps = undoStack.length;
        await act();
        const e = edit(), text = JSON.stringify(e);
        if (!o.mayBeEmpty) ok(editCount(e) > 0, `${name}: shows in the edit`);
        ok(!/"_(key|new)"/.test(text), `${name}: nothing internal in the edit`);
        check?.(e);
        ok(undoStack.length - steps <= (o.steps || 1), `${name}: one undo step`, `${undoStack.length - steps} steps`);
        while (undoStack.length > steps) undo();
        same(edit(), JSON.parse(blankEdit), `${name}: undo returns to no changes`);
        await reload();
        applyEdit(JSON.parse(text));
        refresh();
        same(edit(), JSON.parse(text), `${name}: restored on fresh data gives the same edit`);
    });
}

const uniqueName = (items, test = () => true) => items.find(i => test(i) && items.filter(x => x.name === i.name).length === 1);

function seaPoint() {
    for (const f of atSea()) if (!isLand(...f.at) && !C.bases.some(b => kmBetween(placeOf(b), f.at) < 60)) return [round(f.at[0] + 0.2), round(f.at[1] + 0.2)];
    return null;
}

function emptyHexes() {
    const taken = new Set([...war().rail.nodes.map(nodeCell), ...placed().map(unitCell), ...C.bases.map(b => cellAt(b.lat, b.lon)), ...cityList.map(k => cellAt(k.lat, k.lon))]);
    for (const c of railHexes()) taken.add(c);
    return c => !taken.has(c);
}

// A land hex with nothing on it or beside it, of a side, near a place if given.
function plainHex(near, side, skipHexes = new Set()) {
    const empty = emptyHexes();
    let best = -1, bestKm = 1e9;
    for (let i = 0; i < cells.n; i++) {
        if (!empty(i) || !cells.neighbours[i].every(empty) || skipHexes.has(i) || cells.neighbours[i].length < 4 || (side && cells.owner[i] !== side)) continue;
        if (!near) return i;
        const km = kmBetween(near, hexAt(i));
        if (km < bestKm) { bestKm = km; best = i; }
    }
    return best;
}

async function basePaths() {
    const naval = uniqueName(C.bases, b => b.kind !== 'AirBase'), withField = uniqueName(C.bases, b => b.field), id = naval.id, base = () => C.bases.find(b => b.id === id);
    await path('base dragged', () => { const b = base(); dragRow(rowOf('bases', b.name), b.lat + 0.31, b.lon + 0.27); },
        e => ok(e.bases.changed[id]?.lat !== undefined && e.bases.changed[id]?.lon !== undefined, 'a dragged base records where'));
    if (withField) {
        const fid = withField.id;
        await path('base with airfield dragged', () => { const b = C.bases.find(x => x.id === fid); dragRow(rowOf('bases', b.name), b.lat + 0.3, b.lon + 0.3); },
            e => ok(e.bases.changed[fid]?.field, 'its airfield moves with it'));
    } else skip('base with airfield dragged', 'no base has a field');
    for (const [title, field, value] of [['base renamed', 'Name', 'Test name'], ['base income', 'Income', 7]]) await path(title, () => { select('base', base()); setField(field, value); });
    // (A base nothing names can change side and depot; the refusals have their own test.)
    const freeId = uniqueName(C.bases, b => !usedBy(b.id, b).filter(u => u !== 'landWar').length && !b.depot)?.id, free = () => C.bases.find(b => b.id === freeId);
    for (const [title, field] of [['base nation', 'Nation'], ['base weight', 'Weight']]) await path(title, () => { select('base', base()); setField(field, otherOption(field)); });
    if (freeId) {
        await path('base side', () => { select('base', free()); setField('Side', otherOption('Side')); });
        await path('base depot flag', () => { select('base', free()); setField('Depot', !free().depot); });
    } else skip('base side', 'every base is named by something');
    const newBase = () => { setTab('bases'); press('New base'); clickMap(...(seaPoint() || hexAt(plainHex()))); };
    await path('new base', newBase, e => ok(e.bases.added.length === 1, 'the new base is in the edit'));
    await path('new base given an id and a kind', () => { newBase(); setField('Id', 'test_base'); setField('Kind', 'AirBase'); },
        e => ok(e.bases.added[0]?.id === 'test_base' && e.bases.added[0]?.kind === 'AirBase', 'the new base is in the edit'), { steps: 3 });
    const unused = uniqueName(C.bases, b => !C.forces.some(f => f.base === b.id) && !usedBy(b.id, b).length);
    if (unused) await path('base deleted', () => { select('base', C.bases.find(b => b.id === unused.id)); press('Delete base'); }, e => ok(e.bases.removed.includes(unused.id), 'the removal is in the edit'));
    else skip('base deleted', 'every base holds a force or a fleet');
}

async function forcePaths() {
    // (A force nothing names: those the campaign names can't be deleted or lose their ships, which has its own test.)
    const inPort = uniqueName(C.forces, f => !f.at && f.type !== 'Air' && f.units?.length && !usedBy(f.name, f).length && !f.units.flatMap(shipsOf).some(shipSpoken)), sailing = uniqueName(atSea(), f => C.bases.some(b => b.id === f.base));
    const key_ = inPort._key, force = () => C.forces.find(f => f._key === key_);
    const sea = seaPoint();
    if (sea) await path('force dragged to sea', () => dragRow(rowOf('forces', force().name), ...sea), e => same(e.forces.changed[key_]?.at, sea, 'it stands where it was dropped'));
    else skip('force dragged to sea', 'no open sea found');
    if (sailing) await path('force put in port', () => { select('force', C.forces.find(f => f._key === sailing._key)); press('Put in port'); }, e => ok(e.forces.changed[sailing._key]?.at === null, 'its place at sea is gone'));
    else skip('force put in port', 'none at sea');
    const dock = C.bases.find(b => b.side === inPort.side && b.kind !== 'AirBase' && b.id !== inPort.base && !C.bases.some(o => o !== b && kmBetween(placeOf(o), placeOf(b)) < 25));
    await path('force docked at another base', () => dragRow(rowOf('forces', force().name), dock.lat, dock.lon, 8), e => ok(e.forces.changed[key_]?.base === dock.id, 'its base is the one it was dropped on'));
    await path('force starts at another base', () => { select('force', force()); setField('Starts at', dock.id); });
    await path('force renamed', () => { select('force', force()); setField('Name', 'Test force'); });
    await path('force flag', () => { select('force', force()); const v = otherOption('Flag'); if (!v) throw new Error('No other flag.'); setField('Flag', v); });
    await path('ship added to a force', () => {
        select('force', force());
        const unit = window.DCM_UNITS.find(u => u.kind === 'ship' && inService(u)), search = $('inspector').querySelector('input[placeholder^="Add"]');
        search.value = unit.id; search.dispatchEvent(new Event('input'));
        $('inspector').querySelector('.results .row').click();
    }, e => ok(e.forces.changed[key_]?.units?.length === inPort.units.length + 1, 'one more unit'));
    await path('ships counted', () => { select('force', force()); const i = $('inspector').querySelector('input.count'); i.value = 9; i.dispatchEvent(new Event('change')); });
    await path('ships named', () => { select('force', force()); const i = $('inspector').querySelector('input[placeholder="Names, split by ;"]'); i.value = 'Alpha; Bravo'; i.dispatchEvent(new Event('change')); });
    await path('ship removed from a force', () => { select('force', force()); $('inspector').querySelector('.unit button.x').click(); });
    await path('new force', () => { select('base', C.bases.find(b => b.id === inPort.base)); press('New force here'); }, e => ok(e.forces.added.length === 1, 'the new force is in the edit'));
    await path('force deleted', () => { select('force', force()); press('Delete force'); }, e => ok(e.forces.removed.includes(key_), 'the removal is in the edit'));
}

async function landPaths() {
    const unit = uniqueName(placed(), u => u.corps && war().corps?.some(c => c.id === u.corps)) || uniqueName(placed()), key_ = unit._key, u = () => divisions.find(d => d._key === key_);
    const to = plainHex(unit.at, unit.side);
    await path('land unit dragged', () => dragRow(rowOf('land', u().name), ...hexAt(to)), e => same(e.divisions.changed[key_]?.at, hexAt(to), 'it stands on the hex\'s centre'));
    await path('new land unit', () => { setTab('land'); press('New land unit'); clickMap(...hexAt(to)); }, e => {
        ok(e.divisions.added.length === 1, 'the new unit is in the edit');
        same(e.divisions.added[0]?.at, hexAt(to), 'it stands on the hex\'s centre');
        ok(e.divisions.added[0]?.side === cells.owner[to], 'it takes the side of the land');
    });
    await path('land unit deleted', () => { select('division', u()); press('Delete unit'); }, e => ok(e.divisions.removed.includes(key_), 'the removal is in the edit'));
    await path('land unit renamed', () => { select('division', u()); setField('Name', 'Test division'); });
    await path('land unit strength', () => { select('division', u()); setField('Strength', 55); });
    await path('land unit brigade flag', () => { select('division', u()); setField('Brigade', !u().brigade); });
    for (const field of ['Nation', 'Type', 'Corps', 'Side']) {
        select('division', u());
        if (!otherOption(field)) { skip(`land unit ${field}`, 'the panel offers no other'); continue; }
        await path(`land unit ${field}`, () => { select('division', u()); setField(field, otherOption(field)); });
    }
    await path('new corps', () => { window.prompt = () => 'TEST CORPS'; select('division', u()); press('New corps'); }, e => {
        ok(e.corps.added[0]?.name === 'TEST CORPS', 'the corps is in the edit');
        ok(e.divisions.changed[key_]?.corps === e.corps.added[0]?.id, 'the unit is in it');
    });
    if (unit.corps) {
        const cid = unit.corps;
        await path('corps renamed', () => { select('division', u()); setField('Name', 'Test corps', 1); }, e => ok(e.corps.changed[cid]?.name === 'Test corps', 'the corps name is in the edit'));
        await path('corps parent', () => { select('division', u()); setField('Parent', 'Test army'); });
    }
}

async function railPaths() {
    const rail = war().rail.nodes, linked = uniqueName(rail.filter(n => !n.bend && links().some(l => l.includes(n.id)))), id = linked.id, n = () => node(id);
    const free = plainHex(nodePlace(linked));
    await path('node dragged', () => dragRow(rowOf('rail', n().name), ...hexAt(free)), e => ok(e.railNodes.changed[id]?.lat !== undefined, 'where it went is in the edit'));
    await path('node renamed', () => { select('rail', n()); setField('Name', 'Test node'); });
    await path('port tag', () => { select('rail', n()); setField('Port', !n().tags.includes('port')); });
    await path('node country', () => { select('rail', n()); setField('Country', otherOption('Country')); });
    await path('node theatre', () => { select('rail', n()); setField('Theatre', 'Test theatre'); });
    await path('node base', () => { select('rail', n()); setField('Base', C.bases[0].id); });
    await path('node source flag', () => { select('rail', n()); setField('Source', !n().source); });
    await path('node deleted', () => { select('rail', n()); press('Delete node'); }, e => { ok(e.railNodes.removed.includes(id), 'the removal is in the edit'); ok(e.railLinks && !e.railLinks.flat().includes(id), 'its links go with it'); });
    await path('node deleted with the Delete key', () => { select('rail', n()); key('Delete'); }, e => ok(e.railNodes.removed.includes(id), 'the removal is in the edit'));
    await path('link removed', () => { select('rail', n()); $('inspector').querySelector('.row button.x').click(); }, e => ok(e.railLinks?.length === links().length && links().length === JSON.parse(pristine[data.id]).campaign.landWar.rail.links.length - 1, 'one link fewer'));

    const city = keyCitiesFree()[0];
    if (city) {
        await path('new node on a city', () => { setTab('rail'); press('New node'); clickMap(city.lat, city.lon); }, e => {
            const made = e.railNodes.added[0];
            ok(made?.name === city.name, 'it takes the city\'s name', made);
            ok(made && !made.bend, 'it is a station, not a waypoint');
        });
        const withCity = () => war().rail.nodes.find(x => !x.bend && cityList.some(k => cellAt(k.lat, k.lon) === nodeCell(x)));
        const cid = withCity()?.id;
        if (cid) await path('city tag taken off', () => { const x = node(cid); select('rail', x); setField('City', false); }, e => ok(e.cities.removed.length === 1, 'the city goes with its tag'));
    } else skip('new node on a city', 'every city has a node');
    const noCity = rail.find(x => !x.bend && !cityList.some(k => k.name === x.name || cellAt(k.lat, k.lon) === nodeCell(x)) && C.bases.every(b => cellAt(b.lat, b.lon) !== nodeCell(x)));
    if (noCity) await path('city tag put on', () => { const x = node(noCity.id); select('rail', x); if (x.tags.includes('city')) setField('City', false); setField('City', true); }, e => ok(e.cities.added.length === 1, 'a city comes with its tag'), { steps: 3 });
    else skip('city tag put on', 'every node stands on a city');
    await path('new node on plain land', () => {
        window.prompt = () => 'Test node';
        setTab('rail'); press('New node');
        const spot = hexAt(plainHex());
        clickMap(...spot);
    }, e => ok(e.railNodes.added[0]?.name === 'Test node', 'it takes the name given'));

    await path('waypoint made a station', async () => {
        window.prompt = () => 'Test station';
        await bridge({ op: 'railLine', points: [id, hexAt(plainHex(nodePlace(n())))] });
        select('rail', war().rail.nodes.find(x => x.bend));
        press('Make it a station');
    }, e => ok(e.railNodes.added[0]?.name === 'Test station' && !e.railNodes.added[0]?.bend, 'it is no waypoint now'), { steps: 2 });
    await path('waypoint deleted', async () => {
        await bridge({ op: 'railLine', points: [id, hexAt(plainHex(nodePlace(n())))] });
        select('rail', war().rail.nodes.find(x => x.bend));
        press('Delete node');
    }, null, { steps: 2, mayBeEmpty: true });

    const places = unlinkedPlaces();
    const placeOn = places.find(p => p.tags.includes('station')), placeOff = places.find(p => !p.tags.includes('station'));
    for (const [title, chosen] of [['place on a track made a node', placeOn], ['place off the tracks made a node', placeOff]]) {
        if (!chosen) { skip(title, 'none in this campaign'); continue; }
        await path(title, () => {
            const p = unlinkedPlaces().find(x => x.name === chosen.name);
            select('place', p); press('Make it a node');
        }, e => ok(e.railNodes.added[0]?.name === chosen.name, 'the node is in the edit', e.railNodes.added));
    }
    await path('line drawn', () => { const a = drawTestLine(); if (!a) throw new Error('No room for a line.'); }, e => ok(e.railLinks, 'the links are in the edit'), { steps: 6 });
    await path('line erased', () => {
        const seg = drawnLines().segments[0], mid = seg.points[seg.points.length >> 1];
        setTab('rail'); press('Erase line'); clickMap(...mid, 2); key('Escape');
    }, e => ok(e.railLinks, 'the links are in the edit'));
}

const keyCitiesFree = () => cityList.filter(k => { const c = cellAt(k.lat, k.lon); return c >= 0 && !war().rail.nodes.some(n => nodeCell(n) === c) && !C.bases.some(b => cellAt(b.lat, b.lon) === c) && !cityList.some(o => o !== k && cellAt(o.lat, o.lon) === c); });

// City, plain land, city: the clicks of a person drawing a line.
function drawTestLine() {
    const free = keyCitiesFree().filter(k => !railHexes().has(cellAt(k.lat, k.lon)));
    let pair = null, best = 1e9;
    for (const a of free) for (const b of free) { const km = kmBetween(placeOf(a), placeOf(b)); if (a !== b && km > 150 && km < best) { best = km; pair = [a, b]; } }
    if (!pair) return null;
    // (Nothing that would make a station, as near the middle as can be: a hairpin of the test's own would read as a hook.)
    const halfway = [(pair[0].lat + pair[1].lat) / 2, (pair[0].lon + pair[1].lon) / 2], busy = new Set([...war().rail.nodes.map(nodeCell), ...C.bases.map(b => cellAt(b.lat, b.lon)), ...cityList.map(k => cellAt(k.lat, k.lon)), ...railHexes()]);
    let middle = -1, nearest_ = 1e9;
    for (let i = 0; i < cells.n; i++) { const km = kmBetween(halfway, hexAt(i)); if (km < nearest_ && !busy.has(i)) { nearest_ = km; middle = i; } }
    setTab('rail'); press('Draw line');
    clickMap(pair[0].lat, pair[0].lon);
    clickMap(...hexAt(middle));
    clickMap(pair[1].lat, pair[1].lon);
    key('Escape');
    return { a: pair[0], b: pair[1], middle };
}

async function fleetPaths() {
    const fleets = C.fleets || [];
    if (!fleets.length) return skip('fleet edits', 'no fleets in this campaign');
    const fid = fleets.find(f => C.bases.filter(b => b.side === f.side && b.kind !== 'AirBase').length > 1).id, f = () => C.fleets.find(x => x.id === fid);
    await path('fleet renamed', () => { select('fleet', f()); setField('Name', 'Test fleet'); }, e => ok(e.fleets.changed[fid]?.name === 'Test fleet', 'the name is in the edit'));
    await path('fleet base changed', () => { select('fleet', f()); setField('Fleet base', otherOption('Fleet base')); }, e => ok(e.fleets.changed[fid]?.base, 'the fleet base is in the edit'));
    await path('fleet depot changed', () => { select('fleet', f()); setField('Depot', otherOption('Depot')); });
}

const firstFront = side => { for (let i = 0; i < cells.n; i++) if (isFront(i, side) && cells.neighbours[i].length >= 5) return i; return -1; };

function strokeAt(place, side, size) {
    setTab('front');
    brush.side = side; brush.size = size;
    const [x, y] = look(place[0], place[1], 2);
    fire(canvas, 'pointermove', x, y);
    fire(canvas, 'pointerdown', x, y);
    fire(canvas, 'pointermove', x + 3, y);
    fire(canvas, 'pointerup', x + 3, y);
}

async function frontPaths() {
    const side = 'blue', other = 'red', h = firstFront(side), enemy = cells.neighbours[h].find(n => cells.owner[n] === other);
    await path('front painted', () => strokeAt(hexAt(enemy), side, 3), e => ok(Object.keys(e.startCells).length > 0, 'the painted cells are in the edit'));
    await t('painting and restoring leaves no change', () => {
        strokeAt(hexAt(enemy), side, 3);
        strokeAt(hexAt(enemy), 'default', 5);
        same(edit().startCells, {}, 'restored land is no change');
    });
}

const positions = () => placed().map(d => [d._key, d.at.join()]);

async function bridgePaths() {
    const b = C.bases[0], f = uniqueName(C.forces), u = uniqueName(placed()), r = uniqueName(war().rail.nodes.filter(x => !x.bend && links().some(l => l.includes(x.id)))), c = cityList[0];
    const front = hexAt(firstFront('blue'));
    const one = async (name, command, o = {}) => path(`command ${command.op}${o.tag ? ` (${o.tag})` : ''}`, () => bridge(command), o.check, { mayBeEmpty: o.mayBeEmpty });
    await one('moveBase', { op: 'moveBase', name: b.id, lat: b.lat + 0.2, lon: b.lon + 0.2 });
    const sea = seaPoint();
    if (sea) await one('moveForce', { op: 'moveForce', name: f.name, lat: sea[0], lon: sea[1] });
    await one('moveUnit', { op: 'moveUnit', name: u.name, lat: front[0], lon: front[1] });
    await one('set', { op: 'set', kind: 'force', name: f.name, fields: { name: 'Set by command' } }, { tag: 'a force' });
    await one('set', { op: 'set', kind: 'unit', name: u.name, fields: { strength: 42 } }, { tag: 'a unit' });
    await one('set', { op: 'set', kind: 'rail', name: r.id, fields: { id: 'renamed_node' } }, { tag: 'a node id' });
    await one('set', { op: 'set', kind: 'city', name: c.name, fields: { tier: 'minor', weight: 1 } }, { tag: 'a city' });
    await one('addForce', { op: 'addForce', name: 'Command force', base: b.id });
    await one('addUnit', { op: 'addUnit', name: 'Command division', lat: front[0], lon: front[1] });
    await one('remove', { op: 'remove', kind: 'unit', name: u.name }, { tag: 'a unit' });
    const freeForce = C.forces.find(x => !usedBy(x.name, x).length && !(x.units || []).flatMap(shipsOf).some(shipSpoken));
    await one('remove', { op: 'remove', kind: 'force', name: freeForce.name }, { tag: 'a force' });
    await one('remove', { op: 'remove', kind: 'rail', name: r.id }, { tag: 'a node' });
    await one('remove', { op: 'remove', kind: 'city', name: c.name }, { tag: 'a city' });
    await one('paint', { op: 'paint', side: 'red', lat: front[0], lon: front[1], radius: 2 });
    const spot = plainHex();
    await one('addNode', { op: 'addNode', name: 'Command node', lat: cells.centres[spot * 2], lon: cells.centres[spot * 2 + 1] });
    const a = plainHex(null, null), bHex = plainHex(hexAt(a), null, new Set([a, ...cells.neighbours[a]]));
    await one('railLine', { op: 'railLine', points: [r.id, hexAt(bHex)] });
    const seg = drawnLines().segments.find(s => !node(s.pairs[0][0])?.bend && !node(s.pairs[s.pairs.length - 1][1])?.bend);
    if (seg) await one('eraseLine', { op: 'eraseLine', a: seg.pairs[0][0], b: seg.pairs[seg.pairs.length - 1][1] });
    await one('snapNodes', { op: 'snapNodes' }, { mayBeEmpty: true });
    await one('resetUnits', { op: 'resetUnits' }, { mayBeEmpty: true });
    await one('placeUnits', { op: 'placeUnits', units: [[u.name, front[0], front[1]]] }, { mayBeEmpty: true });
    await one('line', { op: 'line', side: 'blue', south: front[0] - 2, north: front[0] + 2, west: front[1] - 2, east: front[1] + 2, units: [u.name] }, { mayBeEmpty: true });
    await one('fillFront', { op: 'fillFront' }, { mayBeEmpty: true });
}

// --- Saving and restoring --------------------------------------------------------------------------------------------------------------

async function savingTests() {
    const id = data.id, keyName = `dcm-editor-${id}`;
    await t('a page opens on the campaign, whatever the slot holds', async () => {
        const f = C.forces[0];
        select('force', f); setField('Name', 'Quicksaved');
        ok(localStorage.getItem(keyName) === null, 'a change writes nothing by itself');
        const before = editText();
        ok(quicksave(), 'Quicksave writes');
        const stored = JSON.parse(localStorage.getItem(keyName));
        ok(!!stored.savedAt, 'the slot says when');
        delete stored.savedAt;
        same(stored, JSON.parse(before), 'the slot is the edit');
        await reload(true);
        ok(editCount(edit()) === 0, 'a page opens with no changes');
        ok(/There is a quicksave: 1 change/.test($('msg').textContent), 'and says what the slot holds', $('msg').textContent);
        ok(!$('quickload').disabled, 'Quickload is ready');
        ok(quickload(), 'Quickload runs');
        await whenReady(id);
        same(JSON.parse(editText()), JSON.parse(before), 'the page comes back with the same edit');
        ok(/Loaded the quicksave: 1 changed/.test($('msg').textContent), 'and says so', $('msg').textContent);
        ok(!unsavedWork(), 'nothing is unsaved after it');
        localStorage.removeItem(keyName);
    });
    await t('Quicksave asks before writing over a slot this page never loaded', async () => {
        const f = C.forces[0];
        localStorage.setItem(keyName, JSON.stringify({ ...JSON.parse(blankEdit), forces: { changed: { [f._key]: { name: 'Older work' } }, added: [], removed: [] } }));
        await reload(true);
        select('force', C.forces[0]); setField('Name', 'Newer');
        let asked = '';
        window.confirm = text => { asked = text; return false; };
        ok(!quicksave() && /Replace the quicksave \(1 change\)/.test(asked), 'it asks, naming what is there', asked);
        ok(localStorage.getItem(keyName).includes('Older work'), 'no: the slot stays');
        window.confirm = () => true;
        ok(quicksave() && localStorage.getItem(keyName).includes('Newer'), 'yes: it is replaced');
        asked = '';
        window.confirm = text => { asked = text; return true; };
        setField('Name', 'Newer still');
        ok(quicksave() && !asked, 'its own slot it writes without asking', asked);
        localStorage.removeItem(keyName);
    });
    await t('work not saved anywhere asks before it goes', async () => {
        const f = C.forces[0];
        ok(!unsavedWork(), 'a fresh page has none');
        select('force', f); setField('Name', 'Unsaved');
        ok(unsavedWork(), 'a change is unsaved');
        let asked = 0;
        window.confirm = () => { asked++; return false; };
        ok(!leaveUnsaved() && asked === 1, 'leaving the campaign asks');
        ok(quicksave(), 'after a quicksave');
        ok(!unsavedWork(), 'nothing is unsaved');
        localStorage.removeItem(keyName);
    });
    await t('a slot that can\'t be read stays, and says so', async () => {
        localStorage.setItem(keyName, '{"not an edit');
        await reload(true);
        ok(editCount(edit()) === 0, 'the page opens all the same');
        const raw = localStorage.getItem(keyName);
        ok(!quickload() && /can't be read/.test($('msg').textContent), 'Quickload says why', $('msg').textContent);
        ok(localStorage.getItem(keyName) === raw, 'the slot is untouched');
        localStorage.removeItem(keyName);
    });
    await t('the agent quicksaves and quickloads', async () => {
        const f = C.forces[0];
        await bridge({ op: 'moveBase', name: C.bases[0].id, lat: C.bases[0].lat, lon: C.bases[0].lon });
        select('force', f); setField('Name', 'By link');
        const refused_ = await run({ op: 'reload' });
        ok(!refused_.ok && /Quicksave or export/.test(refused_.error), 'reload is refused with unsaved work', refused_);
        ok((await run({ op: 'quicksave' })).ok, 'quicksave runs');
        const loaded = await run({ op: 'quickload' });
        ok(loaded.ok, 'quickload runs', loaded);
        await whenReady(id);
        ok(f.name === undefined || editCount(edit()) >= 1, 'the edit is back');
        localStorage.removeItem(keyName);
    });
    await t('export and load', async () => {
        const f = C.forces[0];
        select('force', f); setField('Name', 'Exported');
        let saved = null;
        const realObject = URL.createObjectURL, realClick = HTMLAnchorElement.prototype.click;
        URL.createObjectURL = blob => { saved = blob; return 'blob:test'; };
        HTMLAnchorElement.prototype.click = function () { /* no download */ };
        try { exportEdit(); } finally { URL.createObjectURL = realObject; HTMLAnchorElement.prototype.click = realClick; }
        const text = await saved.text(), written = JSON.parse(text), want = edit();
        delete written.exported;
        same(written, want, 'the exported file is the edit');
        await reload();
        await $('importFile').onchange({ target: { files: [{ name: 'dcm_edit.json', text: async () => text }], value: '' } });
        await whenReady(id);
        same(edit(), want, 'loading the file restores it');
        ok($('msg').textContent === 'Loaded dcm_edit.json: 1 changed.', 'and the page says what came in', $('msg').textContent);
    });
    await t('discard all', async () => {
        const fresh = depots().map(d => d.cell);
        const c = firstFront('blue'), enemy = cells.neighbours[c].find(n => cells.owner[n] === 'red');
        strokeAt(hexAt(enemy), 'blue', 3);
        const painted = depots().map(d => d.cell);
        ready = false;
        $('reset').onclick();
        await whenReady(id);
        ok(editCount(edit()) === 0, 'discarding leaves no changes');
        same(depots().map(d => d.cell), fresh, `depots are worked out again (the paint changed them: ${JSON.stringify(fresh) !== JSON.stringify(painted)})`);
    });
    await t('refused files', () => {
        const before = editText(), good = JSON.parse(before);
        ok(applyEdit({ ...good, campaign: 'another', railLinks: [] }) === false, 'an edit of another campaign is refused');
        ok(editText() === before, 'an edit of another campaign changes nothing');
        ok(applyEdit({ ...good, version: 3, railLinks: [] }) === false, 'a newer version is refused');
        ok(editText() === before, 'a newer version changes nothing');
        ok(applyEdit({ ...good, version: 'x', railLinks: [] }) === false, 'a version that is no version is refused');
        ok(applyEdit(null) === false && applyEdit([]) === false && applyEdit('text') === false, 'what is no edit at all is refused');
        ok(editText() === before, 'and changes nothing');
        ok(applyEdit(good) === true, 'a good edit answers true');
    });
    await t('older autosaves of format 2 still load', () => {
        const n = war().rail.nodes.find(x => !x.bend), blank = JSON.parse(blankEdit);
        const old = { format: 'dcm-campaign-edit', version: 2, campaign: id, bases: blank.bases, forces: blank.forces, divisions: blank.divisions, corps: blank.corps, railLinks: null, startCells: {},
            railNodes: { changed: { [n.id]: { tags: ['city', 'hub'] } }, added: [{ id: 'old_junction', name: 'Old junction', lat: 10, lon: 10, kind: 'junction' }, { id: 'old_hub', name: 'Old hub', lat: 11, lon: 11, tags: ['city', 'hub'] }], removed: [] } };
        applyEdit(JSON.parse(JSON.stringify(old)));
        refresh();
        ok(node('old_junction')?.tags?.join() === 'city', 'an old "kind" becomes tags', node('old_junction'));
        ok(!node('old_hub')?.tags?.includes('hub'), 'an old hub tag on a new node is dropped', node('old_hub'));
        ok(!tagsOf(n).includes('hub'), 'an old hub tag on an existing node is dropped', tagsOf(n));
        ok(Array.isArray(edit().depots) && edit().fleets && edit().cities, 'and the edit comes back in today\'s shape');
    });
    await t('a pinned note stays', async () => {
        window.prompt = () => 'A test note';
        document.getElementById('noteButton').click();
        const at = hexAt(firstFront('blue'));
        clickMap(...at);
        ok(notes.some(n => n.text === 'A test note'), 'the note is pinned');
        setMode('note');
        ok(editCount(edit()) === 0, 'a note is no change to the campaign');
        await reload();
        ok(notes.some(n => n.text === 'A test note'), 'the note survives a reload');
        OPS.clearNotes({});
    });
}

// --- Behaviour -------------------------------------------------------------------------------------------------------------------------

async function refusals() {
    const seaAt = seaPoint(), naval = C.bases.find(b => b.kind !== 'AirBase');
    await t('what can not be done is refused', () => {
        const squadron = uniqueName(C.forces, f => f.type === 'Air'), ship = uniqueName(C.forces, f => f.type !== 'Air' && !f.at), land = hexAt(plainHex());
        const steps = undoStack.length;
        if (squadron && seaAt) { dragRow(rowOf('forces', squadron.name), ...seaAt); ok(undoStack.length === steps && !/^$/.test($('msg').textContent), 'a squadron can\'t go to sea'); }
        dragRow(rowOf('forces', ship.name), ...land);
        ok(undoStack.length === steps, 'a ship can\'t stand on land');
        const enemyPort = C.bases.find(b => b.side !== ship.side && b.kind !== 'AirBase' && !C.bases.some(o => o !== b && kmBetween(placeOf(o), placeOf(b)) < 25));
        if (enemyPort) { dragRow(rowOf('forces', ship.name), enemyPort.lat, enemyPort.lon, 8); ok(undoStack.length === steps, 'a ship can\'t dock at the enemy\'s port'); }
        const unit = uniqueName(placed());
        if (seaAt) { dragRow(rowOf('land', unit.name), ...seaAt); ok(undoStack.length === steps, 'a land unit can\'t stand at sea'); }
    });
    await t('one node per hex is enforced', async () => {
        const taken = war().rail.nodes.find(n => !n.bend && links().some(l => l.includes(n.id))), c = nodeCell(taken), place = nodePlace(taken);
        let threw = false;
        try { addStation('Second node', place[0], place[1]); } catch { threw = true; }
        ok(threw, 'a new node refused on a taken hex');
        const other = war().rail.nodes.find(n => !n.bend && n !== taken), steps = undoStack.length;
        dragRow(rowOf('rail', other.name), ...hexAt(c));
        ok(undoStack.length === steps, 'a node can\'t be dragged onto another');
        setTab('rail'); press('Draw line');
        const before = war().rail.nodes.length;
        OPS.view({ lat: place[0], lon: place[1], zoom: 8 });
        // (Anywhere in the hex: as far from the marker as the hex goes.)
        let far = null, farKm = 0;
        for (let k = cells.starts[c + 1]; k < cells.starts[c + 2]; k++) {
            const p = cells.pixels[k], y = (p - p % cells.w) / cells.w, x = p % cells.w, f = ppd / cells.pixelsPerDegree;
            const sx = (x + 0.5) * f * view.s + view.x, sy = (y + 0.5) * f * view.s + view.y, away = Math.hypot(...[sx, sy].map((v, i) => v - toScreen(...place)[i]));
            if (away > farKm) { farKm = away; far = [sx, sy]; }
        }
        const r = canvas.getBoundingClientRect();
        fire(canvas, 'pointerdown', r.left + far[0], r.top + far[1]);
        fire(canvas, 'pointerup', r.left + far[0], r.top + far[1]);
        ok(war().rail.nodes.length === before, `a click anywhere in the hex uses its node (${farKm.toFixed(0)} pixels off)`);
        ok(lineFrom === taken, 'and draws from it');
        key('Escape');
        const doublesBefore = OPS.doubles().length, plain = plainHex(place);
        await bridge({ op: 'railLine', points: [node(taken.id).id, hexAt(c), hexAt(plain)] });
        ok(OPS.doubles().length === doublesBefore, 'the agent\'s railLine uses the node on a hex too', OPS.doubles().slice(0, 3));
    });
}

async function drawing() {
    await t('clicking while drawing', () => {
        const made = drawTestLine();
        if (!made) return skip('clicking while drawing', 'no two free cities');
        ok(undoStack.length === 3, 'three clicks are three undo steps', `${undoStack.length} steps`);
        const a = war().rail.nodes.find(n => n.name === made.a.name), b = war().rail.nodes.find(n => n.name === made.b.name), mid = war().rail.nodes.find(n => n.bend && nodeCell(n) === made.middle);
        ok(a && !a.bend, 'a key city makes a named station');
        ok(b && !b.bend, 'so does the next');
        ok(mid && mid.name === 'Waypoint', 'plain land makes a waypoint');
        if (!a || !b || !mid) return;
        ok(kmBetween(nodePlace(a), placeOf(made.a)) < ON_LINE_KM, 'the station stands at the city');
        same(nodePlace(mid), hexAt(made.middle), 'the waypoint stands on its hex\'s centre');
        ok(links().some(l => l.includes(a.id) && l.includes(mid.id)) && links().some(l => l.includes(mid.id) && l.includes(b.id)), 'the clicks are joined');
        ok(tagsOf(a).includes('station') && tagsOf(b).includes('station'), 'both are stations now');
        const line = lineFacts().find(l => l.pairs.flat().includes(a.id));
        ok(line, 'it is drawn');
        for (const [name, place] of [[made.a.name, nodePlace(a)], [made.b.name, nodePlace(b)]]) {
            ok(kmToLine(place, line.points) <= ON_LINE_KM, `the new line passes through ${name}`, `${kmToLine(place, line.points).toFixed(2)} km`);
            const m = approach(place, line.points);
            ok(m.worstTurn < HOOK_TURN && m.back <= BACKTRACK_KM, `the new line has no hook at ${name}`, m);
        }
        setTab('rail');
        ok(rowsIn().some(r => r.querySelector('.n').textContent === made.a.name && r.querySelector('.dot').classList.contains('rail')), 'it goes gold in the list');
    });
    await t('a track through a city\'s hex', () => {
        const byCoords = new Map();
        for (let i = 0; i < cells.n; i++) byCoords.set(`${cells.q[i]},${cells.r[i]}`, i);
        const city = keyCitiesFree().find(k => {
            const c = cellAt(k.lat, k.lon), q = cells.q[c], r = cells.r[c];
            if (railHexes().has(c)) return false;
            const row = [-2, -1, 1, 2].map(k => byCoords.get(`${q + k},${r}`));
            return byCoords.get(`${q},${r}`) === c && row.every(x => x !== undefined) && !war().rail.nodes.some(n => row.includes(nodeCell(n)));
        });
        if (!city) return skip('a track through a city\'s hex', 'no free city with room');
        const c = cellAt(city.lat, city.lon), q = cells.q[c], r = cells.r[c], A = hexAt(byCoords.get(`${q - 2},${r}`)), B = hexAt(byCoords.get(`${q + 2},${r}`));
        ok(unlinkedPlaces().find(p => p.name === city.name)?.tags.includes('station') === false, 'before: no station');
        setTab('rail'); press('Draw line');
        clickMap(...A); clickMap(...B); key('Escape');
        ok(railHexes().has(c), 'the track runs through its hex');
        ok(unlinkedPlaces().find(p => p.name === city.name)?.tags.includes('station'), 'the city is a station by itself');
        setTab('rail');
        const row = rowsIn().find(x => x.querySelector('.n').textContent === city.name);
        ok(row?.querySelector('.dot').classList.contains('rail'), 'gold in the list');
        onlyLayers('showRail', 'showCities');
        OPS.view({ lat: city.lat, lon: city.lon, zoom: 2 });
        ok(isColour(pixelAt(city.lat, city.lon), GOLD), 'gold on the map', pixelAt(city.lat, city.lon));
        const line = lineFacts().find(l => l.set.has(c));
        ok(kmToLine(placeOf(city), line.points) <= ON_LINE_KM, 'the line passes through the city', `${kmToLine(placeOf(city), line.points).toFixed(2)} km`);
        const m = approach(placeOf(city), line.points);
        ok(m.worstTurn < HOOK_TURN && m.back <= BACKTRACK_KM, 'no hook at it', m);
    });
    await t('lines can be erased', () => {
        const seg = drawnLines().segments.find(s => s.pairs.length > 1) || drawnLines().segments[0], ends = seg.pairs.flat(), before = links().length;
        const bends = [...new Set(ends)].filter(id => node(id)?.bend && links().filter(l => l.includes(id)).every(l => seg.pairs.some(p => p.includes(l[0]) && p.includes(l[1]))));
        const mid = seg.points[seg.points.length >> 1];
        setTab('rail'); press('Erase line'); clickMap(...mid, 2); key('Escape');
        ok(links().length === before - seg.pairs.length, 'its links go', `${before} to ${links().length}, ${seg.pairs.length} in the line`);
        ok(bends.every(id => !node(id)), 'and the waypoints on it');
        undo();
        ok(links().length === before && bends.every(id => node(id)), 'undo brings it back');
    });
}

const linePictures = () => { chains.clear(); railLines = null; return JSON.stringify(drawnLines().lines.map(l => l.points)); };

async function railStaysPut() {
    await t('painting never moves a railway', async () => {
        const before = linePictures(), linksBefore = JSON.stringify(links()), h = firstFront('blue');
        // (Over the rail itself: each side takes the other's land along a track.)
        const tracked = [...railHexes()].filter(c => cells.owner[c]);
        await bridge({ op: 'paint', side: 'red', cells: tracked.filter(c => cells.owner[c] === 'blue').slice(0, 300).map(c => cells.ids[c]) });
        ok(linePictures() === before, 'a paint over the tracks moves no line');
        await bridge({ op: 'paint', side: 'blue', cells: tracked.filter(c => cells.owner[c] === 'red').slice(0, 300).map(c => cells.ids[c]) });
        ok(linePictures() === before, 'nor does painting the other way');
        strokeAt(hexAt(h), 'red', 8);
        ok(linePictures() === before, 'nor a stroke of the brush');
        ok(JSON.stringify(links()) === linksBefore, 'the links stay');
    });
}

// What stays worth guarding whatever the land does: cities, ports and airfields. (Depots move with the front.)
const fixedPlaces = side => new Set([...cityList, ...C.bases].map(p => cellAt(p.lat, p.lon)).filter(c => c >= 0 && cells.owner[c] === side));

// A stretch of a side's front with room to work: everything near cleared off, so what moves is the test's.
function frontSite(side) {
    const other = C.sides.find(s => s.id !== side).id, depth = behindFront(side), guarded = new Set(garrisonPlaces(side).map(p => p.c));
    const own = c => cells.owner[c] === side;
    for (let h = 0; h < cells.n; h++) {
        if (depth[h] !== 0 || cells.neighbours[h].length < 5) continue;
        if (guarded.has(h)) continue;
        const enemies = cells.neighbours[h].filter(n => cells.owner[n] === other);
        if (!enemies.length) continue;
        const reach = hopsFrom([h], own, 10), deep = [];
        for (let i = 0; i < cells.n; i++) if (reach[i] >= 3 && depth[i] >= 3 && !guarded.has(i)) deep.push(i);
        const guards = []; for (const c of fixedPlaces(side)) if (reach[c] >= 2 && depth[c] >= 2) guards.push(c);
        if (deep.length < 8 || !guards.length) continue;
        const stroke_ = hopsFrom(enemies, c => cells.owner[c] === other, 4), chosen = [];
        for (let i = 0; i < cells.n; i++) if (stroke_[i] >= 0) chosen.push(i);
        if (chosen.length < 12) continue;
        // (The front must really leave h: its enemy neighbours all taken.)
        const picked = new Set(chosen);
        if (!cells.neighbours[h].filter(n => cells.owner[n] === other).every(n => picked.has(n))) continue;
        return { h, deep, guards, chosen, other };
    }
    return null;
}

function clearAround(place, km) {
    for (const d of [...placed()]) if (kmBetween(d.at, place) < km) remove('divisions', d);
}

const put = (d, c) => dropDivision(d, ...hexAt(c));

async function followTests() {
    for (const how of ['the brush', 'the agent\'s paint command']) {
        await t(`units follow the front (${how})`, async () => {
            const side = 'blue', site = frontSite(side);
            if (!site) return skip('units follow the front', 'no site');
            const { h, deep, guards, chosen } = site;
            clearAround(hexAt(h), 400);
            const spare = placed().filter(d => d.side === side), onFront = spare[0], behind = spare[1], guard = spare[2];
            put(onFront, h); put(behind, deep[0]); put(guard, guards[0]);
            ok(isFront(unitCell(onFront), side), 'set up: a unit on the front');
            const frontBefore = unitsOnFront(), steps = undoStack.length, wrongBefore = new Set(placed().filter(onEnemyLand)), atBefore = [onFront.at, behind.at, guard.at].map(a => a.join());
            if (how === 'the brush') {
                setTab('front');
                brush.side = side; brush.size = 1;
                // (Dab each hex of the stroke, as dragging the brush would.)
                const r = canvas.getBoundingClientRect();
                OPS.view({ lat: hexAt(chosen[0])[0], lon: hexAt(chosen[0])[1], zoom: 0.8 });
                const first = toScreen(...hexAt(chosen[0]));
                fire(canvas, 'pointerdown', r.left + first[0], r.top + first[1]);
                for (const c of chosen) { const [x, y] = toScreen(...hexAt(c)); fire(canvas, 'pointermove', r.left + x, r.top + y); }
                fire(canvas, 'pointerup', r.left + first[0], r.top + first[1]);
            } else await bridge({ op: 'paint', side, cells: chosen.map(c => cells.ids[c]) });
            ok(frontBefore.has(onFront) && !isFront(h, side), 'set up: the front has left that hex');
            ok(onFront.at.join() !== atBefore[0], 'the unit on the front moved');
            ok(isFront(unitCell(onFront), side), 'and stands on the front again', onFront.at);
            ok(behind.at.join() !== atBefore[1], 'the unit behind came up');
            ok(isFront(unitCell(behind), side), 'and stands on the front', behind.at);
            ok(guard.at.join() === atBefore[2], 'the garrison stayed');
            ok(!placed().some(d => onEnemyLand(d) && !wrongBefore.has(d)), 'no unit stands on the enemy\'s land');
            ok([onFront, behind].every(d => kmBetween(d.at, hexAt(unitCell(d))) < 0.01), 'on hex centres');
            ok(undoStack.length === steps + 1, 'one undo step', `${undoStack.length - steps}`);
            undo();
            ok([onFront.at, behind.at, guard.at].every((a, i) => a.join() === atBefore[i]), 'undo puts the units back');
            ok(cells.owner[chosen[0]] === site.other, 'and the land');
        });
    }
    await t('a unit on lost ground falls back', async () => {
        const side = 'blue', site = frontSite(side);
        if (!site) return skip('a unit on lost ground falls back', 'no site');
        const { h, other } = site;
        clearAround(hexAt(h), 200);
        const u = placed().find(d => d.side === side);
        put(u, h);
        const lost = hopsFrom([h], c => cells.owner[c] === side, 2), chosen = [];
        for (let i = 0; i < cells.n; i++) if (lost[i] >= 0) chosen.push(i);
        await bridge({ op: 'paint', side: other, cells: chosen.map(c => cells.ids[c]) });
        ok(cells.owner[unitCell(u)] === side, 'it is on its own land again');
        ok(isFront(unitCell(u), side), 'on the new front');
    });
    await t('a garrison on the front stays', async () => {
        // (A city a little behind the line; the enemy pushed up to it; a unit garrisons it; the enemy pushed back, and the front moves on from the city.)
        const side = 'blue', other = 'red', depth = behindFront(side), own = c => cells.owner[c] === side;
        let g = -1;
        for (const c of fixedPlaces(side)) if (depth[c] >= 1 && depth[c] <= 6 && (g < 0 || depth[c] < depth[g])) g = c;
        if (g < 0) return skip('a garrison on the front stays', 'no city near this front');
        clearAround(hexAt(g), 300);
        const near = hopsFrom([g], own, depth[g] + 3), lost = [];
        for (let i = 0; i < cells.n; i++) if (near[i] >= 0 && depth[i] >= 0 && depth[i] < depth[g]) lost.push(i);
        await bridge({ op: 'paint', side: other, cells: lost.map(c => cells.ids[c]) });
        ok(isFront(g, side), 'set up: the city is on the front');
        const u = placed().find(d => d.side === side);
        put(u, g);
        const at = u.at.join();
        await bridge({ op: 'paint', side, cells: lost.filter(c => cells.owner[c] === other).map(c => cells.ids[c]) });
        ok(!isFront(g, side), 'set up: the front has moved on');
        ok(u.at.join() === at, 'a unit garrisoning a city stays when the front moves on from it', u.at);
    });
    await t('supply follows the land', async () => {
        const before = JSON.stringify(depots().map(d => d.cell)), h = firstFront('blue');
        await bridge({ op: 'paint', side: 'red', lat: cells.centres[h * 2], lon: cells.centres[h * 2 + 1], radius: 25 });
        ok(JSON.stringify(depots().map(d => d.cell)) !== before, 'depots are worked out again as the land changes');
        undo();
        ok(JSON.stringify(depots().map(d => d.cell)) === before, 'and back with undo');
    });
}

function decisionTests() {
    return t('no auto-deploy button', () => {
        setTab('land');
        const buttons = [...$('tools').querySelectorAll('button')].map(b => b.textContent);
        ok(!buttons.some(b => /deploy/i.test(b)), 'the Land tab has no auto-deploy button', buttons);
    });
}

async function holdTheGap() {
    await t('Bonn is kept', () => {
        ok(cityList.some(k => k.name === 'Bonn'), 'Bonn is a city of the campaign');
        ok(war().rail.nodes.some(n => n.name === 'Bonn'), 'Bonn is a node');
    });
    await t('Yugoslavia stays neutral', async () => {
        const named = cells.countries.includes('Yugoslavia') ? Array.from({ length: cells.n }, (_, i) => i).filter(i => cells.countries[cells.country[i]] === 'Yugoslavia' && cells.owner[i]) : [];
        ok(!named.length, 'no land of Yugoslavia belongs to a side', `${named.length} hexes`);
        const belgrade = [44.8, 20.46], split = [43.5, 16.45];
        ok(cellAt(...belgrade) < 0 && cellAt(...split) < 0, 'Yugoslavia is not in the war');
        const owners = cells.owner.join();
        const n = await bridge({ op: 'paint', side: 'red', lat: belgrade[0], lon: belgrade[1], radius: 3 });
        ok(n === 0 && cells.owner.join() === owners, 'painting over it changes nothing');
        const steps = undoStack.length, unit = uniqueName(placed());
        dragRow(rowOf('land', unit.name), ...belgrade);
        ok(undoStack.length === steps, 'no unit can stand there');
        setTab('rail'); press('Draw line');
        const count = war().rail.nodes.length;
        clickMap(...belgrade, 8);
        ok(war().rail.nodes.length === count, 'no track can run there');
        key('Escape');
    });
}

// The units as they were last laid out, in the fixture.
async function organised() {
    await t('units man the front and garrison', () => {
        for (const side of C.sides.map(s => s.id)) {
            const mine = placed().filter(d => d.side === side), hexesOf = new Set(mine.map(unitCell));
            ok(mine.filter(d => isFront(unitCell(d), side)).length > 0, `${side} units stand on the front`);
            const of = cs => cs.filter(c => c >= 0 && cells.owner[c] === side);
            const ports = of(C.bases.filter(b => b.kind !== 'AirBase').map(b => cellAt(b.lat, b.lon))), air = of(C.bases.filter(b => b.kind === 'AirBase').map(b => cellAt(b.lat, b.lon)));
            const towns = of(cityList.map(k => cellAt(k.lat, k.lon))), store = depots().filter(d => d.side === side).map(d => d.cell);
            for (const [name, list_] of [['ports', ports], ['airbases', air], ['cities', towns], ['depots', store]]) {
                if (!list_.length) continue;
                ok(list_.some(c => hexesOf.has(c)), `${side} units garrison ${name}`, `none on ${list_.length}`);
            }
        }
    });
    await t('units stand with their formations', () => {
        const scattered = [];
        for (const corps of war().corps || []) {
            const mine = placed().filter(d => d.corps === corps.id);
            if (mine.length < 2) continue;
            const lats = mine.map(d => d.at[0]).sort((a, b) => a - b), lons = mine.map(d => continuous(d.at[1])).sort((a, b) => a - b), middle = [lats[lats.length >> 1], lons[lons.length >> 1]];
            const km = mine.map(d => kmBetween(d.at, middle)).sort((a, b) => a - b)[mine.length >> 1];
            if (km > CORPS_KM) scattered.push(`${corps.name}: ${Math.round(km)} km`);
        }
        ok(!scattered.length, `a corps stands together, half within ${CORPS_KM} km`, `${scattered.length}: ${scattered.slice(0, 12).join('; ')}`);
    });
}

// --- The date line ---------------------------------------------------------------------------------------------------------------------

async function dateLine() {
    await t('the map runs across the date line', () => {
        ok(C.bounds.lonMax > 180, 'this campaign has longitudes above 180', C.bounds);
        for (const lon of [170, 179.9, 180.1, 190, 200]) {
            const [x, y] = toMap(30, lon);
            ok(x > 0 && x < coast.width && y > 0, `longitude ${lon} is on the picture`);
            ok(Math.abs(toMap(30, lon - 360)[0] - x) < 1e-6, `${lon} and ${lon - 360} are one place`);
            view.s = 1; view.x = 0; view.y = 0;
            const g = toGeo(...toScreen(30, lon));
            ok(Math.abs(g.lon - lon) < 1e-6 && Math.abs(g.lat - 30) < 1e-6, `screen and map agree at ${lon}`, g);
        }
        ok(Math.abs(nm(0, 179.5, 0, 180.5) - 60) < 1 && Math.abs(nm(0, 179.5, 0, -179.5) - 60) < 1, 'distances run across it');
    });
    await t('hexes and sectors beyond it', () => {
        const outside = [];
        for (let i = 0; i < cells.n; i++) { const lon = continuous(cells.centres[i * 2 + 1]); if (lon < C.bounds.lonMin || lon > C.bounds.lonMax) outside.push(cells.ids[i]); }
        ok(!outside.length, 'every hex is on the map', outside.slice(0, 5));
        const hawaii = C.bases.find(b => b.lon > 180 && cellAt(b.lat, b.lon) >= 0);
        ok(hawaii, 'a base beyond the date line stands on a hex');
        ok(sectorAt(26.7, 187.5) !== null && sectorAt(26.7, 187.5) === sectorAt(26.7, -172.5), 'sea sectors read the same either way');
        const torn = hexes().filter(c => { const xs = c.filter((_, i) => i % 2 === 0); return Math.max(...xs) - Math.min(...xs) > 40; });
        ok(!torn.length, 'no hex is torn across the map', `${torn.length}`);
    });
    await t('a base moved over the date line', async () => {
        const b = C.bases.find(x => x.lon > 170 && x.lon < 180) || C.bases.find(x => x.lon > 180), id = b.id, to = b.lon > 180 ? 178.5 : 183.5;
        dragRow(rowOf('bases', b.name), b.lat + 0.1, to, 2);
        const e = edit();
        ok(Math.abs(e.bases.changed[id]?.lon - to) < 0.02, 'it records where it was dropped', e.bases.changed[id]);
        const x = toMap(b.lat, b.lon)[0], text = JSON.stringify(e);
        await reload();
        applyEdit(JSON.parse(text)); refresh();
        ok(Math.abs(toMap(b.lat, C.bases.find(k => k.id === id).lon)[0] - x) < 1, 'it stands there after a reload');
    });
    await t('a force sent beyond the date line', async () => {
        const f = uniqueName(atSea()) || uniqueName(C.forces, x => x.type !== 'Air'), key_ = f._key;
        dragRow(rowOf('forces', f.name), 26.7, 187.5, 2);
        const e = edit();
        ok(Math.abs(e.forces.changed[key_]?.at?.[1] - 187.5) < 0.02, 'it records where it was dropped', e.forces.changed[key_]);
        ok(fleetOf(C.forces.find(x => x._key === key_)) !== undefined, 'its fleet can be worked out');
    });
}

// --- Bugs that were there, each once ---------------------------------------------------------------------------------------------------

async function foundBugs() {
    await t('a drag away from a waypoint moves no railway', () => {
        const n = war().rail.nodes.find(x => x.bend);
        if (!n) return skip('a waypoint', 'none in this campaign');
        setTab('forces');
        const at = JSON.stringify([n.lat, n.lon]), [x, y] = look(...nodePlace(n), 4);
        onlyLayers('showRail');
        fire(canvas, 'pointerdown', x, y); fire(canvas, 'pointermove', x + 60, y + 40); fire(canvas, 'pointerup', x + 60, y + 40);
        ok(JSON.stringify([n.lat, n.lon]) === at, 'the waypoint stayed', [n.lat, n.lon]);
    });
    await t('a stroke ends when the button is up, whatever became of the pointerup', () => {
        setTab('front'); brush.side = 'blue'; brush.size = 3;
        const c = firstFront('blue'), enemy = cells.neighbours[c].find(n => cells.owner[n] === 'red'), [x, y] = look(...hexAt(enemy), 2);
        fire(canvas, 'pointerdown', x, y);
        ok(!!stroke, 'set up: a stroke is open');
        canvas.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: x + 30, clientY: y, buttons: 0, pointerId: 1 }));
        ok(!stroke, 'it is over');
        const steps = undoStack.length;
        canvas.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: x + 90, clientY: y, buttons: 0, pointerId: 1 }));
        ok(undoStack.length === steps, 'moving on paints nothing');
    });
    await t('Esc takes a stroke back', () => {
        setTab('front'); brush.side = 'blue'; brush.size = 3;
        const c = firstFront('blue'), enemy = cells.neighbours[c].find(n => cells.owner[n] === 'red'), [x, y] = look(...hexAt(enemy), 2);
        fire(canvas, 'pointerdown', x, y);
        ok(cells.owner[enemy] === 'blue', 'set up: the hex was painted');
        window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
        ok(!stroke && cells.owner[enemy] === 'red', 'the hex is back');
        ok(editText() === baseline.text, 'no change is left');
    });
    await t('a fast stroke skips no hex', () => {
        setTab('front'); brush.side = 'blue'; brush.size = 1;
        const from = hexAt(firstFront('red')), f = cells.pixelsPerDegree / ppd, pictureAt = g => { const [x, y] = toMap(...g); return [x * f, y * f]; };
        const far = cells.owner.findIndex((o, i) => o === 'red' && kmBetween(hexAt(i), from) > 100 && kmBetween(hexAt(i), from) < 300);
        if (far < 0) return skip('a fast stroke', 'no red land 100 to 300 km along');
        const to = hexAt(far);
        const [ax, ay] = look(...from, 2), r = canvas.getBoundingClientRect(), [bx, by] = toScreen(...to);
        fire(canvas, 'pointerdown', ax, ay);
        fire(canvas, 'pointermove', r.left + bx, r.top + by);
        fire(canvas, 'pointerup', r.left + bx, r.top + by);
        const [x0, y0] = pictureAt(from), [x1, y1] = pictureAt(to), reach = brush.size * 4 * 0.9, missed = [];
        for (let i = 0; i < cells.n; i++) {
            if (cells.base[i] !== 'red' || cells.owner[i] === 'blue') continue;
            const k = Math.max(0, Math.min(1, ((cells.cx[i] - x0) * (x1 - x0) + (cells.cy[i] - y0) * (y1 - y0)) / ((x1 - x0) ** 2 + (y1 - y0) ** 2)));
            if (Math.hypot(x0 + k * (x1 - x0) - cells.cx[i], y0 + k * (y1 - y0) - cells.cy[i]) <= reach) missed.push(cells.ids[i]);
        }
        ok(!missed.length, 'every hex along it is painted', missed.slice(0, 8));
    });
    await t('a base another list names can\'t be deleted', async () => {
        const held = C.bases.find(b => usedBy(b.id, b).length);
        if (!held) return skip('a base in use', 'none in this campaign');
        const before = C.bases.length;
        remove('bases', held);
        ok(C.bases.length === before, 'it stays');
        ok(/still named by/.test($('msg').textContent), 'and the page says what names it', $('msg').textContent);
        const r = await run({ op: 'remove', kind: 'base', name: held.id });
        ok(!r.ok && C.bases.length === before, 'the agent is refused too', r);
    });
    await t('a force a patrol names keeps its name', () => {
        const p = (C.patrols || [])[0], f = p && C.forces.find(x => x.name === p.force);
        if (!f) return skip('a patrolling force', 'none in this campaign');
        select('force', f);
        const was = f.name;
        setField('Name', 'Renamed away');
        ok(f.name === was, 'the name stands', f.name);
        ok(/still named by/.test($('msg').textContent), 'and the page says why', $('msg').textContent);
    });
    await t('what the game refuses, the page refuses', async () => {
        const air = C.bases.find(b => b.kind === 'AirBase'), ship = C.forces.find(f => f.type === 'Surface' && !f.at && C.bases.find(b => b.id === f.base)?.side === air.side);
        dropForce(ship, air.lat, air.lon, air);
        ok(ship.base !== air.id, 'a ship can\'t base on an airfield', ship.base);
        const held = C.bases.find(b => b.kind !== 'AirBase' && C.forces.some(f => f.base === b.id));
        select('base', held);
        const side = held.side, other = C.sides.find(s => s.id !== side).id;
        setField('Side', other);
        ok(held.side === side, 'a base with forces keeps its side', held.side);
        const depot = C.bases.find(b => b.depot && (b.convoys || b.production));
        if (depot) { select('base', depot); $('inspector').querySelectorAll('.grid input[type=checkbox]')[0].click(); ok(depot.depot === true, 'a working depot stays one'); }
        const before = [C.bases[0].lat, C.bases[0].lon];
        moveBase(C.bases[0], C.bounds.latMin - 5, C.bounds.lonMin);
        same([C.bases[0].lat, C.bases[0].lon], before, 'nothing moves off the map');
        select('base', held);
        setField('Name', 'Base [One]');
        ok(!held.name.includes('['), 'a base\'s name the game can\'t read is refused', held.name);
        const u = placed()[0];
        select('division', u);
        setField('Strength', 250);
        ok(!(u.strength > 100), 'strength stays at most 100', u.strength);
    });
    await t('a port and its airfield change side together', () => {
        const port = C.bases.find(b => b.kind !== 'AirBase' && C.bases.some(x => x.port === b.id) && !sideHeld(b));
        if (!port) return skip('a free pair', 'every port is held by something');
        const field_ = C.bases.find(x => x.port === port.id), was = port.side, other = C.sides.find(s => s.id !== was).id;
        select('base', field_);
        setField('Side', other);
        ok(port.side === other && field_.side === other, 'both move', [port.side, field_.side]);
        ok(C.sides.find(s => s.id === other).nations.includes(port.nation), 'and the nation follows', port.nation);
        undo();
        ok(port.side === was && field_.side === was, 'one undo takes both back');
    });
    await t('a landing force stays at sea, its escort need not', () => {
        const i = (C.invasions || []).find(x => x.escort);
        if (!i) return skip('an invasion', 'none in this campaign');
        const landing = C.forces.find(f => f.name === i.landing), escort = C.forces.find(f => f.name === i.escort);
        const port = C.bases.find(b => b.side === landing.side && b.kind !== 'AirBase');
        dropForce(landing, port.lat, port.lon, port);
        ok(!!landing.at, 'a drop on a port is refused');
        if (escort?.at) {
            select('force', escort);
            press('Put in port');
            ok(!escort.at, 'an escort can go into port', escort.at);
        }
    });
    await t('two ships of a class can\'t share a name', () => {
        const f = C.forces.find(x => x.type === 'Surface' && x.units.some(u => parseUnit(u).count > 1 && !parseUnit(u).names));
        if (!f) return skip('an unnamed class', 'none in this campaign');
        select('force', f);
        const row = f.units.findIndex(u => parseUnit(u).count > 1 && !parseUnit(u).names), was = f.units[row], box = $('inspector').querySelectorAll('input[placeholder="Names, split by ;"]')[row];
        if (!box) return skip('a names box', 'the row has none');
        box.value = 'Twin; Twin';
        box.dispatchEvent(new Event('change'));
        ok(f.units[row] === was, 'the names are refused', f.units[row]);
    });
    await t('a land unit can\'t take another\'s name', () => {
        const [a, b] = placed();
        select('division', a);
        setField('Name', b.name);
        ok(a.name !== b.name, 'it keeps its own');
    });
    await t('a station goes with the waypoints that led only to it', () => {
        const n = war().rail.nodes.find(x => !x.bend && links().some(l => l.includes(x.id) && node(l[0] === x.id ? l[1] : l[0])?.bend) && !whyNotRemoved('railNodes', x));
        if (!n) return skip('a station on waypoints', 'none in this campaign');
        const nodesBefore = JSON.stringify(war().rail.nodes.map(x => x.id)), linksBefore = JSON.stringify(links());
        remove('railNodes', n);
        const stray = war().rail.nodes.filter(x => x.bend && links().filter(l => l.includes(x.id)).length === 1 && JSON.parse(linksBefore).filter(l => l.includes(x.id)).length === 2);
        ok(!stray.length, 'no waypoint of it is left dangling', stray.map(x => x.id));
        undo();
        ok(JSON.stringify(war().rail.nodes.map(x => x.id)) === nodesBefore && JSON.stringify(links()) === linksBefore, 'undo brings all of it back');
    });
    await t('a node named as a city on another hex makes no second city', () => {
        const n = war().rail.nodes.find(x => !x.bend && cityList.some(k => k.name === x.name) && !cityList.some(k => cellAt(k.lat, k.lon) === nodeCell(x)));
        if (!n) return skip('such a node', 'none in this campaign');
        const count = () => cityList.filter(k => k.name === n.name).length, was = count();
        select('rail', n);
        if (!n.tags?.includes('city')) setField('City', true);
        setField('City', false);
        setField('City', true);
        ok(count() === was, 'the city stands once', count());
    });
    await t('a waypoint between a crossing\'s ends joins nothing', () => {
        const c = (war().rail.crossings || [])[0], here = plainHex(hexAt(nodeCell(node(c?.a) || war().rail.nodes[0])));
        if (!c || here === undefined) return skip('a crossing', 'none in this campaign');
        const bend = { id: 'test_bend', name: 'Waypoint', lat: hexAt(here)[0], lon: hexAt(here)[1], tags: [], bend: true, country: node(c.a).country, _new: true };
        add('railNodes', bend);
        links().push([c.a, bend.id], [bend.id, c.b]);
        remove('railNodes', bend);
        ok(!links().some(l => l.includes(c.a) && l.includes(c.b)), 'no link stands beside the crossing');
    });
    await t('a depot of a fleet\'s list is a depot', () => {
        const f = (C.fleets || [])[0];
        if (!f) return skip('a fleet', 'none in this campaign');
        select('fleet', f);
        const box = [...$('inspector').querySelectorAll('select')][1];
        const wrong = [...box.options].filter(o => o.value && !C.bases.find(b => b.id === o.value)?.depot).map(o => o.textContent);
        ok(!wrong.length, 'only depots are offered', wrong.slice(0, 5));
    });
    await t('a node deleted and made again stands once after a reload', async () => {
        const id = data.id, keyName = `dcm-editor-${id}`, n = war().rail.nodes.find(x => !x.bend && keyCities().some(k => k.name === x.name && cellAt(k.lat, k.lon) >= 0 && nodeCell(x) === cellAt(k.lat, k.lon)));
        if (!n) return skip('a city node', 'none in this campaign');
        const name = n.name, k = keyCities().find(c => c.name === name);
        remove('railNodes', n);
        addStation(name, k.lat, k.lon, ['city']);
        ok(quicksave(), 'it saves');
        await reload(true);
        quickload();
        await whenReady(id);
        ok(war().rail.nodes.filter(x => x.name === name).length === 1, 'one node of that name', war().rail.nodes.filter(x => x.name === name).map(x => x.id));
        localStorage.removeItem(keyName);
    });
    await t('a dragged fleet writes no place', () => {
        const f = (C.fleets || [])[0];
        if (!f) return skip('a fleet', 'none in this campaign');
        setTab('fleets');
        const row = rowsIn().find(r => r.textContent.includes(f.name)), at = hexAt(firstFront('blue'));
        dragRow(row, ...at, 2);
        ok(f.lat === undefined && f.lon === undefined, 'the fleet has no lat or lon', f);
    });
    await t('Ctrl+S with no changes keeps the slot', () => {
        if (editCount(edit())) return skip('Ctrl+S with no changes', 'this page holds changes');
        const keyName = `dcm-editor-${data.id}`, slotText_ = '{"format":"dcm-campaign-edit"}';
        localStorage.setItem(keyName, slotText_);
        window.dispatchEvent(new KeyboardEvent('keydown', { key: 's', ctrlKey: true, cancelable: true }));
        ok(localStorage.getItem(keyName) === slotText_, 'the slot is untouched');
        localStorage.removeItem(keyName);
    });
    await t('a new port moves the depots', () => {
        const before = depotInputs();
        C.bases.push({ id: 'test_port', name: 'Test port', side: C.sides[0].id, kind: 'Port', lat: 1, lon: 1 });
        ok(depotInputs() !== before, 'what the depots are worked out from has changed');
        C.bases.pop();
    });
    await t('the agent\'s failed command leaves nothing', async () => {
        const nodes = war().rail.nodes.length, land = hexAt(plainHex(hexAt(firstFront('blue')), 'blue'));
        const r = await run({ op: 'railLine', points: [land, [0, 0]] });
        ok(!r.ok, 'it fails');
        ok(war().rail.nodes.length === nodes, 'no waypoint is left');
        ok(!(await run({ op: 'paint', side: 'green', lat: land[0], lon: land[1] })).ok, 'an unknown side is refused');
    });
    await t('the agent\'s railLine makes a station of a key city', async () => {
        const k = keyCitiesFree()[0];
        if (!k) return skip('a free city', 'none in this campaign');
        await bridge({ op: 'railLine', points: [[k.lat, k.lon]] });
        const n = war().rail.nodes.find(m => nodeCell(m) === cellAt(k.lat, k.lon));
        ok(n && !n.bend && n.name === k.name, 'the node is the city', n);
    });
}

// --- Speed -----------------------------------------------------------------------------------------------------------------------------

async function speed() {
    const median = (fn, n = 7) => { const all = []; for (let i = 0; i < n; i++) { const a = performance.now(); fn(); all.push(performance.now() - a); } return all.sort((x, y) => x - y)[n >> 1]; };
    await t('speed', () => {
        draw();
        const whole = median(draw);
        const c = firstFront('blue');
        OPS.view({ lat: cells.centres[c * 2], lon: cells.centres[c * 2 + 1], zoom: 1 });
        draw();
        const close = median(draw), re = median(refresh);
        R.measured[scene] = { wholeMapMs: whole, closeInMs: close, refreshMs: re };
        ok(whole <= FRAME_MS, `a frame of the whole map within ${FRAME_MS} ms`, `${whole.toFixed(1)} ms`);
        ok(close <= FRAME_MS, `a frame close in within ${FRAME_MS} ms`, `${close.toFixed(1)} ms`);
        ok(re <= REFRESH_MS, `the panel and counts within ${REFRESH_MS} ms`, `${re.toFixed(1)} ms`);
        const enemy = cells.neighbours[c].find(n => cells.owner[n] === 'red'), place = hexAt(enemy);
        setTab('front'); brush.side = 'blue'; brush.size = 3;
        const [x, y] = look(place[0], place[1], 2);
        fire(canvas, 'pointerdown', x, y);
        const a = performance.now();
        fire(canvas, 'pointermove', x + 6, y);
        const b = performance.now();
        fire(canvas, 'pointerup', x + 6, y);
        const z = performance.now();
        ok(b - a <= FRAME_MS, `a brush move within ${FRAME_MS} ms`, `${(b - a).toFixed(1)} ms`);
        Object.assign(R.measured[scene], { brushMoveMs: b - a, strokeEndMs: z - b });
        ok(z - b <= STROKE_END_MS, `the end of a stroke within ${STROKE_END_MS} ms`, `${(z - b).toFixed(1)} ms`);
    });
}

// --- Run -------------------------------------------------------------------------------------------------------------------------------

// (A part that stops doesn't stop the rest: it is a failure like any other.)
async function group(part) {
    try { await part(); }
    catch (error) {
        ok(false, `${part.name} stopped`, `${error.message} ${String(error.stack).split('\n').slice(1, 4).join(' ')}`);
        await baseState(baseline?.fixture);
    }
}

async function everyState() {
    for (const part of [nodes, railway, tags, lists, units, supply, keysAndFleets]) await group(part);
}

async function main() {
    fixtureText = await (await fetch('tests/fixtures/hold_the_gap_edit.json')).text();
    pageTests();
    ready = false;
    start();
    await whenReady(window.DCM_CAMPAIGNS[0].id);
    // (run.html?only=saving: the saving tests alone, in about a minute.)
    if (new URLSearchParams(location.search).get('only') === 'saving') {
        if (data.id !== HOLD_THE_GAP) await openPage(HOLD_THE_GAP);
        scene = 'Hold the Gap';
        await baseState(false);
        await group(savingTests);
        await group(foundBugs);
        scene = 'page';
        ok(testEnv.realUntouched(), 'the browser\'s storage was never touched');
        return;
    }
    // (run.html?only=supply: depots and supply areas on both campaigns.)
    if (new URLSearchParams(location.search).get('only') === 'supply') {
        for (const id of [HOLD_THE_GAP, PACIFIC]) {
            if (data.id !== id) await openPage(id);
            scene = id === HOLD_THE_GAP ? 'Hold the Gap' : 'Pacific';
            await baseState(false);
            await group(supply);
        }
        return;
    }
    for (const id of [HOLD_THE_GAP, PACIFIC]) {
        const short = id === HOLD_THE_GAP ? 'Hold the Gap' : 'Pacific';
        if (data.id !== id) await openPage(id);
        scene = short;
        await baseState(false);
        await group(speed);
        await everyState();
        for (const part of [decisionTests, drawing, railStaysPut, followTests, refusals, id === HOLD_THE_GAP ? holdTheGap : dateLine, savingTests, foundBugs, basePaths, forcePaths, landPaths, railPaths, fleetPaths, frontPaths, bridgePaths]) await group(part);
        if (id === HOLD_THE_GAP) {
            scene = 'Hold the Gap, a 316-change edit';
            await t('a 316-change edit loads whole', async () => {
                await reload();
                const keyName = `dcm-editor-${data.id}`;
                localStorage.setItem(keyName, fixtureText);
                await reload(true);
                ok(quickload(), 'Quickload takes it');
                await whenReady(data.id);
                const want = JSON.parse(fixtureText), got = edit();
                ok(editCount(got) === 316, 'all 316 changes are there', editCount(got));
                delete want.depots; delete got.depots;
                same(got, want, 'nothing of it is lost');
                ok(localStorage.getItem(keyName) === fixtureText, 'loading it writes nothing');
                ok(orphanCount() === 0, 'all of it fits', orphanCount());
                const f = C.forces[0];
                select('force', f); setField('Name', 'One change more');
                ok(quicksave(), 'it quicksaves');
                ok(editCount(JSON.parse(localStorage.getItem(keyName))) === 317, 'the next quicksave keeps them all', editCount(JSON.parse(localStorage.getItem(keyName))));
                localStorage.removeItem(keyName);
                await baseState(true);
            });
            await t('old tags go from the 316-change edit, and nothing else', async () => {
                await reload();
                const keyName = `dcm-editor-${data.id}`, dirty_ = JSON.parse(fixtureText), first = Object.keys(dirty_.railNodes.changed)[0];
                dirty_.railNodes.changed[first].tags = ['city', 'station', 'station', 'hub'];
                dirty_.railNodes.added[0].tags = ['city', 'station', 'hub'];
                localStorage.setItem(keyName, JSON.stringify(dirty_));
                await reload(true);
                quickload();
                await whenReady(data.id);
                const got = edit(), want = JSON.parse(fixtureText);
                delete want.depots; delete got.depots;
                delete want.railNodes.changed[first].tags;
                delete got.railNodes.changed[first]?.tags;
                if (got.railNodes.changed[first] && !Object.keys(got.railNodes.changed[first]).length) delete got.railNodes.changed[first];
                same(got, want, 'the rest of the edit is untouched');
                ok(!/"(hub|station)"/.test(JSON.stringify(edit().railNodes)), 'and no old tag remains');
                localStorage.removeItem(keyName);
                await baseState(true);
            });
            await baseState(true);
            await everyState();
            await group(railStaysPut);
            await group(foundBugs);
            await group(organised);
        }
    }
    scene = 'page';
    ok(testEnv.realUntouched(), 'the browser\'s storage was never touched');
}

function finish() {
    R.finished = true;
    window.testResults = R;
    $('testSummary').textContent = R.failed ? `FAIL ${R.failed}` : 'PASS';
    $('testSummary').className = R.failed ? 'fail' : 'pass';
    $('testCounts').textContent = `${R.passed} passed, ${R.failed} failed, ${R.skipped.length} skipped.`;
    if (R.skipped.length) {
        $('testFailures').append(element('h2', { textContent: 'SKIPPED' }));
        for (const s of R.skipped) $('testFailures').append(element('div', { className: 's', textContent: s }));
    }
}

main().catch(error => ok(false, 'the run stopped', `${error.message} ${error.stack}`)).finally(finish);
})();
