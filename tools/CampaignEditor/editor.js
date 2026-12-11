'use strict';
// The campaign editor. Data comes from tools/EditorExport as data/<campaign>.js. The page changes nothing on
// disk: "Export edit" saves a file of the changes only, which is merged into campaign.json afterwards. mercator() is EditorExport's Mercator().

const $ = id => document.getElementById(id);
const canvas = $('map'), ctx = canvas.getContext('2d');
const clone = o => JSON.parse(JSON.stringify(o));
const round = v => Math.round(v * 100) / 100;
const mercator = lat => Math.log(Math.tan(Math.PI / 4 + lat * Math.PI / 360)) * 180 / Math.PI;
const inverse = y => (2 * Math.atan(Math.exp(y * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI;
const COLOURS = { blue: '#5aa2e6', red: '#e2605a' };
const RGB = { blue: [90, 162, 230], red: [226, 96, 90] };
const NODE_TAGS = ['city', 'port'];
// The tool's tags for the campaigns' rail "kind", until the mod reads tags itself.
const TAGS_OF_KIND = { city: ['city'], port: ['city', 'port'], junction: ['city'], depot: ['city'] };

// The editable lists: `get` finds the list in the campaign, `key` an item's identity in the export.
const LISTS = {
    bases: { get: () => C.bases, key: 'id' },
    forces: { get: () => C.forces, key: '_key' },
    divisions: { get: () => divisions, key: '_key' },
    corps: { get: () => war()?.corps || [], key: 'id' },
    railNodes: { get: () => war()?.rail?.nodes || [], key: 'id' },
    cities: { get: () => cityList, key: 'name' },
    fleets: { get: () => C.fleets || [], key: 'id' },
};

let cityList = [], data = null, C = null, coast = null, mask = null, borders = null, top_ = 0, ppd = 40, divisions = [];
let orig = null, undoStack = [], selected = null, tab = 'forces', drag = null, pan = null, stroke = null, target = null, mode = null, lineFrom = null;
let view = { s: 1, x: 0, y: 0 }, dirty = false, anyYear = false, brush = { side: 'blue', size: 4 }, mouse = null;
let cells = null, overlay = null, sectors = null, gridPicture = null;
const chains = new Map(), nearCells = new Map();
let railLines = null, railHexSet = null, ready = false, sectorMap = null;
// (Each load has a token: whatever a load awaited goes no further once a newer one has started. opening: the campaign the page last asked for, and its script.)
let loadToken = 0, opening = null, openingScript = null;

const war = () => C.landWar;
const links = () => war()?.rail?.links || [];
const say = t => { $('msg').textContent = t; };
const startYear = () => new Date(C.start).getUTCFullYear();

// --- Loading -------------------------------------------------------------------------------------------------------------------------

window.DCM_LOADED = d => {
    // (A late script of a campaign the user has already left, or of an earlier open of this one: dropped, it may never touch the page.)
    const from = document.currentScript;
    if (d.id !== opening || (from?.dataset.campaign && from !== openingScript)) return;
    const token = ++loadToken;
    ready = false;
    resetSaveState();
    data = d; C = d.campaign; ppd = d.map.pixelsPerDegree; top_ = mercator(C.bounds.latMax);
    // (A new campaign has little in it yet: what isn't there is an empty list, which is no change.)
    C.bases ||= []; C.forces ||= [];
    if (C.landWar) { C.landWar.divisions ||= []; C.landWar.corps ||= []; C.landWar.rail ||= {}; C.landWar.rail.nodes ||= []; C.landWar.rail.links ||= []; }
    for (const n of d.campaign.landWar?.rail?.nodes || []) { n.tags = n.bend ? [] : TAGS_OF_KIND[n.kind] || ['city']; delete n.kind; }
    keys(C.forces);
    cityList = [...(C.keyCities || []), ...(war()?.regions || []).flatMap(r => r.cities || [])];
    divisions = [...(war()?.divisions || []), ...(war()?.regions || []).flatMap(r => r.divisions || [])];
    keys(divisions);
    orig = { links: clone(links()), startCells: { ...(war()?.startCells || {}) } };
    for (const [name, list] of Object.entries(LISTS)) orig[name] = Object.fromEntries(list.get().map(i => [i[list.key], clone(i)]));
    undoStack = []; selected = null; mode = null; lineFrom = null; cells = null; overlay = null; gridPicture = null; chains.clear(); nearCells.clear(); railLines = null; railHexSet = null; sectorMap = null;
    borders = new Path2D();
    for (const line of d.borders) {
        for (let i = 0; i < line.length; i += 2) {
            const [x, y] = toMap(line[i], line[i + 1]);
            i ? borders.lineTo(x, y) : borders.moveTo(x, y);
        }
    }
    sectors = pathOf(d.sectors?.lines || []);
    const image = new Image(), failed = why => { if (token === loadToken) loadFailed(`${d.name || d.id} did not load: ${why}`); };
    image.onload = () => finishLoad(d, image, token).catch(error => failed(error?.message || 'a picture is missing.'));
    image.onerror = () => failed('its map picture is missing.');
    image.src = d.map.coast;
};

// The pictures, each awaited, then everything put in place at once: what a newer load overtakes leaves no trace.
async function finishLoad(d, image, token) {
    const stale = () => token !== loadToken;
    if (stale()) return;
    const picture = document.createElement('canvas');
    picture.width = image.width; picture.height = image.height;
    const paint = picture.getContext('2d', { willReadFrequently: true });
    paint.drawImage(image, 0, 0);
    const rgba = paint.getImageData(0, 0, image.width, image.height).data;
    const land = { width: image.width, height: image.height, land: new Uint8Array(image.width * image.height) };
    for (let p = 0; p < land.land.length; p++) land.land[p] = rgba[p * 4 + 1] > 0x38 ? 1 : 0; // Land's green against Sea's, EditorExport's colours.
    const madeCells = d.cells ? await loadCells(d.cells, stale) : null;
    if (stale()) return;
    const madeSectors = d.sectors?.picture ? await loadSectors(d.sectors, stale) : null;
    if (stale()) return;
    coast = image; mask = land; sectorMap = madeSectors; depotKey = ''; supplyPicture = null;
    if (madeCells) putCells(madeCells);
    say('');
    loadNotes();
    // (An edit that passed every check can still break the page: it is tried here, listed and drawn once.)
    const plan = loadPlan;
    loadPlan = {};
    try {
        applyLoadPlan(plan); showOrphans(); fit();
        ready = true;
        refresh(); draw();
    } catch (error) {
        ready = false;
        return loadBroke(plan, error);
    }
    finishLoadPlan();
    busy(false);
}

// Nothing can be touched while a campaign loads: the data is half in.
function busy(on) {
    document.body.classList.toggle('loading', on);
    $('campaign').disabled = on;
    if (on) for (const id of ['undo', 'reset', 'import', 'export', 'noteButton', 'quicksave', 'quickload']) $(id).disabled = true;
    else $('noteButton').disabled = false;
}

function loadFailed(text) {
    busy(false);
    say(text);
}

function pathOf(lines) {
    const path = new Path2D();
    for (const line of lines) {
        for (let i = 0; i < line.length; i += 2) {
            const [x, y] = toMap(line[i], line[i + 1]);
            i ? path.lineTo(x, y) : path.moveTo(x, y);
        }
    }
    return path;
}

function keys(list) {
    const seen = {};
    for (const item of list) { seen[item.name] = (seen[item.name] || 0) + 1; item._key = seen[item.name] > 1 ? `${item.name} #${seen[item.name]}` : item.name; }
}

// (plan: what this load does, see quicksave.js.)
function open(id, plan = {}) {
    const token = ++loadToken;
    opening = id;
    loadPlan = plan;
    ready = false;
    drag = null; pan = null; stroke = null; target = null; mode = null; lineFrom = null; selected = null;
    $('ghost').style.display = 'none';
    canvas.style.cursor = '';
    $('pos').textContent = '';
    // (A row of the campaign being left must not stay under the pointer.)
    $('list').replaceChildren(); $('inspector').replaceChildren();
    busy(true);
    say('Loading...');
    document.querySelector('script[data-campaign]')?.remove();
    const s = document.createElement('script');
    s.src = `data/${id}.js`; s.dataset.campaign = id;
    s.onerror = () => { if (token === loadToken) loadFailed(`No data for ${id}: run tools/EditorExport.`); };
    openingScript = s;
    document.body.appendChild(s);
    try { localStorage.setItem('dcm-editor-last', id); } catch { /* the page works without it */ }
}

// --- The land cells ------------------------------------------------------------------------------------------------------------------

// The cell picture (EditorExport.Cells): each pixel the cell's index + 1 in red, green and blue. Kept as an index, the pixels of each cell listed,
// so a stroke recolours only what it touched.
async function loadCells(c, stale) {
    const img = new Image();
    await new Promise((done, fail) => { img.onload = done; img.onerror = () => fail(new Error('the land picture is missing.')); img.src = c.picture; });
    if (stale()) return null;
    const w = c.width, h = c.height, n = c.ids.length, off = document.createElement('canvas');
    off.width = w; off.height = h;
    const o = off.getContext('2d', { willReadFrequently: true });
    o.drawImage(img, 0, 0);
    const raw = o.getImageData(0, 0, w, h).data, index = new Int32Array(w * h), count = new Int32Array(n + 2);
    for (let p = 0; p < w * h; p++) { const v = raw[p * 4] << 16 | raw[p * 4 + 1] << 8 | raw[p * 4 + 2]; index[p] = v; count[v + 1]++; }
    for (let i = 1; i < n + 2; i++) count[i] += count[i - 1];
    const fill = count.slice(), pixels = new Int32Array(w * h);
    for (let p = 0; p < w * h; p++) pixels[fill[index[p]]++] = p;
    const next = Array.from({ length: n + 1 }, () => new Set());
    for (let y = 0; y < h - 1; y++) {
        for (let x = 0; x < w - 1; x++) {
            const p = y * w + x, a = index[p];
            for (const b of [index[p + 1], index[p + w]]) if (a && b && a !== b) { next[a].add(b); next[b].add(a); }
        }
    }
    const cx = new Float32Array(n), cy = new Float32Array(n);
    for (let i = 0; i < n; i++) {
        const [x, y] = toMap(c.centres[i * 2], c.centres[i * 2 + 1]);
        cx[i] = x * c.pixelsPerDegree / ppd; cy[i] = y * c.pixelsPerDegree / ppd;
    }
    return { ...c, w, h, n, index, starts: count, pixels, next, cx, cy, base: [...c.owner], byId: new Map(c.ids.map((id, i) => [id, i])), painted: { ...(war()?.startCells || {}) } };
}

function putCells(made) {
    cells = made;
    overlay = document.createElement('canvas'); overlay.width = made.w; overlay.height = made.h;
    overlay.ctx = overlay.getContext('2d');
    overlay.image = overlay.ctx.createImageData(made.w, made.h);
    for (let i = 0; i < made.n; i++) recolour(i);
    overlay.ctx.putImageData(overlay.image, 0, 0);
}

async function loadSectors(s, stale) {
    const img = new Image();
    await new Promise((done, fail) => { img.onload = done; img.onerror = () => fail(new Error('the sea sector picture is missing.')); img.src = s.picture; });
    if (stale()) return null;
    const off = document.createElement('canvas');
    off.width = img.width; off.height = img.height;
    const o = off.getContext('2d', { willReadFrequently: true });
    o.drawImage(img, 0, 0);
    const raw = o.getImageData(0, 0, img.width, img.height).data, index = new Uint8Array(img.width * img.height);
    for (let p = 0; p < index.length; p++) index[p] = raw[p * 4 + 2];
    return { width: img.width, height: img.height, index, scale: s.pixelsPerDegree / ppd, ids: s.names.map(n => n.id) };
}

function sectorAt(lat, lon) {
    if (!sectorMap) return null;
    const [mx, my] = toMap(lat, lon), x = mx * sectorMap.scale | 0, y = my * sectorMap.scale | 0;
    if (x < 0 || y < 0 || x >= sectorMap.width || y >= sectorMap.height) return null;
    return sectorMap.ids[sectorMap.index[y * sectorMap.width + x] - 1] ?? null;
}

// A force's fleet: the fleet of its side holding the sea sector it is in.
function fleetOf(force) {
    const home = C.bases.find(b => b.id === force.base), at = force.at || (home ? [home.lat, home.lon] : null);
    const sector = at ? sectorAt(at[0], at[1]) : null;
    return (C.fleets || []).find(f => f.side === force.side && f.regions?.includes(sector)) || null;
}

// One cell's pixels: its side's tint, solid where it touches a cell of the other side (the front line).
function recolour(i) {
    const { index, starts, pixels, owner, w, h } = cells, image = overlay.image.data, side = owner[i], rgb = RGB[side];
    for (let k = starts[i + 1]; k < starts[i + 2]; k++) {
        const p = pixels[k], at = p * 4;
        if (!rgb) { image[at + 3] = 0; continue; }
        let edge = false;
        for (const q of [p - 1, p + 1, p - w, p + w]) {
            if (q < 0 || q >= w * h) continue;
            const o = index[q];
            if (o && o !== i + 1 && owner[o - 1] && owner[o - 1] !== side) { edge = true; break; }
        }
        image[at] = edge ? 255 : rgb[0]; image[at + 1] = edge ? 214 : rgb[1]; image[at + 2] = edge ? 90 : rgb[2]; image[at + 3] = edge ? 255 : 70;
    }
}

// Sets cells' sides and repaints them and their neighbours, within a dirty box only.
function setOwners(changes) {
    if (!changes.length) return;
    ownerStamp++;
    const again = new Set();
    for (const [i, side] of changes) {
        cells.owner[i] = side;
        again.add(i);
        for (const c of cells.next[i + 1]) again.add(c - 1);
    }
    let x0 = 1e9, y0 = 1e9, x1 = 0, y1 = 0;
    for (const i of again) {
        recolour(i);
        for (let k = cells.starts[i + 1]; k < cells.starts[i + 2]; k++) {
            const p = cells.pixels[k], x = p % cells.w, y = (p - x) / cells.w;
            if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
        }
    }
    overlay.ctx.putImageData(overlay.image, 0, 0, x0, y0, x1 - x0 + 1, y1 - y0 + 1);
}

// The brush from the stroke's last point to this one, so a fast stroke skips no hex.
function paintAt(lat, lon) {
    const [mx, my] = toMap(lat, lon), f = cells.pixelsPerDegree / ppd, x = mx * f, y = my * f;
    const r = brush.size * 4, changes = [], from = stroke.last || [x, y];                       // 4 picture pixels: about one cell.
    const steps = Math.max(1, Math.ceil(Math.hypot(x - from[0], y - from[1]) / (r * 0.75)));
    stroke.last = [x, y];
    for (let s = 1; s <= steps; s++) {
        const px = from[0] + (x - from[0]) * s / steps, py = from[1] + (y - from[1]) * s / steps;
        for (let i = 0; i < cells.n; i++) {
            if (Math.hypot(cells.cx[i] - px, cells.cy[i] - py) > r) continue;
            const side = brush.side === 'default' ? cells.base[i] : brush.side;
            if (cells.owner[i] === side) continue;
            if (!stroke.before.has(i)) stroke.before.set(i, [cells.owner[i], cells.painted[cells.ids[i]]]);
            changes.push([i, side]);
            if (brush.side === 'default') delete cells.painted[cells.ids[i]]; else cells.painted[cells.ids[i]] = side;
        }
    }
    setOwners(changes);
    redraw();
}

const cellAt = (lat, lon) => {
    if (!cells) return -1;
    const [mx, my] = toMap(lat, lon), f = cells.pixelsPerDegree / ppd, x = mx * f | 0, y = my * f | 0;
    if (x < 0 || y < 0 || x >= cells.w || y >= cells.h) return -1;
    return cells.index[y * cells.w + x] - 1;
};

// --- Rail along the hexes ------------------------------------------------------------------------------------------------------------

// As LandRail: a node stands on the cell under it, else the nearest within 15 nm; it is drawn at that hex's centre.
function nodeCell(n) {
    let c = cellAt(n.lat, n.lon);
    if (c >= 0 || !cells) return c;
    const key = `${n.lat},${n.lon}`;
    if (nearCells.has(key)) return nearCells.get(key);
    let best = 15;
    for (let i = 0; i < cells.n; i++) {
        const d = nm(n.lat, n.lon, cells.centres[i * 2], cells.centres[i * 2 + 1]);
        if (d < best) { best = d; c = i; }
    }
    nearCells.set(key, c);
    return c;
}

// A hex holds one node. It stands at the true place: the city of its name, else the hex's key city, else its port, else where it was put (never an
// airfield: a field is not what a railway serves). A waypoint keeps to the hex's centre.
function placeInHex(c, n) {
    if (!cells || c < 0) return null;
    const cities = cityList.filter(k => cellAt(k.lat, k.lon) === c), ports = C.bases.filter(b => b.kind !== 'AirBase' && cellAt(b.lat, b.lon) === c);
    const at = cities.find(k => k.name === n?.name) || cities[0] || ports.find(b => b.id === n?.baseId) || ports[0];
    return at ? [at.lat, at.lon] : null;
}

function nodePlace(n) {
    const c = nodeCell(n);
    if (n.bend) return c >= 0 ? [cells.centres[c * 2], cells.centres[c * 2 + 1]] : [n.lat, n.lon];
    return placeInHex(c, n) || [n.lat, n.lon];
}

function nm(lat1, lon1, lat2, lon2) {
    const a = Math.PI / 180, dLat = (lat2 - lat1) * a, dLon = (lon2 - lon1) * a;
    const h = Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * a) * Math.cos(lat2 * a) * Math.sin(dLon / 2) ** 2;
    return 3440.065 * 2 * Math.asin(Math.min(1, Math.sqrt(h)));
}

// LandRail.HexPath's rule, for the page's own drawing: the game works its chains out itself as the land war opens. Null when no land joins the two.
function trackChain(p, q) {
    if (!cells) return null;
    const from = nodeCell(p), to = nodeCell(q);
    if (from < 0 || to < 0) return null;
    const key = `${from},${to}`;
    if (chains.has(key)) return chains.get(key);
    const C2 = cells.centres;
    const gx = C2[to * 2], gy = C2[to * 2 + 1], best = new Map([[from, 0]]), came = new Map(), open = [[0, from]];

    const push = e => { let i = open.push(e) - 1; while (i) { const up = (i - 1) >> 1; if (open[up][0] <= open[i][0]) break; [open[up], open[i]] = [open[i], open[up]]; i = up; } };
    const pop = () => {
        const top = open[0], last = open.pop();
        if (open.length) {
            open[0] = last;
            for (let i = 0; ;) {
                let m = i; const l = 2 * i + 1, r = l + 1;
                if (l < open.length && open[l][0] < open[m][0]) m = l;
                if (r < open.length && open[r][0] < open[m][0]) m = r;
                if (m === i) break;
                [open[m], open[i]] = [open[i], open[m]]; i = m;
            }
        }
        return top;
    };
    let chain = null;
    while (open.length) {
        const at = pop()[1];
        if (at === to) {
            chain = [to];
            while (chain[chain.length - 1] !== from) chain.push(came.get(chain[chain.length - 1]));
            chain.reverse();
            break;
        }
        for (const next of cells.neighbours[at]) {
            const cost = best.get(at) + nm(C2[at * 2], C2[at * 2 + 1], C2[next * 2], C2[next * 2 + 1]);
            if (best.has(next) && best.get(next) <= cost) continue;
            best.set(next, cost); came.set(next, at);
            push([cost + nm(C2[next * 2], C2[next * 2 + 1], gx, gy), next]);
        }
    }
    chains.set(key, chain);
    return chain;
}

// LandRail.TrackLine: through the hexes' centres, the corners rounded (TrackRounding passes of Chaikin).
const TRACK_ROUNDING = 3, TRACK_APPROACH = 4;

// What a line must pass exactly through in a hex: its station, else its city or port.
function pinIn(c) {
    const station = war().rail.nodes.find(n => !n.bend && nodeCell(n) === c);
    return station ? nodePlace(station) : placeInHex(c);
}

function roundPiece(points) {
    let pts = points;
    for (let pass = 0; pass < TRACK_ROUNDING && pts.length > 2; pass++) {
        const next = [pts[0]];
        for (let s = 0; s + 1 < pts.length; s++) {
            const [ax, ay] = pts[s], [bx, by] = pts[s + 1];
            next.push([0.75 * ax + 0.25 * bx, 0.75 * ay + 0.25 * by], [0.25 * ax + 0.75 * bx, 0.25 * ay + 0.75 * by]);
        }
        next.push(pts[pts.length - 1]);
        pts = next;
    }
    return pts;
}

function rounded(chain, startAt, endAt) {
    const last = chain.length - 1, pts = chain.map(c => [cells.centres[c * 2 + 1], cells.centres[c * 2]]);
    // (Every station, city or port on the line is a fixed point. A fixed point stands off its hex's centre: the line would run on to the centre and hook
    // back, so its offset is shared over the hexes either side, and the line comes in straight.)
    const pins = new Map();
    // (A line ending on a waypoint in a city's hex still runs to the city.)
    chain.forEach((c, i) => { const at = pinIn(c) || (i === 0 ? startAt : i === last ? endAt : null); if (at) pins.set(i, [at[1], at[0]]); });
    const shifts = pts.map(() => [0, 0, 0]);
    for (const [i, at] of pins) {
        const dx = at[0] - pts[i][0], dy = at[1] - pts[i][1];
        for (let k = -TRACK_APPROACH + 1; k < TRACK_APPROACH; k++) {
            const s = shifts[i + k];
            if (!s) continue;
            const share = 1 - Math.abs(k) / TRACK_APPROACH;
            s[0] += dx * share; s[1] += dy * share; s[2] += share;
        }
    }
    pts.forEach((p, i) => { if (shifts[i][2]) { p[0] += shifts[i][0] / Math.max(1, shifts[i][2]); p[1] += shifts[i][1] / Math.max(1, shifts[i][2]); } });
    for (const [i, at] of pins) pts[i] = at;
    // (Each stretch between fixed points is rounded alone, so the corners never pull the line off them.)
    const stops = [...pins.keys()].sort((a, b) => a - b), line = [];
    for (let k = 0; k + 1 < stops.length; k++) {
        const piece = roundPiece(pts.slice(stops[k], stops[k + 1] + 1));
        line.push(...(k ? piece.slice(1) : piece));
    }
    return line.map(([x, y]) => [y, x]);
}
// Whether a line turns hard at a station: then it stops there instead of looping past it.
function sharpAt(from, at, to) {
    const place = nodePlace(node(at)), pointOn = (a, b, hexes) => {
        const chain = trackChain(node(a), node(b)), c = chain[Math.min(hexes, chain.length - 1)];
        return [cells.centres[c * 2], cells.centres[c * 2 + 1]];
    };
    const angle = v => Math.atan2(v[0] - place[0], (v[1] - place[1]) * Math.cos(place[0] * Math.PI / 180));
    const between = hexes => {
        const a = angle(pointOn(at, from, hexes)), b = angle(pointOn(at, to, hexes));
        return Math.abs(Math.atan2(Math.sin(a - b), Math.cos(a - b))) * 180 / Math.PI;
    };
    // (Over four hexes for the line's lie, over one for a spike right at the station.)
    return between(4) < 130 || between(1) < 70;
}

// LandRail.DrawnLines: links joined through their bends into one line and rounded as one, so a drawn line has no corner at each click. Worked out
// again only when the rail or the land changes (railLines emptied).
function drawnLines() {
    if (railLines) return railLines;
    const next = new Map(), used = new Set(), blocked = [], lines = [];
    const key = (a, b) => (a < b ? `${a}|${b}` : `${b}|${a}`);
    for (const [a, b] of links()) {
        if (!node(a) || !node(b)) continue;
        if (trackChain(node(a), node(b))) { (next.get(a) || next.set(a, []).get(a)).push(b); (next.get(b) || next.set(b, []).get(b)).push(a); }
        else blocked.push([node(a), node(b)]);
    }
    const crossesAt = new Set((war().rail.crossings || []).flatMap(c => [c.a, c.b]));
    const passes = id => next.get(id).length === 2 && !crossesAt.has(id);
    const walk = (from, to) => {
        const chain = [], pairs = [];
        for (let at = from, on = to; ;) {
            used.add(key(at, on));
            pairs.push([at, on]);
            const part = trackChain(node(at), node(on));
            chain.push(...(chain.length ? part.slice(1) : part));
            if (!passes(on)) break;
            const after = next.get(on).find(id => !used.has(key(on, id)));
            if (after === undefined || (!node(on).bend && sharpAt(at, on, after))) break;
            at = on; on = after;
        }
        const startAt = nodePlace(node(from)), endAt = nodePlace(node(pairs[pairs.length - 1][1])), points = rounded(chain, startAt, endAt);
        lines.push({ points, pairs });
    };
    for (const id of next.keys()) if (!passes(id)) for (const to of next.get(id)) if (!used.has(key(id, to))) walk(id, to);
    for (const id of next.keys()) for (const to of next.get(id)) if (!used.has(key(id, to))) walk(id, to);
    // (The stretches between stations, what the eraser takes, each with its slice of the line as drawn: a station is a fixed point of it. A link with no land
    // route is drawn dashed, end to end, and erased the same.)
    const segments = blocked.map(([p, q]) => ({ pairs: [[p.id, q.id]], points: [nodePlace(p), nodePlace(q)] }));
    for (const line of lines) {
        let part = [], from = 0;
        const close = (end) => {
            const at = end ? nodePlace(node(end)) : null;
            let to = at ? line.points.findIndex((p, i) => i >= from && Math.abs(p[0] - at[0]) < 1e-6 && Math.abs(p[1] - at[1]) < 1e-6) : -1;
            if (to < 0) to = line.points.length - 1;
            segments.push({ pairs: part, points: line.points.slice(from, to + 1) });
            part = []; from = to;
        };
        for (const pair of line.pairs) {
            part.push(pair);
            if (!node(pair[1])?.bend) close(pair[1]);
        }
        if (part.length) close(null);
    }
    return railLines = { lines, blocked, segments };
}

// --- Ground units on the hexes -------------------------------------------------------------------------------------------------------

// As the game's start (LandFronts): a unit stands on the cell under its place, else the nearest within 30 nm. Units in one hex draw as one stack.
function unitCell(d) {
    const c = cellAt(...d.at);
    if (c >= 0 || !cells) return c;
    const key = `u${d.at}`;
    if (nearCells.has(key)) return nearCells.get(key);
    let best = 30, found = -1;
    for (let i = 0; i < cells.n; i++) {
        const near = nm(d.at[0], d.at[1], cells.centres[i * 2], cells.centres[i * 2 + 1]);
        if (near < best) { best = near; found = i; }
    }
    nearCells.set(key, found);
    return found;
}

function unitPlace(d) {
    const c = unitCell(d);
    return c >= 0 ? [cells.centres[c * 2], cells.centres[c * 2 + 1]] : d.at;
}

function stacks() {
    const byCell = new Map();
    for (const d of placed()) {
        const key = unitCell(d);
        if (!byCell.has(key)) byCell.set(key, []);
        byCell.get(key).push(d);
    }
    return [...byCell.values()];
}

const stackOf = d => placed().filter(u => unitCell(u) === unitCell(d));

// --- Map geometry --------------------------------------------------------------------------------------------------------------------

const continuous = lon => { const m = (C.bounds.lonMin + C.bounds.lonMax) / 2; return [lon, lon - 360, lon + 360].reduce((b, o) => Math.abs(o - m) < Math.abs(b - m) ? o : b); };
const toMap = (lat, lon) => [(continuous(lon) - C.bounds.lonMin) * ppd, (top_ - mercator(lat)) * ppd];
const toScreen = (lat, lon) => { const [x, y] = toMap(lat, lon); return [x * view.s + view.x, y * view.s + view.y]; };
const toGeo = (sx, sy) => ({ lat: inverse(top_ - (sy - view.y) / view.s / ppd), lon: C.bounds.lonMin + (sx - view.x) / view.s / ppd });

function isLand(lat, lon) {
    const [x, y] = toMap(lat, lon);
    if (x < 0 || y < 0 || x >= mask.width || y >= mask.height) return false;
    return mask.land[(y | 0) * mask.width + (x | 0)] === 1;
}

function size() {
    const r = canvas.parentElement.getBoundingClientRect(), d = devicePixelRatio || 1;
    canvas.width = r.width * d; canvas.height = r.height * d;
    return r;
}

function fit() {
    const r = size();
    view.s = Math.min(r.width / coast.width, r.height / coast.height);
    view.x = (r.width - coast.width * view.s) / 2; view.y = (r.height - coast.height * view.s) / 2;
}

function centre(lat, lon) {
    const r = canvas.getBoundingClientRect(), [x, y] = toScreen(lat, lon);
    if (x < 60 || y < 60 || x > r.width - 60 || y > r.height - 60) { view.x += r.width / 2 - x; view.y += r.height / 2 - y; }
    redraw();
}

// The hexes as LandGrid defines them (Lambert azimuthal equal area about the campaign's origin, 25 km between neighbours' centres), one outline a hex
// whatever its cells (a hex split by water is several cells). Worked out once, drawn only from a zoom where they can be told apart.
const GRID_LEAST_ZOOM = 0.35, GRID_LINES_ZOOM = 2, HEX_KM = 25, EARTH_KM = 6371.0088;

function hexes() {
    if (cells.hexes) return cells.hexes;
    const [lat0, lon0] = cells.origin, sin0 = Math.sin(lat0 * Math.PI / 180), cos0 = Math.cos(lat0 * Math.PI / 180), size = HEX_KM / Math.sqrt(3);
    const geo = (x, y) => {
        const rho = Math.hypot(x, y);
        if (rho < 1e-9) return [lat0, lon0];
        const c = 2 * Math.asin(Math.min(1, rho / (2 * EARTH_KM))), s = Math.sin(c), k = Math.cos(c);
        return [Math.asin(Math.max(-1, Math.min(1, k * sin0 + y * s * cos0 / rho))) * 180 / Math.PI, lon0 + Math.atan2(x * s, rho * cos0 * k - y * sin0 * s) * 180 / Math.PI];
    };
    const seen = new Set(), out = [];
    for (let i = 0; i < cells.n; i++) {
        const q = cells.q[i], r = cells.r[i], key = `${q},${r}`;
        if (seen.has(key)) continue;
        seen.add(key);
        const x = size * Math.sqrt(3) * (q + r / 2), y = size * 1.5 * r, corners = [];
        for (let k = 0; k < 6; k++) corners.push(...toMap(...geo(x + size * Math.cos(Math.PI / 6 + k * Math.PI / 3), y + size * Math.sin(Math.PI / 6 + k * Math.PI / 3))));
        out.push(corners);
    }
    return cells.hexes = out;
}

// Thousands of hexes can't be stroked every frame: far out they are one picture, baked once as the layer is first shown, in small paths (one long
// self-crossing path is what costs); close in, where the picture would blur, only the few on screen are drawn as lines.
function bakedGrid() {
    if (gridPicture) return gridPicture;
    gridPicture = document.createElement('canvas');
    gridPicture.width = coast.width; gridPicture.height = coast.height;
    const g = gridPicture.getContext('2d'), all = hexes();
    g.strokeStyle = '#ffffff50'; g.lineWidth = 0.75;
    for (let i = 0; i < all.length; i += 400) {
        g.beginPath();
        for (const c of all.slice(i, i + 400)) hexPath(g, c);
        g.stroke();
    }
    return gridPicture;
}

function hexPath(g, c) {
    g.moveTo(c[0], c[1]);
    for (let k = 2; k < 12; k += 2) g.lineTo(c[k], c[k + 1]);
    g.closePath();
}

function drawGrid(r) {
    if (view.s < GRID_LEAST_ZOOM) return;
    if (view.s < GRID_LINES_ZOOM) {
        ctx.imageSmoothingQuality = 'low';
        ctx.drawImage(bakedGrid(), 0, 0);
        return;
    }
    const x0 = -view.x / view.s, y0 = -view.y / view.s, x1 = x0 + r.width / view.s, y1 = y0 + r.height / view.s;
    ctx.strokeStyle = '#ffffff40'; ctx.lineWidth = 0.75 / view.s;
    ctx.beginPath();
    for (const c of hexes()) if (c[0] >= x0 - 20 && c[0] <= x1 + 20 && c[1] >= y0 - 20 && c[1] <= y1 + 20) hexPath(ctx, c);
    ctx.stroke();
}

// --- Drawing -------------------------------------------------------------------------------------------------------------------------

const redraw = () => { if (!dirty) { dirty = true; requestAnimationFrame(draw); } };
const atSea = () => C.forces.filter(f => f.at && f.type !== 'Air');
const forcesAt = id => C.forces.filter(f => f.base === id && !f.at);
const placed = () => divisions.filter(d => d.at);
const node = id => war()?.rail?.nodes.find(n => n.id === id);
const showing = id => $(id).checked;
const onEnemyLand = d => { const c = unitCell(d); return c >= 0 && cells.owner[c] && cells.owner[c] !== d.side; };

function draw() {
    dirty = false;
    if (!coast || !ready) return;
    const d = devicePixelRatio || 1, r = canvas.getBoundingClientRect();
    const off = (x, y) => x < -20 || y < -20 || x > r.width + 20 || y > r.height + 20;
    ctx.setTransform(d, 0, 0, d, 0, 0);
    ctx.clearRect(0, 0, r.width, r.height);
    ctx.save();
    ctx.translate(view.x, view.y); ctx.scale(view.s, view.s);
    ctx.imageSmoothingEnabled = true; ctx.imageSmoothingQuality = 'high';
    ctx.drawImage(coast, 0, 0);
    if (overlay && showing('showSides')) {
        ctx.imageSmoothingEnabled = view.s < 0.5; ctx.imageSmoothingQuality = 'low';
        ctx.drawImage(overlay, 0, 0, coast.width, coast.height);
        ctx.imageSmoothingEnabled = true;
    }
    if (showing('showBorders')) { ctx.strokeStyle = '#7f8f88'; ctx.lineWidth = 0.7 / view.s; ctx.stroke(borders); }
    if (showing('showSectors')) { ctx.strokeStyle = '#7fb7d6'; ctx.lineWidth = 1 / view.s; ctx.setLineDash([6 / view.s, 4 / view.s]); ctx.stroke(sectors); ctx.setLineDash([]); }
    if (showing('showDepots') && cells) { ctx.imageSmoothingEnabled = view.s < 0.5; ctx.imageSmoothingQuality = 'low'; ctx.drawImage(supplyLayer(), 0, 0, coast.width, coast.height); ctx.imageSmoothingEnabled = true; }
    if (showing('showGrid') && cells) drawGrid(r);
    ctx.restore();

    const labels = [], names = showing('showNames');
    const note = (x, y, text, strong) => labels.push({ x, y, text, strong });
    if (showing('showSectors')) for (const s of data.sectors?.names || []) { const [x, y] = toScreen(s.lat, s.lon); labels.push({ x: x - s.name.length * 3, y, text: s.name, strong: false, sea: true }); }
    if (showing('showRail') && war()?.rail) {
        ctx.strokeStyle = '#d9c27a'; ctx.lineWidth = 1.5;
        const { lines, blocked } = cells ? drawnLines() : { lines: [], blocked: [] };
        ctx.beginPath();
        for (const line of lines) line.points.forEach((g, i) => { const place = toScreen(g[0], g[1]); i ? ctx.lineTo(...place) : ctx.moveTo(...place); });
        ctx.stroke();
        const doomed = mode === 'erase' && mouse ? lineAt(...mouse) : null;
        if (doomed) {
            ctx.strokeStyle = '#e2605a'; ctx.lineWidth = 3; ctx.beginPath();
            doomed.points.forEach((g, i) => { const place = toScreen(g[0], g[1]); i ? ctx.lineTo(...place) : ctx.moveTo(...place); });
            ctx.stroke(); ctx.lineWidth = 1.5;
        }
        ctx.strokeStyle = '#d9c27a';
        ctx.setLineDash([3, 4]); ctx.beginPath();
        for (const c of war().rail.crossings || []) {
            const p = node(c.a), q = node(c.b);
            if (!p || !q) continue;
            ctx.moveTo(...toScreen(...nodePlace(p))); ctx.lineTo(...toScreen(...nodePlace(q)));
        }
        ctx.stroke();
        ctx.strokeStyle = '#f0b64a'; ctx.beginPath();
        for (const [p, q] of blocked) { ctx.moveTo(...toScreen(...nodePlace(p))); ctx.lineTo(...toScreen(...nodePlace(q))); }
        ctx.stroke(); ctx.setLineDash([]);
        if (lineFrom && mouse) {
            ctx.strokeStyle = '#e0a93b'; ctx.setLineDash([5, 4]); ctx.beginPath();
            ctx.moveTo(...toScreen(...nodePlace(lineFrom))); ctx.lineTo(...mouse); ctx.stroke(); ctx.setLineDash([]);
        }
        for (const n of war().rail.nodes) {
            const [x, y] = toScreen(...nodePlace(n)), on = selected?.obj === n;
            if (off(x, y)) continue;
            if (n.bend && !on && tab !== 'rail') continue;
            ctx.fillStyle = n.bend ? '#8d7f4f' : onTrack(n) ? '#d9c27a' : '#f2efe6'; ctx.strokeStyle = on || lineFrom === n ? '#e0a93b' : '#0f1b26'; ctx.lineWidth = on ? 2 : 1;
            const size = n.bend ? 2.5 : 4;
            ctx.beginPath(); ctx.arc(x, y, size, 0, 7); ctx.fill(); ctx.stroke();
            if (names && !n.bend && (on || view.s > 0.5 || tab === 'rail') && !(showing('showBases') && C.bases.some(b => cellAt(b.lat, b.lon) === nodeCell(n)))) note(x + 7, y + 4, n.name, on);
        }
    }
    if (selected?.type === 'force' && selected.obj.at) {
        const home = C.bases.find(b => b.id === fleetOf(selected.obj)?.base);
        if (home) {
            ctx.strokeStyle = '#e0a93b88'; ctx.setLineDash([4, 4]); ctx.lineWidth = 1;
            ctx.beginPath(); ctx.moveTo(...toScreen(...selected.obj.at)); ctx.lineTo(...toScreen(home.lat, home.lon)); ctx.stroke(); ctx.setLineDash([]);
        }
    }
    if (showing('showCities')) {
        // (A city under a station is drawn as the station; one under a waypoint is still a city.)
        const nodeHexes = new Set(showing('showRail') ? (war()?.rail?.nodes || []).filter(n => !n.bend).map(nodeCell) : []);
        for (const c of keyCities()) {
            const [x, y] = toScreen(c.lat, c.lon), big = c.tier === 'capital' ? 5 : c.tier === 'major' ? 4 : 3;
            if (off(x, y) || nodeHexes.has(cellAt(c.lat, c.lon))) continue;
            // (White: a city no track reaches. On a track it is a station, drawn as one.)
            ctx.fillStyle = railHexes().has(cellAt(c.lat, c.lon)) ? '#d9c27a' : '#f2efe6'; ctx.strokeStyle = '#0f1b26'; ctx.lineWidth = 1;
            ctx.beginPath(); ctx.arc(x, y, big, 0, 7); ctx.fill(); ctx.stroke();
            if (names && (c.tier === 'capital' || view.s > 0.5 || (c.tier === 'major' && view.s > 0.3))) note(x + big + 3, y + 4, c.name, false);
        }
    }
    if (showing('showLand')) {
        for (const stack of stacks()) {
            const held = stack.find(u => selected?.obj === u), u = held || stack[0], [x, y] = toScreen(...unitPlace(u)), on = !!held, w = u.brigade ? 7 : 9, h = u.brigade ? 5 : 6;
            if (off(x, y)) continue;
            ctx.fillStyle = COLOURS[u.side] || '#aaa'; ctx.strokeStyle = on ? '#e0a93b' : '#0f1b26'; ctx.lineWidth = on ? 2 : 1;
            ctx.fillRect(x - w, y - h, w * 2, h * 2); ctx.strokeRect(x - w, y - h, w * 2, h * 2);
            ctx.strokeStyle = '#0f1b26'; ctx.lineWidth = 1;
            ctx.beginPath(); ctx.moveTo(x - w, y - h); ctx.lineTo(x + w, y + h); ctx.moveTo(x + w, y - h); ctx.lineTo(x - w, y + h); ctx.stroke();
            if (onEnemyLand(u)) { ctx.strokeStyle = '#f0b64a'; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.arc(x, y, 13, 0, 7); ctx.stroke(); }
            if (stack.length > 1) { ctx.fillStyle = '#0f1b26'; ctx.font = '10px "Segoe UI",system-ui,sans-serif'; ctx.textAlign = 'center'; ctx.fillRect(x + w - 2, y - h - 5, 11, 11); ctx.fillStyle = '#dfe6ea'; ctx.fillText(stack.length, x + w + 3.5, y - h + 4); ctx.textAlign = 'start'; }
            if (names && (on || view.s > 1.8)) note(x + w + 3, y + 4, stack.length > 1 ? `${u.name} +${stack.length - 1}` : u.name, on);
        }
    }
    if (showing('showBases')) {
        const namedHexes = new Set();
        for (const b of C.bases) {
            const [x, y] = toScreen(b.lat, b.lon), hex = cellAt(b.lat, b.lon), first = hex < 0 || !namedHexes.has(hex);
            namedHexes.add(hex);
            if (off(x, y)) continue;
            const on = selected?.obj === b, size = b.weight === 'key' ? 6 : b.weight === 'major' ? 5 : 4;
            ctx.fillStyle = COLOURS[b.side] || '#aaa'; ctx.strokeStyle = on || target === b ? '#e0a93b' : '#0f1b26'; ctx.lineWidth = on || target === b ? 2 : 1;
            ctx.beginPath();
            if (b.kind === 'AirBase') { ctx.moveTo(x, y - size - 1); ctx.lineTo(x + size, y + size - 1); ctx.lineTo(x - size, y + size - 1); ctx.closePath(); }
            else ctx.rect(x - size, y - size, size * 2, size * 2);
            ctx.fill(); ctx.stroke();
            const n = forcesAt(b.id).length;
            if (names && (on || first) && (on || b.weight === 'key' || view.s > 0.6 || (b.weight === 'major' && view.s > 0.3)))
                note(x + size + 3, y + 4, n ? `${b.name} (${n})` : b.name, on);
        }
    }
    if (showing('showDepots') && cells) {
        for (const d of depots()) {
            const [x, y] = toScreen(d.lat, d.lon);
            if (off(x, y)) continue;
            ctx.fillStyle = COLOURS[d.side]; ctx.strokeStyle = '#ffffff'; ctx.lineWidth = 2;
            ctx.fillRect(x - 6, y - 6, 12, 12); ctx.strokeRect(x - 6, y - 6, 12, 12);
        }
    }
    if (showing('showFleets')) {
        for (const f of C.fleets || []) {
            const b = C.bases.find(x => x.id === f.base);
            if (!b) continue;
            const [x, y] = toScreen(b.lat, b.lon);
            if (off(x, y)) continue;
            const on = selected?.obj === f;
            ctx.strokeStyle = on ? '#ffffff' : '#e0a93b'; ctx.lineWidth = 2;
            ctx.beginPath(); ctx.arc(x, y, 11, 0, 7); ctx.stroke();
            if (names) note(x + 14, y + 15, f.name, on);
        }
    }
    if (showing('showForces')) {
        for (const f of atSea()) {
            const [x, y] = toScreen(...f.at);
            if (off(x, y)) continue;
            const on = selected?.obj === f;
            ctx.fillStyle = COLOURS[f.side] || '#aaa'; ctx.strokeStyle = on ? '#e0a93b' : '#0f1b26'; ctx.lineWidth = on ? 2 : 1;
            ctx.beginPath(); ctx.moveTo(x, y - 6); ctx.lineTo(x + 6, y); ctx.lineTo(x, y + 6); ctx.lineTo(x - 6, y); ctx.closePath(); ctx.fill(); ctx.stroke();
            if (isLand(...f.at)) { ctx.strokeStyle = '#f0b64a'; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.arc(x, y, 10, 0, 7); ctx.stroke(); }
            if (names && (on || view.s > 0.45)) note(x + 9, y + 4, f.name, on);
        }
    }
    if (tab === 'front' && mouse && cells) {
        const radius = brush.size * 4 * ppd / cells.pixelsPerDegree * view.s;
        ctx.strokeStyle = '#ffffffaa'; ctx.lineWidth = 1; ctx.beginPath(); ctx.arc(...mouse, radius, 0, 7); ctx.stroke();
    }
    drawNotes();
    ctx.font = '12px "Segoe UI",system-ui,sans-serif'; ctx.lineJoin = 'round';
    labels.sort((a, b) => b.strong - a.strong);
    const taken = new Set();
    for (const l of labels) {
        const w = ctx.measureText(l.text).width, spots = [];
        for (let i = Math.floor(l.x / 40); i <= Math.floor((l.x + w) / 40); i++) spots.push(`${i},${Math.floor(l.y / 15)}`);
        if (!l.strong && spots.some(c => taken.has(c))) continue;
        spots.forEach(c => taken.add(c));
        ctx.strokeStyle = '#0f1b26'; ctx.lineWidth = 3; ctx.strokeText(l.text, l.x, l.y);
        ctx.fillStyle = l.strong ? '#e0a93b' : l.sea ? '#7fb7d6' : '#dfe6ea'; ctx.fillText(l.text, l.x, l.y);
    }
}

// --- Changes -------------------------------------------------------------------------------------------------------------------------

function restoreObject(obj, before) {
    for (const k of Object.keys(obj)) delete obj[k];
    Object.assign(obj, before);
}

// Whether the campaign may be changed now: loaded.
const canEdit = () => ready;

function change(obj, apply) {
    if (!canEdit()) return;
    say('');
    const before = clone(obj);
    undoStack.push(() => restoreObject(obj, before));
    apply(obj);
    refresh();
}

// Everything pushed since `base` is one undo step.
function oneStep(base) {
    if (undoStack.length <= base + 1) return;
    const steps = undoStack.splice(base);
    undoStack.push(() => { for (const s of steps.reverse()) s(); });
}

function undo() {
    if (!canEdit() || stroke) return;
    const last = undoStack.pop();
    if (!last) return;
    say('');
    last();
    if (selected && !exists(selected.obj)) selected = null;
    refresh();
}

const exists = obj => Object.values(LISTS).some(l => l.get().includes(obj));

// The lists in the campaign an item of a merged list really lives in.
const ownerLists = name => name === 'divisions' ? (war() ? [war().divisions, ...(war().regions || []).map(r => r.divisions || [])] : [])
    : name === 'cities' ? [C.keyCities || [], ...(war()?.regions || []).map(r => r.cities || [])] : [];

function add(listName, item, also) {
    if (!canEdit()) return;
    const list = listName === 'divisions' ? divisions : LISTS[listName].get();
    if (listName === 'divisions') war().divisions.push(item);
    if (listName === 'cities') (C.keyCities ||= []).push(item);
    list.push(item);
    const undoAlso = also?.();
    undoStack.push(() => {
        undoAlso?.();
        list.splice(list.indexOf(item), 1);
        if (listName === 'divisions') war().divisions.splice(war().divisions.indexOf(item), 1);
        if (listName === 'cities') C.keyCities.splice(C.keyCities.indexOf(item), 1);
    });
    refresh();
}

// What else in the campaign names a base or a force, which the game would refuse to load without it: `base` of a fleet, `port` of an airfield, `force` of a
// patrol, a yard, a land region's ports. Names and ids of other things that happen to read the same don't count.
const NOT_REFERENCES = new Set(['id', 'name', 'text', 'description', 'theatre', 'country', 'nation', 'links', 'a', 'b', 'hq', 'command', 'texts', 'labels', 'hullNames']);

function usedBy(value, self) {
    const out = new Set();
    const walk = (v, where) => {
        if (typeof v === 'string') { if (v === value || (v.includes(',') && v.split(',').map(s => s.trim()).includes(value))) out.add(where); }
        else if (Array.isArray(v)) { for (const x of v) walk(x, where); }
        else if (v && typeof v === 'object' && v !== self) { for (const [k, x] of Object.entries(v)) if (!NOT_REFERENCES.has(k)) walk(x, where); }
    };
    for (const [k, v] of Object.entries(C)) {
        if (NOT_REFERENCES.has(k)) continue;
        if (Array.isArray(v)) { for (const x of v) if (x !== self) walk(x, x?.name || x?.force ? `${k}: ${x.name || x.force}` : k); }
        else walk(v, k);
    }
    return [...out].sort();
}

// Why an item can't go, or null. (The game refuses a campaign with a name left pointing at nothing.)
function whyNotRemoved(listName, item) {
    const uses = listName === 'bases' ? usedBy(item.id, item) : listName === 'forces' ? usedBy(item.name, item) : [];
    if (uses.length) return `${item.name} is still named by ${uses.slice(0, 5).join('; ')}${uses.length > 5 ? ` and ${uses.length - 5} more` : ''}.`;
    const ship = listName === 'forces' ? (item.units || []).flatMap(shipsOf).find(shipSpoken) : null;
    if (ship) return `${ship} is named by the campaign's air wings or stand-ins: keep her.`;
    const crossing = listName === 'railNodes' ? (war()?.rail?.crossings || []).find(c => c.a === item.id || c.b === item.id) : null;
    return crossing ? `${item.name} is an end of the crossing ${crossing.name}.` : null;
}

function remove(listName, item) {
    if (!canEdit()) return;
    const why = whyNotRemoved(listName, item);
    if (why) return say(why);
    say('');
    const list = LISTS[listName].get(), at = list.indexOf(item), owners = ownerLists(listName).find(l => l.includes(item));
    const ownerAt = owners?.indexOf(item), wasRail = listName === 'railNodes', oldLinks = wasRail ? clone(links()) : null, oldNodes = wasRail ? [...list] : null;
    const ends = wasRail ? links().filter(l => l.includes(item.id)).flat() : [];
    list.splice(at, 1);
    owners?.splice(ownerAt, 1);
    if (wasRail) {
        war().rail.links = links().filter(l => !l.includes(item.id));
        const others = ends.filter(id => id !== item.id);
        // (A waypoint is only a shape: the line closes over it. A station's lines end, and the waypoints that led only to it go too.)
        if (item.bend && others.length === 2 && !crossingOf(others[0], others[1]) && !links().some(l => l.includes(others[0]) && l.includes(others[1]))) links().push(others);
        const todo = item.bend ? others.filter(id => !links().some(l => l.includes(id))) : others;
        while (todo.length) {
            const id = todo.pop(), n = node(id), left = links().filter(l => l.includes(id));
            if (!n?.bend || left.length > 1) continue;
            list.splice(list.indexOf(n), 1);
            war().rail.links = links().filter(l => !l.includes(id));
            todo.push(...left.flat().filter(x => x !== id));
        }
    }
    undoStack.push(() => {
        if (wasRail) { list.splice(0, list.length, ...oldNodes); war().rail.links = oldLinks; } else list.splice(at, 0, item);
        owners?.splice(ownerAt, 0, item);
    });
    selected = null;
    refresh();
}

function toggleLink(a, b, removeOnly) {
    if (!canEdit()) return;
    const before = clone(links()), has = links().findIndex(l => l.includes(a) && l.includes(b));
    if (has >= 0) links().splice(has, 1); else if (!removeOnly) links().push([a, b]);
    undoStack.push(() => { war().rail.links = before; });
    refresh();
}

const insideBounds = (lat, lon) => { const x = continuous(lon); return lat >= C.bounds.latMin && lat <= C.bounds.latMax && x >= C.bounds.lonMin && x <= C.bounds.lonMax; };
const OUTSIDE = 'That is outside the campaign\'s map.';

function moveBase(b, lat, lon) {
    if (!insideBounds(lat, lon)) return say(OUTSIDE);
    change(b, o => {
        const dLat = lat - o.lat, dLon = lon - o.lon;
        o.lat = round(lat); o.lon = round(lon);
        if (o.field) { o.field.lat = Math.round((o.field.lat + dLat) * 1e4) / 1e4; o.field.lon = Math.round((o.field.lon + dLon) * 1e4) / 1e4; }
    });
}

function dropForce(f, lat, lon, base) {
    if (base) {
        if (landsNow(f)) return say(`${f.name} is landing in an invasion: it starts at sea.`);
        if (base.side !== f.side) return say(`${f.name} can't dock at the other side's ${base.name}.`);
        if (!fitsBase(f, base)) return say(`${f.name} can't base at ${base.name}: ${f.type === 'Air' ? 'squadrons use airfields' : 'ships use ports'}.`);
        return change(f, o => { o.base = base.id; delete o.at; });
    }
    if (f.type === 'Air') return say(`${f.name} is a squadron: drop it on a base.`);
    if (f.type === 'Ground') return say(`${f.name} is a ground force: drop it on a base.`);
    if (!insideBounds(lat, lon)) return say(OUTSIDE);
    if (isLand(lat, lon)) return say(`${f.name} can't sit on land: drop it at sea or on a base.`);
    change(f, o => { o.at = [round(lat), round(lon)]; });
}

function dropDivision(u, lat, lon) {
    const c = cellAt(lat, lon);
    if (c < 0) return say(`${u.name} needs land in the war: not the sea or neutral ground.`);
    change(u, o => { o.at = [cells.centres[c * 2], cells.centres[c * 2 + 1]]; });
}

const clean = item => { const out = { ...item }; delete out._key; delete out._new; return out; };

function diff(name) {
    const { key } = LISTS[name], list = LISTS[name].get(), was = orig[name], changed = {}, added = [];
    for (const item of list) {
        const old = was[item[key]];
        if (!old || item._new) { added.push(clean(item)); continue; }
        const fields = {};
        for (const k of new Set([...Object.keys(item), ...Object.keys(old)])) {
            if (k === '_key') continue;
            if (JSON.stringify(item[k]) !== JSON.stringify(old[k])) fields[k] = item[k] === undefined ? null : item[k];
        }
        if (Object.keys(fields).length) changed[item[key]] = fields;
    }
    // (An item made anew under an old id is an addition, and the old one a removal: left out here the two would stand side by side after a reload.)
    const removed = Object.keys(was).filter(k => !list.some(i => i[key] === k && !i._new));
    return { changed, added, removed };
}

function edit() {
    const out = { format: 'dcm-campaign-edit', version: 2, campaign: data.id };
    for (const name of Object.keys(LISTS)) out[name] = diff(name);
    out.railLinks = JSON.stringify(links()) === JSON.stringify(orig.links) ? null : links();
    out.depots = depots().map(d => ({ side: d.side, lat: d.lat, lon: d.lon, cell: cells.ids[d.cell] }));
    out.startCells = {};
    if (cells) {
        for (const [id, side] of Object.entries(cells.painted)) if (orig.startCells[id] !== side) out.startCells[id] = side;
        for (const id of Object.keys(orig.startCells)) if (!(id in cells.painted)) out.startCells[id] = null;
    }
    return out;
}

const BLANK_LIST = { changed: {}, added: [], removed: [] };

function editCount(e) {
    let n = Object.keys(LISTS).reduce((sum, name) => { const part = { ...BLANK_LIST, ...e[name] }; return sum + Object.keys(part.changed).length + part.added.length + part.removed.length; }, 0);
    if (e.railLinks) n++;
    return n + (Object.keys(e.startCells || {}).length ? 1 : 0);
}

const EDIT_VERSION = 2;
// How an edit of each older version becomes the next: an old save or file is brought up to date, never refused. Version 1 held bases and forces only, each
// a plain { key: fields }.
const MIGRATIONS = { 1: e => ({ ...e, version: 2, bases: { ...BLANK_LIST, changed: e.bases || {} }, forces: { ...BLANK_LIST, changed: e.forces || {} }, railLinks: null, startCells: {} }) };

const isRecord = v => !!v && typeof v === 'object' && !Array.isArray(v);
const isLink = l => Array.isArray(l) && l.length === 2 && l.every(id => typeof id === 'string');

// Whether a part holds what applying it will take for granted, down to each entry: a record of fields per change, a record that names itself per addition.
function partIsSound(p, name) {
    const { key } = LISTS[name], names = key === '_key' ? 'name' : key;
    return isRecord(p) && isRecord(p.changed ?? {}) && Array.isArray(p.added ?? []) && Array.isArray(p.removed ?? [])
        && Object.values(p.changed ?? {}).every(isRecord) && (p.added ?? []).every(i => isRecord(i) && typeof i[names] === 'string') && (p.removed ?? []).every(k => typeof k === 'string');
}

// The edit as it stands, or an Error naming the part that is damaged.
function checked(e) {
    const broken = Object.keys(LISTS).find(name => (e[name] ?? null) !== null && !partIsSound(e[name], name));
    if (broken) throw new Error(`Its ${broken} part is damaged.`);
    const painted = e.startCells ?? {};
    if (!isRecord(painted) || !Object.values(painted).every(side => side === null || typeof side === 'string')) throw new Error('Its startCells part is damaged.');
    if ((e.railLinks ?? null) !== null && !(Array.isArray(e.railLinks) && e.railLinks.every(isLink))) throw new Error('Its railLinks part is damaged.');
    return e;
}

// The edit in today's version and shape, or an Error saying why it can't be. A part an older save never had is simply empty.
function upgraded(e) {
    if (!isRecord(e) || e.format !== 'dcm-campaign-edit' || e.campaign !== data.id) throw new Error('That file is an edit of another campaign.');
    if (!Number.isInteger(e.version)) throw new Error('That edit says no version.');
    let out = e;
    while (out.version < EDIT_VERSION) {
        if (!MIGRATIONS[out.version]) throw new Error(`There is no way to read version ${out.version} of an edit.`);
        out = MIGRATIONS[out.version](out);
    }
    if (out.version !== EDIT_VERSION) throw new Error(`That edit is from a newer version of the editor (version ${out.version}).`);
    return checked(withOrphans(checked(out)));
}

// Stored tags are city and port only: "station" is worked out from the track, and there is no hub any more. Same for an old "kind".
const cleanTags = tags => NODE_TAGS.filter(tag => tags.includes(tag));

function cleanNode(n, bend) {
    if ('kind' in n) { n.tags = bend ? [] : TAGS_OF_KIND[n.kind] || ['city']; delete n.kind; }
    if (Array.isArray(n.tags)) n.tags = cleanTags(n.tags);
    return n;
}

// A list of the land war, on a campaign with none: nowhere to put it, so kept whole.
const homeless = name => (name === 'railNodes' && !war()?.rail) || ((name === 'divisions' || name === 'corps') && !war());

// Puts everything a list holds back as it was.
function restorePoint() {
    const arrays = [...Object.values(LISTS).map(l => l.get()), ...ownerLists('divisions'), ...ownerLists('cities')];
    const copies = arrays.map(a => [a, [...a]]), items = [...new Set(arrays.flat())].map(i => [i, clone(i)]);
    const rail = war()?.rail?.links, painted = cells ? { ...cells.painted } : null;
    return () => {
        for (const [a, copy] of copies) a.splice(0, a.length, ...copy);
        for (const [i, was] of items) restoreObject(i, was);
        if (war()?.rail) war().rail.links = rail;
        if (cells) cells.painted = painted;
    };
}

function applyParts(e) {
    const left = {};
    const leftOf = name => (left[name] ||= { changed: {}, added: [], removed: [] });
    for (const [name, { key }] of Object.entries(LISTS)) {
        const list = LISTS[name].get(), part = { ...BLANK_LIST, ...e[name] };
        if (homeless(name)) {
            if (editCount({ [name]: part })) left[name] = part;
            continue;
        }
        for (const [k, fields] of Object.entries(part.changed)) {
            const item = list.find(i => i[key] === k);
            if (!item) { leftOf(name).changed[k] = fields; continue; }
            const values = name === 'railNodes' ? cleanNode({ ...fields }, fields.bend ?? item.bend) : fields;
            for (const [f, v] of Object.entries(values)) v === null ? delete item[f] : item[f] = v;
        }
        for (const k of part.removed) {
            const at = list.findIndex(i => i[key] === k);
            if (at < 0) { leftOf(name).removed.push(k); continue; }
            for (const l of ownerLists(name)) { const j = l.indexOf(list[at]); if (j >= 0) l.splice(j, 1); }
            list.splice(at, 1);
        }
        for (const item of part.added) {
            const made = { ...item, _new: true };
            if (name === 'railNodes') cleanNode(made, made.bend);
            if (key === '_key') made._key = made.name + ' (new)';
            list.push(made);
            if (name === 'divisions') war().divisions.push(made);
            if (name === 'cities') (C.keyCities ||= []).push(made);
        }
    }
    if (e.railLinks) { if (war()?.rail) war().rail.links = e.railLinks; else left.railLinks = e.railLinks; }
    const changes = [];
    for (const [id, side] of Object.entries(e.startCells || {})) {
        const i = cells?.byId.get(id);
        if (i === undefined) { (left.startCells ||= {})[id] = side; continue; }
        if (side === null) { delete cells.painted[id]; changes.push([i, cells.base[i]]); } else { cells.painted[id] = side; changes.push([i, side]); }
    }
    if (cells) setOwners(changes);
    return left;
}

// Applies an edit whole or not at all: true when it went in. What no longer matches anything is kept in `orphans`, listed on the page and carried
// by any save or export.
function applyEdit(e) {
    let today;
    try { today = upgraded(e); } catch (error) { say(error.message); return false; }
    const back = restorePoint();
    let left;
    try { left = applyParts(today); }
    catch (error) {
        back();
        say(`That edit could not be applied: ${error.message}`);
        return false;
    }
    addOrphans(left);
    const missing = orphansIn(left);
    if (missing) say(`${missing} entries of the edit no longer exist in this campaign and were skipped: they are kept, listed at the top.`);
    return true;
}

function download(name, text) {
    const url = URL.createObjectURL(new Blob([text], { type: 'application/json' })), a = document.createElement('a');
    a.href = url; a.download = name; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function exportEdit() {
    const e = edit();
    download(`dcm_edit_${data.id}.json`, JSON.stringify({ ...e, ...(orphanCount() ? { orphans } : {}), ...(notes.length ? { notes } : {}), exported: new Date().toISOString() }, null, 2));
    exportedBody = bodyOf(e);
    say(`Saved dcm_edit_${data.id}.json.`);
}

// --- Side panel ----------------------------------------------------------------------------------------------------------------------

function element(tag, props = {}, ...children) {
    const e = Object.assign(document.createElement(tag), props);
    e.append(...children.filter(c => c != null));
    return e;
}

function refresh() {
    if (!ready) return;
    railLines = null; railHexSet = null;
    if (lineFrom && node(lineFrom.id) !== lineFrom) lineFrom = null;
    const e = edit(), n = editCount(e);
    $('changes').textContent = n ? `${n} changed` : 'No changes';
    topButtons(n);
    $('noteButton').classList.toggle('on', mode === 'note');
    const parts = [`${C.bases.length} bases`, `${C.forces.length} forces`, `${atSea().length} at sea`, `${divisions.length} land units`];
    const onLand = atSea().filter(f => isLand(...f.at)).length, wrong = cells ? placed().filter(onEnemyLand).length : 0;
    const empty = C.forces.filter(f => !f.units?.length).length, unset = placed().length < divisions.length ? divisions.length - placed().length : 0;
    if (onLand) parts.push(`${onLand} forces on land`);
    if (wrong) parts.push(`${wrong} land units behind the enemy's front`);
    if (empty) parts.push(`${empty} empty forces`);
    if (cells) { const list = depots(), dry = C.sides.flatMap(s => { const depth = behindFront(s.id); return Array.from(depth.keys()).filter(i => depth[i] === 0 && depotFed[i] < 0); }).length; parts.push(`${list.length} depots`); if (dry) parts.push(`${dry} front hexes without supply`); }
    if (unset) parts.push(`${unset} land units with no place`);
    const noRoute = cells ? links().filter(([a, b]) => node(a) && node(b) && !trackChain(node(a), node(b))).length : 0;
    if (noRoute) parts.push(`${noRoute} rail links with no land route`);
    $('counts').textContent = parts.join(' · ');
    tools(); list(); inspect(); redraw();
}

const TOOLS_FOR = {
    forces: () => [],
    fleets: () => [],
    bases: () => [element('button', { textContent: 'New base', className: mode === 'base' ? 'on' : '', onclick: () => setMode('base', 'Click the map to place the new base.') })],
    land: () => war() ? [element('button', { textContent: 'New land unit', className: mode === 'division' ? 'on' : '', onclick: () => setMode('division', 'Click land to place the new unit.') })] : [],
    rail: () => war() ? [element('button', { textContent: 'New node', className: mode === 'station' ? 'on' : '', onclick: () => setMode('station', 'Click a city or land to place a node.') }), element('button', { textContent: 'Draw line', className: mode === 'line' ? 'on' : '', onclick: () => setMode('line', 'Click stations, cities or land to lay track along the hexes, Esc to stop. A city makes a station, plain land a waypoint.') }), element('button', { textContent: 'Erase line', className: mode === 'erase' ? 'on' : '', onclick: () => setMode('erase', 'Click a line to erase it from station to station, Esc to stop.') })] : [],
    front: () => cells ? [
        ...['blue', 'red', 'default'].map(s => element('button', { textContent: s === 'default' ? 'Restore' : C.sides.find(x => x.id === s)?.name.split(' ')[0] || s, className: brush.side === s ? 'on' : '', title: s === 'default' ? 'Back to the campaign\'s own start' : '', onclick: () => { brush.side = s; tools(); } })),
        element('label', { className: 'toggle', textContent: 'Brush' }, element('input', { type: 'range', min: 1, max: 25, value: brush.size, oninput: ev => { brush.size = +ev.target.value; redraw(); } })),
    ] : [],
};

function tools() {
    const parts = TOOLS_FOR[tab]();
    $('tools').replaceChildren(...parts);
    $('tools').style.display = parts.length ? 'flex' : 'none';
    $('search').style.display = tab === 'front' ? 'none' : '';
}

function setMode(next, hint) {
    mode = mode === next ? null : next;
    lineFrom = null;
    canvas.style.cursor = mode ? 'crosshair' : '';
    say(mode ? hint : '');
    refresh();
}

function rowsFor() {
    if (tab === 'fleets') return (C.fleets || []).map(f => ({ item: f, type: 'fleet', where: C.bases.find(b => b.id === f.base)?.name || f.base, on: orig.fleets[f.id] }));
    if (tab === 'forces') return C.forces.map(f => ({ item: f, type: 'force', where: f.at ? 'at sea' : C.bases.find(b => b.id === f.base)?.name || f.base, on: orig.forces[f._key] }));
    if (tab === 'bases') return C.bases.map(b => ({ item: b, type: 'base', where: b.kind === 'AirBase' ? 'air' : 'port', on: orig.bases[b.id] }));
    if (tab === 'land') return divisions.map(d => ({ item: d, type: 'division', where: war().corps?.find(c => c.id === d.corps)?.name || d.nation || '', on: orig.divisions[d._key] }));
    if (tab === 'rail') return [
        ...(war()?.rail?.nodes || []).filter(n => !n.bend).map(n => ({ item: n, type: 'rail', where: tagsOf(n).join(', '), on: orig.railNodes[n.id] })),
        ...unlinkedPlaces().map(p => ({ item: p, type: 'place', where: p.tags.join(', '), on: p })),
    ].sort((a, b) => a.item.name.localeCompare(b.item.name));
    return [];
}

function list() {
    const q = $('search').value.toLowerCase(), out = [];
    if (tab === 'front') {
        const painted = cells ? Object.keys(cells.painted).length : 0;
        out.push(element('div', { className: 'sub pad', textContent: cells ? `Drag on land to paint who holds it at the start. Right-drag to pan. ${painted} cells painted. Yellow is the front line. Neutral land can't be painted.` : 'This campaign has no land war.' }));
    }
    const dotOf = (item, type) => type === 'rail' ? (tagsOf(item).includes('station') ? 'rail' : 'city') : type === 'place' ? (item.tags.includes('station') ? 'rail' : 'city') : item.side;
    for (const { item, type, where, on } of rowsFor().sort((a, b) => a.item.name.localeCompare(b.item.name))) {
        if (q && !`${item.name} ${where} ${item.nation || ''}`.toLowerCase().includes(q)) continue;
        const changed = !on || Object.keys({ ...item, ...on }).some(k => k !== '_key' && JSON.stringify(item[k]) !== JSON.stringify(on[k]));
        const row = element('div', { className: 'row' + (selected?.obj === item ? ' on' : '') },
            element('span', { className: 'dot ' + dotOf(item, type) }), element('span', { className: 'n' + (changed ? ' changed' : ''), textContent: item.name }), element('span', { className: 'w', textContent: where }));
        row.onpointerdown = ev => startDrag(ev, type, item, true);
        out.push(row);
    }
    $('list').replaceChildren(...out);
}

const field = (label, input) => [element('label', { textContent: label }), input];

// (refuse: a check of the new value, its message when it may not stand.)
function textField(obj, key, numeric, refuse) {
    const i = element('input', { value: obj[key] ?? '', type: numeric ? 'number' : 'text' });
    i.onchange = () => {
        const no = refuse?.(i.value);
        if (no) { i.value = obj[key] ?? ''; return say(no); }
        change(obj, o => { o[key] = numeric ? Number(i.value) : i.value; });
    };
    return i;
}

// (Alphabetical, a leading None first. rules: refuse, a check of the new value, its message when it may not stand; also, what follows from it, in one undo step.)
function choice(obj, key, values, labels, rules = {}) {
    const rows = values.map((v, i) => [v, labels ? labels[i] : v]), first = rows[0]?.[0] === '' ? [rows.shift()] : [];
    rows.sort((a, b) => String(a[1]).localeCompare(String(b[1])));
    const s = element('select', {}, ...[...first, ...rows].map(([v, t]) => element('option', { value: v, textContent: t })));
    s.value = obj[key] ?? '';
    s.onchange = () => {
        const no = rules.refuse?.(s.value);
        if (no) { s.value = obj[key] ?? ''; return say(no); }
        if (rules.apply) return rules.apply(s.value);
        change(obj, o => { s.value ? o[key] = s.value : delete o[key]; rules.also?.(o); });
    };
    return s;
}

function flag(obj, key, refuse) {
    const i = element('input', { type: 'checkbox', checked: !!obj[key], style: 'width:auto;justify-self:start' });
    i.onchange = () => {
        const no = refuse?.(i.checked);
        if (no) { i.checked = !i.checked; return say(no); }
        change(obj, o => { i.checked ? o[key] = true : delete o[key]; });
    };
    return i;
}

// What the game refuses, said here instead.
const noName = v => v.trim() ? null : 'It needs a name.';
const badName = v => noName(v) || (/[;#[\]]|\/\//.test(v) ? 'A base\'s name can\'t have ; # // [ or ].' : null);
const landsNow = f => (C.invasions || []).some(i => i.landing === f.name);

// A ship named twice would share one hull: within a side and class, whatever the case.
function shipTwice(force, unit, list, row) {
    const low = list.map(n => n.toLowerCase()), again = list.find((n, i) => low.indexOf(n.toLowerCase()) !== i);
    if (again) return again;
    const others = C.forces.filter(f => f.side === force.side && f.type === 'Surface').flatMap(f => f.units.filter((t, j) => !(f === force && j === row)).filter(t => parseUnit(t).id === unit).flatMap(shipsOf));
    return list.find(n => others.some(o => o.toLowerCase() === n.toLowerCase())) || null;
}

// A port and the airfields that name it change side together.
function baseGroup(b) {
    const port = (b.port && C.bases.find(x => x.id === b.port)) || b;
    return [port, ...C.bases.filter(x => x.port === port.id)];
}

function sideHeld(b) {
    const group = baseGroup(b), own = new Set(group.map(x => `bases: ${x.name}`));
    const uses = [...new Set(group.flatMap(x => usedBy(x.id, x)))].filter(u => u !== 'landWar' && !own.has(u)).concat(group.filter(x => x.topsUp?.length).map(x => `the top-ups of ${x.name}`));
    return uses.length ? `${b.name} is named by ${uses.slice(0, 5).join('; ')}${uses.length > 5 ? ` and ${uses.length - 5} more` : ''}: move those first.` : null;
}

function setBaseSide(b, side) {
    const base = undoStack.length, group = baseGroup(b), nations = C.sides.find(s => s.id === side)?.nations || [];
    for (const x of group) change(x, y => { y.side = side; if (!nations.includes(y.nation)) y.nation = nations[0]; });
    oneStep(base);
    const others = group.filter(x => x !== b).map(x => x.name);
    if (others.length) say(`${others.join(', ')} went with it.`);
}
const wholeNumber = v => Number.isInteger(+v) && +v >= 0 && v !== '' ? null : 'That is a whole number, 0 or more.';
const fitsBase = (f, b) => f.type === 'Ground' || (f.type === 'Air') === (b.kind === 'AirBase');
const shipsOf = text => parseUnit(text).names.split(';').map(n => n.trim()).filter(Boolean);
// (startingWingStrength and standIns name ships as "<class> named <ship>".)
const shipSpoken = ship => JSON.stringify([Object.keys(C.startingWingStrength || {}), C.standIns || []]).includes(` named ${ship}"`);

function depotInUse(b) {
    const own = ['convoys', 'escorts', 'airlifts', 'production'].filter(k => b[k]).concat(b.topsUp?.length ? ['topsUp'] : []);
    const others = [...(C.fleets || []).filter(f => f.depot === b.id).map(f => f.name), ...C.bases.filter(x => x.supplyFrom === b.id || x.topsUp?.includes(b.id)).map(x => x.name), ...usedBy(b.id, b).filter(u => /^(aircraftYards|yards)/.test(u))];
    const all = [...own, ...others];
    return all.length ? `${b.name} stays a depot: ${all.slice(0, 5).join(', ')}${all.length > 5 ? ` and ${all.length - 5} more` : ''} need it.` : null;
}

function baseIdRefused(o, v) {
    if (!/^[A-Za-z0-9_-]+$/.test(v)) return 'An id has letters, digits, _ and - only.';
    if (C.bases.some(b => b !== o && b.id === v)) return `The id ${v} is taken.`;
    return usedBy(o.id, o).length ? 'Its forces already name this id: keep it.' : null;
}

// A land unit's type and nation stay a pair the campaign has a template for.
function fitTemplate(d) {
    const all = C.divisionTemplates || [];
    if (!all.some(t => t.nation === d.nation)) d.nation = (C.sides.find(s => s.id === d.side)?.nations || []).find(n => all.some(t => t.nation === n)) || d.nation;
    if (!all.some(t => t.nation === d.nation && t.type === d.type)) d.type = all.find(t => t.nation === d.nation)?.type || d.type;
}

const uniques = values => [...new Set(values.filter(Boolean))];
const sortedByName = items => [...items].sort((a, b) => a.name.localeCompare(b.name));
const unique = (base, taken) => { let id = base, n = 1; while (taken(id)) id = `${base}_${++n}`; return id; };
const slug = t => t.toLowerCase().normalize('NFD').replace(/[^a-z0-9]+/g, '_').replace(/^_|_$/g, '');

// A force's "units" entry: `usn_ff_knox_72 x2 named Knox DE-1052; Elmer Montgomery DE-1082`.
function parseUnit(text) {
    const m = /^(\S+)(?: x(\d+))?(?: named (.*))?$/.exec(text.trim());
    return m ? { id: m[1], count: +(m[2] || 1), names: m[3] || '' } : { id: text, count: 1, names: '' };
}
const unitText = u => u.id + (u.count > 1 ? ` x${u.count}` : '') + (u.names ? ` named ${u.names}` : '');
const unitInfo = id => window.DCM_UNITS?.find(u => u.id === id);
const inService = u => { const y = startYear(); return (!u.from || u.from <= y) && (!u.to || u.to >= y); };

function unitRows(force) {
    const rows = (force.units || []).map((text, i) => {
        const u = parseUnit(text), info = unitInfo(u.id);
        const set = next => change(force, f => { f.units[i] = unitText({ ...u, ...next }); }), named = shipsOf(text);
        const count = element('input', { type: 'number', min: Math.max(1, named.length), value: u.count, className: 'count', onchange: ev => {
            const v = Math.max(1, Math.round(+ev.target.value) || 1);
            if (v < named.length) { ev.target.value = u.count; return say(`${named.length} of them are named: take names off first.`); }
            set({ count: v });
        } });
        const names = force.type !== 'Surface' ? null : element('input', { value: u.names, placeholder: 'Names, split by ;', onchange: ev => {
            const list = ev.target.value.split(';').map(n => n.trim()).filter(Boolean), kept = named.find(n => !list.includes(n) && shipSpoken(n)), twice = shipTwice(force, u.id, list, i);
            if (kept) { ev.target.value = u.names; return say(`${kept} is named by the campaign's air wings or stand-ins: keep her.`); }
            if (twice) { ev.target.value = u.names; return say(`${twice} is already named: two ships of a class and side can't share a name.`); }
            set({ names: list.join('; '), count: Math.max(u.count, list.length) });
        } });
        const warn = info && !inService(info) ? `Not in service in ${startYear()}` : !info ? 'Not in the game\'s list' : '';
        return element('div', { className: 'unit' },
            element('div', { className: 'unithead' }, count, element('span', { className: 'n', textContent: info ? `${info.name} (${info.type})` : u.id, title: u.id }),
                element('button', { className: 'x', textContent: '×', title: 'Remove', onclick: () => { const kept = named.find(shipSpoken); if (kept) return say(`${kept} is named by the campaign's air wings or stand-ins: keep her.`); change(force, f => { f.units.splice(i, 1); }); } })),
            warn ? element('div', { className: 'warn', textContent: warn }) : null, names);
    });
    return element('div', { className: 'units' }, ...rows, picker(force));
}

function picker(force) {
    const box = element('div', { className: 'results' }), kind = force.type === 'Air' ? 'air' : 'ship';
    const search = element('input', { placeholder: force.type === 'Air' ? 'Add aircraft: search' : 'Add ship or submarine: search' });
    const any = element('input', { type: 'checkbox', checked: anyYear, onchange: ev => { anyYear = ev.target.checked; fill(); } });
    function fill() {
        const q = search.value.toLowerCase();
        if (!q) return box.replaceChildren();
        const found = (window.DCM_UNITS || []).filter(u => u.kind === kind && (anyYear || inService(u)) && `${u.name} ${u.type} ${u.id} ${u.nations.join(' ')}`.toLowerCase().includes(q)).sort((a, b) => a.name.localeCompare(b.name)).slice(0, 30);
        box.replaceChildren(...found.map(u => {
            const row = element('div', { className: 'row' }, element('span', { className: 'n', textContent: `${u.name} (${u.type})` }), element('span', { className: 'w', textContent: u.from ? `${u.from}–${u.to || ''}` : '' }));
            row.title = u.id;
            row.onclick = () => change(force, f => { (f.units ||= []).push(u.id); });
            return row;
        }));
    }
    search.oninput = fill;
    return element('div', {}, search, element('label', { className: 'toggle' }, any, `Show units not in service in ${startYear()}`), box);
}

function inspect() {
    const box = $('inspector');
    if (!selected) return box.replaceChildren(element('div', { className: 'sub', textContent: 'Select something on the map or in the list.' }));
    const o = selected.obj, nodes = [];
    const heading = (text, sub) => nodes.push(element('h2', { textContent: text }), element('div', { className: 'sub', textContent: sub }));
    if (selected.type === 'base') {
        heading(o.name, `${o.kind} · ${o.id}`);
        const nations = uniques([...C.sides.flatMap(s => s.nations || []), o.nation]);
        const held = () => { const uses = usedBy(o.id, o).filter(u => u !== 'landWar'); return uses.length ? `${o.name} is named by ${uses.slice(0, 5).join('; ')}${uses.length > 5 ? ` and ${uses.length - 5} more` : ''}: move those first.` : null; };
        nodes.push(element('div', { className: 'grid' }, ...field('Name', textField(o, 'name', false, badName)), ...(o._new ? [...field('Id', textField(o, 'id', false, v => baseIdRefused(o, v))), ...field('Kind', choice(o, 'kind', ['NavalBase', 'Port', 'AirBase'], null, { refuse: held }))] : []),
            ...field('Side', choice(o, 'side', C.sides.map(s => s.id), null, { refuse: () => sideHeld(o), apply: side => setBaseSide(o, side) })), ...field('Nation', choice(o, 'nation', nations)),
            ...field('Weight', choice(o, 'weight', ['key', 'major', 'minor'])), ...field('Income', textField(o, 'income', true, wholeNumber)), ...field('Depot', flag(o, 'depot', on => on ? null : depotInUse(o)))));
        const fleetsHere = (C.fleets || []).filter(f => f.base === o.id).map(f => f.name);
        if (fleetsHere.length) nodes.push(element('h3', { textContent: 'FLEET BASE OF ' + fleetsHere.join(', ').toUpperCase() }));
        const here = sortedByName(forcesAt(o.id));
        nodes.push(element('h3', { textContent: here.length ? `FORCES HERE (${here.length}), DRAG ONE TO THE MAP` : 'NO FORCES HERE' }));
        for (const f of here) {
            const row = element('div', { className: 'row' }, element('span', { className: 'n', textContent: f.name }), element('span', { className: 'w', textContent: f.type }));
            row.onpointerdown = ev => startDrag(ev, 'force', f, true);
            nodes.push(row);
        }
        nodes.push(element('div', { className: 'buttons' },
            element('button', { textContent: 'New force here', onclick: () => {
                const name = unique('New force', n => C.forces.some(f => f.name === n));
                const force = { name, side: o.side, base: o.id, type: o.kind === 'AirBase' ? 'Air' : 'Surface', units: [], _key: name, _new: true };
                add('forces', force); select('force', force);
            } }),
            element('button', { textContent: 'Delete base', disabled: here.length > 0 || C.forces.some(f => f.base === o.id), title: 'Move its forces first', onclick: () => remove('bases', o) })));
    } else if (selected.type === 'force') {
        const home = C.bases.find(b => b.id === o.base);
        heading(o.name, `${o.side} ${o.type}${o.nation ? ' · ' + o.nation : ''} · ${o.at ? 'at sea' : 'in ' + (home?.name || o.base)}`);
        const bases = sortedByName(C.bases.filter(b => b.side === o.side && fitsBase(o, b)));
        const nations = uniques(C.sides.find(s => s.id === o.side)?.nations || []).sort();
        const stillNamed = name => { const uses = name === o.name ? [] : usedBy(o.name, o); return noName(name) || (uses.length ? `${o.name} is still named by ${uses.slice(0, 5).join('; ')}: keep its name.` : null); };
        nodes.push(element('div', { className: 'grid' }, ...field('Name', textField(o, 'name', false, stillNamed)), ...field('Fleet', element('span', { textContent: fleetOf(o)?.name || 'None' })), ...field('Fleet base', element('span', { textContent: C.bases.find(b => b.id === fleetOf(o)?.base)?.name || 'None' })), ...(o.at ? [] : field('Starts at', choice(o, 'base', bases.map(b => b.id), bases.map(b => b.name)))), ...field('Flag', choice(o, 'nation', ['', ...nations], ['Side\'s default', ...nations]))));
        nodes.push(unitRows(o));
        nodes.push(element('div', { className: 'buttons' }, o.at ? element('button', { textContent: 'Put in port', onclick: () => { if (landsNow(o)) return say(`${o.name} is landing in an invasion: it starts at sea.`); change(o, f => { delete f.at; }); } }) : null,
            element('button', { textContent: 'Delete force', onclick: () => remove('forces', o) })));
    } else if (selected.type === 'division') {
        heading(o.name, `${o.side} ${o.brigade ? 'brigade' : 'division'}`);
        const templates = C.divisionTemplates || [], sideNations = [...(C.sides.find(s => s.id === o.side)?.nations || []), ...divisions.filter(d => d.side === o.side).map(d => d.nation)];
        const nations = uniques([...sideNations.filter(n => templates.some(t => t.nation === n)), o.nation]), types = uniques([...templates.filter(t => t.nation === o.nation).map(t => t.type), o.type]);
        const corps = (war().corps || []).filter(c => c.side === o.side);
        const strength = v => +v > 0 && +v <= 100 ? null : 'Strength is above 0, at most 100.';
        const unitName = v => noName(v) || (divisions.some(d => d !== o && d.name === v) ? `Another unit is called ${v}.` : null);
        nodes.push(element('div', { className: 'grid' }, ...field('Name', textField(o, 'name', false, unitName)), ...field('Nation', choice(o, 'nation', nations, null, { also: fitTemplate })), ...field('Type', choice(o, 'type', types)),
            ...field('Strength', textField(o, 'strength', true, strength)), ...field('Brigade', flag(o, 'brigade')), ...field('Corps', choice(o, 'corps', ['', ...corps.map(c => c.id)], ['None', ...corps.map(c => c.name)])),
            ...field('Side', choice(o, 'side', C.sides.map(s => s.id), null, { also: d => { delete d.corps; const own = C.sides.find(s => s.id === d.side)?.nations || []; if (!own.includes(d.nation)) d.nation = own.find(n => templates.some(t => t.nation === n)) || d.nation; fitTemplate(d); } }))));
        const others = o.at ? stackOf(o).filter(u => u !== o) : [];
        if (others.length) nodes.push(element('h3', { textContent: `ALSO IN THIS HEX (${others.length})` }));
        for (const u of others) {
            const row = element('div', { className: 'row' }, element('span', { className: 'dot ' + u.side }), element('span', { className: 'n', textContent: u.name }));
            row.onpointerdown = ev => startDrag(ev, 'division', u, true);
            nodes.push(row);
        }
        const c = war().corps?.find(x => x.id === o.corps);
        if (c) {
            nodes.push(element('h3', { textContent: 'ITS CORPS' }), element('div', { className: 'grid' }, ...field('Name', textField(c, 'name', false, noName)), ...field('Parent', textField(c, 'parent'))));
        }
        nodes.push(element('div', { className: 'buttons' },
            element('button', { textContent: 'New corps', onclick: () => {
                const name = prompt('Name of the new corps', 'NEW CORPS')?.trim();
                if (!name) return;
                const id = unique(slug(name) || 'corps', i => war().corps.some(x => x.id === i));
                add('corps', { id, name, side: o.side, nation: o.nation, echelon: 'corps', _new: true }, () => {
                    const was = o.corps;
                    o.corps = id;
                    return () => { if (was === undefined) delete o.corps; else o.corps = was; };
                });
            } }),
            element('button', { textContent: 'Delete unit', onclick: () => remove('divisions', o) })));
    } else if (selected.type === 'fleet') {
        heading(o.name, `${C.sides.find(s => s.id === o.side)?.name || o.side}`);
        const bases = sortedByName(C.bases.filter(b => b.side === o.side && b.kind !== 'AirBase'));
        const depots_ = bases.filter(b => b.depot);
        nodes.push(element('div', { className: 'grid' }, ...field('Name', textField(o, 'name', false, noName)), ...field('Fleet base', choice(o, 'base', bases.map(b => b.id), bases.map(b => b.name))), ...field('Depot', choice(o, 'depot', ['', ...depots_.map(b => b.id)], ['None', ...depots_.map(b => b.name)]))));
        nodes.push(element('h3', { textContent: 'SECTORS' }), element('div', { className: 'sub', textContent: (o.regions || []).map(id => data.sectors?.names.find(n => n.id === id)?.name || id).join(', ') }));
        const forces = C.forces.filter(f => fleetOf(f) === o).sort((a, b) => a.name.localeCompare(b.name));
        nodes.push(element('h3', { textContent: `ITS FORCES (${forces.length})` }));
        for (const f of forces) {
            const row = element('div', { className: 'row' }, element('span', { className: 'n', textContent: f.name }), element('span', { className: 'w', textContent: f.at ? 'at sea' : C.bases.find(b => b.id === f.base)?.name || f.base }));
            row.onpointerdown = ev => startDrag(ev, 'force', f, true);
            nodes.push(row);
        }
    } else if (selected.type === 'place') {
        heading(o.name, `Tags: ${o.tags.join(', ')}. No node yet.`);
        nodes.push(element('div', { className: 'buttons' }, element('button', { textContent: 'Make it a node', onclick: () => {
            try { select('rail', addStation(o.name, o.lat, o.lon, o.tags), false); } catch (error) { say(error.message); }
        } })));
    } else {
        heading(o.bend ? 'Waypoint' : o.name, o.bend ? `Shapes the line: no station, not a target · ${o.id}` : `Tags: ${tagsOf(o).join(', ') || 'none'} · ${o.id}`);
        const joined = links().filter(l => l.includes(o.id)).map(l => l[0] === o.id ? l[1] : l[0]).sort((a, b) => (node(a)?.name || a).localeCompare(node(b)?.name || b));
        nodes.push(element('div', { className: 'grid' }, ...(o.bend ? [] : [...field('Name', textField(o, 'name', false, noName)), ...NODE_TAGS.flatMap(tag => field(tag[0].toUpperCase() + tag.slice(1), tagBox(o, tag)))]), ...field('Country', choice(o, 'country', uniques([...Object.keys(C.landNations || {}), o.country]))), ...field('Theatre', textField(o, 'theatre')),
            ...field('Base', choice(o, 'baseId', ['', ...C.bases.map(b => b.id)], ['None', ...C.bases.map(b => b.name)])), ...field('Source', flag(o, 'source'))));
        nodes.push(element('h3', { textContent: joined.length ? 'LINES TO' : 'NOT LINKED' }));
        for (const id of joined) {
            nodes.push(element('div', { className: 'row' }, element('span', { className: 'n', textContent: node(id)?.name || id }), element('button', { className: 'x', textContent: '×', title: 'Remove this line', onclick: () => toggleLink(o.id, id, true) })));
        }
        nodes.push(element('div', { className: 'buttons' },
            o.bend ? element('button', { textContent: 'Make it a station', onclick: () => {
                const name = prompt('Name of the station')?.trim();
                if (name) change(o, n => { n.name = name; n.tags = ['city']; delete n.bend; });
            } }) : null,
            element('button', { textContent: 'Delete node', onclick: () => remove('railNodes', o) })));
    }
    const focused = document.activeElement?.placeholder;
    box.replaceChildren(...nodes);
    if (focused) [...box.querySelectorAll('input')].find(i => i.placeholder === focused)?.focus();
}

function select(type, obj, focus) {
    if (!ready) return;
    selected = obj ? { type, obj } : null;
    const wanted = { force: 'forces', fleet: 'fleets', base: 'bases', division: 'land', rail: 'rail', place: 'rail' }[type];
    if (obj && tab !== 'front' && wanted !== tab) setTab(wanted);
    refresh();
    document.querySelector('#list .row.on')?.scrollIntoView({ block: 'nearest' });
    if (focus && obj) {
        const at = obj.at || (obj.lat !== undefined ? [obj.lat, obj.lon] : null) || (() => { const h = C.bases.find(b => b.id === obj.base); return h ? [h.lat, h.lon] : null; })();
        if (at) centre(...at);
    }
}

function setTab(t) {
    if (!ready) return;
    if (t !== tab) $('search').value = '';
    tab = t;
    if (mode) { mode = null; lineFrom = null; canvas.style.cursor = ''; say(''); }
    for (const [id, name] of [['tabFleets', 'fleets'], ['tabForces', 'forces'], ['tabBases', 'bases'], ['tabLand', 'land'], ['tabRail', 'rail'], ['tabFront', 'front']]) $(id).classList.toggle('on', t === name);
    if (t === 'front' || t === 'land') $('showSides').checked = !!cells;
    if (t === 'land') $('showLand').checked = true;
    if (t === 'rail') { $('showRail').checked = true; $('showCities').checked = true; }
    tools(); list(); redraw();
}

// --- Pointer -------------------------------------------------------------------------------------------------------------------------

const point = ev => { const r = canvas.getBoundingClientRect(); return [ev.clientX - r.left, ev.clientY - r.top]; };
const overMap = ev => { const r = canvas.getBoundingClientRect(); return ev.clientX >= r.left && ev.clientX < r.right && ev.clientY >= r.top && ev.clientY < r.bottom; };

function nearest(items, place, x, y, reach) {
    let best = null;
    for (const item of items) {
        const [ix, iy] = toScreen(...place(item)), d = Math.hypot(ix - x, iy - y);
        if (d < reach) { reach = d; best = item; }
    }
    return best;
}
const nearestBase = (x, y, reach) => nearest(C.bases, b => [b.lat, b.lon], x, y, reach);
// Where a force dragged here would dock: only a base it can use lights up.
const dockFor = (f, x, y) => nearest(C.bases.filter(b => fitsBase(f, b)), b => [b.lat, b.lon], x, y, 14);
const nearestNode = (x, y, reach) => nearest(war()?.rail?.nodes || [], nodePlace, x, y, reach);

function hit(x, y) {
    let land = showing('showLand') && nearest(placed(), unitPlace, x, y, 10);
    if (land) { const stack = stackOf(land), at = stack.indexOf(selected?.obj); land = stack[(at + 1) % stack.length]; }
    // (A waypoint is only there to grab on the Nodes tab: elsewhere it isn't even drawn, and a pan would move the railway.)
    const rail = showing('showRail') && nearest((war()?.rail?.nodes || []).filter(n => !n.bend || tab === 'rail' || selected?.obj === n), nodePlace, x, y, tab === 'rail' ? 9 : 6);
    const force = showing('showForces') && nearest(atSea(), f => f.at, x, y, 9);
    const base = showing('showBases') && nearestBase(x, y, 10);
    const first = tab === 'land' ? [land, rail, force, base] : tab === 'rail' ? [rail, base, force, land] : [force, base, land, rail];
    const pick = first.find(Boolean);
    return !pick ? null : { obj: pick, type: pick === land ? 'division' : pick === rail ? 'rail' : pick === force ? 'force' : 'base' };
}

function startDrag(ev, type, obj, fromList) {
    if (!ready || ev.button !== 0) return;
    drag = { type, obj, fromList, x: ev.clientX, y: ev.clientY, moved: false };
    ev.preventDefault();
}

// The drawn line under a point of the screen, within 8 pixels: from one station to the next, its bends included.
function lineAt(x, y) {
    if (!cells) return null;
    let best = null, reach = 8;
    for (const line of drawnLines().segments) {
        let [ax, ay] = toScreen(...line.points[0]);
        for (let i = 1; i < line.points.length; i++) {
            const [bx, by] = toScreen(...line.points[i]), dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy || 1;
            const k = Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / len)), d = Math.hypot(ax + k * dx - x, ay + k * dy - y);
            if (d < reach) { reach = d; best = line; }
            ax = bx; ay = by;
        }
    }
    return best;
}

// Takes a whole line off the map, one undo: its links, and its bends left with no track.
function eraseLine(line) {
    if (!canEdit()) return;
    say('');
    const beforeLinks = clone(links()), nodes = war().rail.nodes, beforeNodes = [...nodes];
    const gone = new Set(line.pairs.map(([a, b]) => [a, b].sort().join('|')));
    war().rail.links = links().filter(([a, b]) => !gone.has([a, b].sort().join('|')));
    for (const id of new Set(line.pairs.flat())) {
        const n = node(id);
        if (n?.bend && !links().some(l => l.includes(id))) { nodes.splice(nodes.indexOf(n), 1); if (selected?.obj === n) selected = null; }
    }
    undoStack.push(() => { war().rail.links = beforeLinks; nodes.splice(0, nodes.length, ...beforeNodes); });
    refresh();
}

// A node's tags as shown: its own, "port" when a port stands on its hex, and "station" when a track reaches it.
const portOnHex = n => !n.bend && C.bases.some(b => b.kind !== 'AirBase' && cellAt(b.lat, b.lon) === nodeCell(n));
const onTrack = n => links().some(l => l.includes(n.id)) || railHexes().has(nodeCell(n)) || (war()?.rail?.crossings || []).some(c => c.a === n.id || c.b === n.id);
const tagsOf = n => [...new Set([...(n.tags || []), ...(portOnHex(n) ? ['port'] : [])])].concat(onTrack(n) ? ['station'] : []);

// Every hex a track runs through: whatever stands on one is a station, the track's ends or not.
function railHexes() {
    if (railHexSet) return railHexSet;
    railHexSet = new Set();
    for (const [a, b] of links()) if (node(a) && node(b)) for (const c of trackChain(node(a), node(b)) || []) railHexSet.add(c);
    return railHexSet;
}

function tagBox(o, tag) {
    const i = element('input', { type: 'checkbox', checked: tagsOf(o).includes(tag), style: 'width:auto;justify-self:start' });
    i.onchange = () => {
        const base = undoStack.length, was = selected;
        change(o, n => { n.tags = NODE_TAGS.filter(t => t === tag ? i.checked : n.tags?.includes(t)); });
        if (tag === 'city') {
            const city = cityList.find(k => cellAt(k.lat, k.lon) === nodeCell(o)), original = orig.cities[o.name];
            if (!i.checked && city) remove('cities', city);
            // (Ticked back, the campaign's own city returns whole. A city of that name standing on another hex stays the one city: the game refuses two.)
            if (i.checked && !city && !cityList.some(k => k.name === o.name)) add('cities', original ? clone(original) : { name: o.name, lat: o.lat, lon: o.lon, tier: 'minor', _new: true });
        }
        oneStep(base);
        selected = was;
        refresh();
    };
    return i;
}

// Key cities and ports with no node on their hex yet: listed with the nodes, so everything is in one place.
function unlinkedPlaces() {
    if (!cells) return [];
    const taken = new Set((war()?.rail?.nodes || []).filter(n => !n.bend).map(nodeCell)), out = new Map();
    const place = (name, lat, lon, tag) => {
        const c = cellAt(lat, lon);
        if (c < 0 || taken.has(c)) return;
        const p = out.get(c) || { name, lat, lon, tags: [] };
        if (!p.tags.includes(tag)) p.tags.push(tag);
        if (railHexes().has(c) && !p.tags.includes('station')) p.tags.push('station');
        out.set(c, p);
    };
    for (const k of keyCities()) place(k.name, k.lat, k.lon, 'city');
    for (const b of C.bases) if (b.kind !== 'AirBase') place(b.name, b.lat, b.lon, 'port');
    return [...out.values()];
}

// Every key city of the campaign, its own list and the land regions': shown, not edited (a new one needs a new land bake).
const keyCities = () => cityList;

function addStation(name, lat, lon, tags) {
    const cell = cellAt(lat, lon);
    if (cell < 0) throw new Error(`${name}: not on land in the war.`);
    const already = war().rail.nodes.find(m => nodeCell(m) === cell);
    if (already && !already.bend) throw new Error(`That hex already has a node: ${already.name}.`);
    const port = C.bases.some(b => b.kind !== 'AirBase' && cellAt(b.lat, b.lon) === cell), kept = cleanTags(tags || (port ? ['city', 'port'] : ['city']));
    // (A waypoint on the hex becomes the station, its lines staying: one node a hex.)
    if (already) {
        change(already, n => { n.name = name; n.tags = kept; n.lat = round(lat); n.lon = round(lon); delete n.bend; });
        return already;
    }
    const id = unique(slug(name) || 'station', i => node(i));
    const [px, py] = toScreen(lat, lon), near = nearest((war().rail.nodes).filter(n => !n.bend), nodePlace, px, py, 1e9);
    const station = { id, name, lat: round(lat), lon: round(lon), tags: kept, country: cells.countries[cells.country[cell]], theatre: near?.theatre, _new: true };
    add('railNodes', station);
    return station;
}

// --- Fronts, garrisons and depots ----------------------------------------------------------------------------------------------------

const isFront = (c, side) => cells.owner[c] === side && cells.neighbours[c].some(n => cells.owner[n] && cells.owner[n] !== side);

// How many hexes each of a side's cells is behind its front, over its own land; -1 on land with no front.
function behindFront(side) {
    const depth = new Int32Array(cells.n).fill(-1), queue = [];
    for (let i = 0; i < cells.n; i++) if (isFront(i, side)) { depth[i] = 0; queue.push(i); }
    for (let q = 0; q < queue.length; q++) for (const n of cells.neighbours[queue[q]]) if (cells.owner[n] === side && depth[n] < 0) { depth[n] = depth[queue[q]] + 1; queue.push(n); }
    return depth;
}

// The nearest hex to a unit's that `fits`, through its side's land (or any land, when it stands on the enemy's), within `reach` hexes.
function nearestHex(start, side, fits, any, reach = Infinity) {
    const hops = new Map([[start, 0]]), queue = [start];
    for (let q = 0; q < queue.length && q < 8000; q++) {
        const at = queue[q];
        if (fits(at)) return at;
        if (hops.get(at) >= reach) continue;
        for (const n of cells.neighbours[at]) if (!hops.has(n) && (any || cells.owner[n] === side)) { hops.set(n, hops.get(at) + 1); queue.push(n); }
    }
    return -1;
}

// What a side should guard, most important first: depots, capitals and key ports, ports, airfields and major cities, other cities.
function garrisonPlaces(side) {
    const out = [], put = (lat, lon, rank) => { const c = cellAt(lat, lon); if (c >= 0 && cells.owner[c] === side) out.push({ c, rank }); };
    for (const d of depots().filter(x => x.side === side)) out.push({ c: d.cell, rank: 0 });
    for (const k of cityList) put(k.lat, k.lon, k.tier === 'capital' || k.weight >= 4 ? 1 : k.tier === 'major' || k.weight >= 2 ? 3 : 4);
    for (const b of C.bases) put(b.lat, b.lon, b.weight === 'key' ? 1 : b.kind === 'AirBase' ? 3 : 2);
    const seen = new Set();
    return out.sort((a, b) => a.rank - b.rank).filter(p => !seen.has(p.c) && seen.add(p.c));
}

const GARRISON_SHARE = 0.3, UNIT_REACH = 20;

// Every side's units, always counted from where the campaign starts them, so deploying twice gives the same. A unit goes no further than UNIT_REACH
// hexes over its side's land: Italians stay in Italy, Greeks in Greece. Up to GARRISON_SHARE of those with a front in reach, and all of those without,
// guard what matters nearest them, in their own country where they can; the rest hold the front, spread along it before they thicken it; a unit with
// nothing to do goes back to its start. One undo step.
function deployUnits() {
    const before = [];
    let moved = 0, guards = 0, line = 0, left = 0;
    const put = (d, c) => {
        if (c < 0 || unitCell(d) === c) return;
        before.push([d, d.at]);
        d.at = [cells.centres[c * 2], cells.centres[c * 2 + 1]];
        moved++;
    };
    const reachOf = (start, side) => {
        const hops = new Map([[start, 0]]), order = [start];
        for (let q = 0; q < order.length; q++) {
            if (hops.get(order[q]) >= UNIT_REACH) continue;
            for (const n of cells.neighbours[order[q]]) if (cells.owner[n] === side && !hops.has(n)) { hops.set(n, hops.get(order[q]) + 1); order.push(n); }
        }
        return { hops, order };
    };
    for (const side of C.sides.map(s => s.id)) {
        const depth = behindFront(side), taken = new Set();
        const units = placed().filter(d => d.side === side).map(d => {
            // (A unit on no hex at all, start or now, stays out of it: there is nowhere to walk from.)
            const start = orig.divisions[d._key]?.at || d.at, home = unitCell({ at: start }), walkFrom = home >= 0 ? home : unitCell(d);
            const from = home >= 0 && cells.owner[home] === side ? home : walkFrom < 0 ? -1 : nearestHex(walkFrom, side, c => cells.owner[c] === side, true);
            return { d, home: from, start };
        }).filter(u => u.home >= 0);
        for (const u of units) { const r = reachOf(u.home, side); u.reach = r; u.front = r.order.some(c => depth[c] === 0); }
        const free = () => units.filter(u => !u.done);
        const guard = (place, pool) => {
            let best = null, far = 1e9;
            for (const u of pool) {
                if (!u.reach.hops.has(place.c)) continue;
                const away = u.reach.hops.get(place.c) * (cells.country[u.home] === cells.country[place.c] ? 1 : 3);
                if (away < far) { far = away; best = u; }
            }
            if (!best) return false;
            best.done = true; taken.add(place.c); put(best.d, place.c); guards++;
            return true;
        };
        const places = garrisonPlaces(side).filter(p => depth[p.c] !== 0);
        for (const p of places) guard(p, free().filter(u => !u.front));
        let budget = Math.ceil(free().filter(u => u.front).length * GARRISON_SHARE);
        for (const p of places) {
            if (taken.has(p.c)) continue;
            if (budget <= 0) break;
            if (guard(p, free().filter(u => u.front))) budget--;
        }
        const spaced = c => depth[c] === 0 && !taken.has(c) && !cells.neighbours[c].some(n => taken.has(n));
        const anyFront = c => depth[c] === 0 && !taken.has(c);
        const second = c => depth[c] === 1 && !taken.has(c);
        for (const fits of [spaced, anyFront, second]) {
            for (const u of free().filter(x => x.front).sort((a, b) => depth[a.home] - depth[b.home])) {
                const c = u.reach.order.find(fits);
                if (c === undefined) continue;
                u.done = true; taken.add(c); put(u.d, c); line++;
            }
        }
        for (const u of free()) {
            left++;
            const c = u.reach.order.find(n => !taken.has(n)) ?? u.home;
            taken.add(c); put(u.d, c);
        }
    }
    if (before.length) undoStack.push(() => { for (const [d, at] of before) d.at = at; });
    refresh();
    return { moved, guards, line, left };
}

// After the land changed hands: a unit on ground just lost, or one that held the front and no longer does, goes to the nearest free hex of its side's front
// within UNIT_REACH hexes. One overrun with no front in reach falls back to the nearest ground its side holds; a garrison left behind by the front stays on
// guard; a unit standing on enemy ground the stroke never touched is the designer's business. `wasFront`, the units on the front before; `changed`, the hexes
// that changed hands. Returns what it moved, for the change's undo step.
const unitsOnFront = () => new Set(placed().filter(d => { const c = unitCell(d); return c >= 0 && isFront(c, d.side); }));

function followFront(wasFront, changed) {
    const before = [], taken = new Set(placed().map(unitCell)), guards = new Map();
    const guarded = side => { if (!guards.has(side)) guards.set(side, new Set(garrisonPlaces(side).map(p => p.c))); return guards.get(side); };
    for (const d of placed()) {
        const c = unitCell(d);
        if (c < 0) continue;
        const lost = cells.owner[c] !== d.side && changed.has(c);
        if (!lost && !(wasFront.has(d) && cells.owner[c] === d.side && !isFront(c, d.side) && !guarded(d.side).has(c))) continue;
        let to = nearestHex(c, d.side, n => isFront(n, d.side) && !taken.has(n), lost, UNIT_REACH);
        if (to < 0 && lost) to = nearestHex(c, d.side, n => cells.owner[n] === d.side && !taken.has(n), true);
        if (to < 0) continue;
        taken.delete(c); taken.add(to);
        before.push([d, d.at]);
        d.at = [cells.centres[to * 2], cells.centres[to * 2 + 1]];
    }
    return before;
}

// After the front moved: the units behind it come up to man the new line, for both sides. Each empty stretch of front near `changed` (hex indices; every
// front when left out) takes the nearest unit within FILL_REACH hexes, every other hex; a unit on a depot, port, airfield or city stays on guard.
const FILL_REACH = 12;

function fillFront(changed) {
    const moved = [];
    const near = changed ? new Set() : null;
    if (changed) {
        let ring = [...changed];
        for (let step = 0; step < 4; step++) {
            const next = [];
            for (const c of ring) for (const n of cells.neighbours[c]) if (!near.has(n)) { near.add(n); next.push(n); }
            ring = next;
        }
        for (const c of changed) near.add(c);
    }
    for (const side of C.sides.map(s => s.id)) {
        const depth = behindFront(side), guarded = new Set(garrisonPlaces(side).map(p => p.c));
        // (Each hex's units, all of them: a stack gives up one, and a garrison keeps one on guard.)
        const byHex = new Map();
        for (const d of placed()) if (d.side === side) { const c = unitCell(d); if (!byHex.has(c)) byHex.set(c, []); byHex.get(c).push(d); }
        const line = [];
        for (let i = 0; i < cells.n; i++) if (depth[i] === 0 && (!near || near.has(i))) line.push(i);
        for (const hex of line) {
            if (byHex.has(hex) || cells.neighbours[hex].some(n => depth[n] === 0 && byHex.has(n))) continue;
            const hops = new Map([[hex, 0]]), queue = [hex];
            for (let q = 0; q < queue.length; q++) {
                const c = queue[q], units = byHex.get(c);
                if (units && depth[c] > 0 && (!guarded.has(c) || units.length > 1)) {
                    const d = units.pop();
                    moved.push([d, d.at]);
                    d.at = [cells.centres[hex * 2], cells.centres[hex * 2 + 1]];
                    if (!units.length) byHex.delete(c);
                    byHex.set(hex, [d]);
                    break;
                }
                if (hops.get(c) >= FILL_REACH) continue;
                for (const n of cells.neighbours[c]) if (cells.owner[n] === side && !hops.has(n)) { hops.set(n, hops.get(c) + 1); queue.push(n); }
            }
        }
    }
    return moved;
}

// The depots, worked out from the land and the rail: each stands within DEPOT_REACH hexes of its side's rail or a port, behind the front, and no two within
// twice DEPOT_FEED hexes of each other over their side's land, so their areas never overlap; a hex draws on its nearest depot only, up to DEPOT_FEED hexes,
// with less supply the further it is.
const DEPOT_REACH = 4, DEPOT_FEED = 8;
// (What the depots are worked out from: who holds the land, the track and the ports.)
const depotInputs = () => `${ownerStamp}|${JSON.stringify(links())}|${(war()?.rail?.nodes || []).map(n => `${n.lat},${n.lon}`).join()}|${C.bases.filter(b => b.kind !== 'AirBase').map(b => `${b.lat},${b.lon}`).join()}`;
let depotKey = '', depotList = [], depotFed = null, supplyPicture = null, ownerStamp = 0;

function depots() {
    if (!cells) return [];
    const key = depotInputs();
    if (key === depotKey) return depotList;
    depotKey = key; depotList = [];
    depotFed = new Int8Array(cells.n).fill(-1);
    const feedOwner = new Array(cells.n).fill(null), ports = new Set(C.bases.filter(b => b.kind !== 'AirBase').map(b => cellAt(b.lat, b.lon)).filter(c => c >= 0));
    for (const side of C.sides.map(s => s.id)) {
        // (How far each of the side's hexes is from its own rail or a port.)
        const toRail = new Int8Array(cells.n).fill(-1), queue = [];
        for (let i = 0; i < cells.n; i++) if (cells.owner[i] === side && (railHexes().has(i) || ports.has(i))) { toRail[i] = 0; queue.push(i); }
        for (let q = 0; q < queue.length; q++) {
            if (toRail[queue[q]] >= DEPOT_REACH) continue;
            for (const n of cells.neighbours[queue[q]]) if (cells.owner[n] === side && toRail[n] < 0) { toRail[n] = toRail[queue[q]] + 1; queue.push(n); }
        }
        const within = (start, hexes) => {
            const dist = new Map([[start, 0]]), order = [start];
            for (let q = 0; q < order.length; q++) {
                if (dist.get(order[q]) >= hexes) continue;
                for (const n of cells.neighbours[order[q]]) if (cells.owner[n] === side && !dist.has(n)) { dist.set(n, dist.get(order[q]) + 1); order.push(n); }
            }
            return dist;
        };
        const depth = behindFront(side), mine = [], wanting = new Set(), tooNear = new Set();
        for (let i = 0; i < cells.n; i++) if (depth[i] === 0) wanting.add(i);
        for (const f of [...wanting]) {
            if (!wanting.has(f)) continue;
            let bestCell = -1, bestScore = 0;
            for (const [c, d] of within(f, DEPOT_FEED)) {
                if (toRail[c] < 0 || depth[c] < 1 || tooNear.has(c)) continue;
                let score = 0;
                for (const [n] of within(c, DEPOT_FEED)) if (wanting.has(n)) score++;
                score = score * 10 - d - toRail[c];
                if (score > bestScore) { bestScore = score; bestCell = c; }
            }
            wanting.delete(f);
            if (bestCell < 0) continue;
            mine.push(bestCell);
            for (const [n] of within(bestCell, DEPOT_FEED)) wanting.delete(n);
            for (const [n] of within(bestCell, DEPOT_FEED * 2)) tooNear.add(n);
        }
        // (Each hex draws on its nearest depot alone.)
        const feed = [...mine];
        for (const c of mine) { depotFed[c] = 0; feedOwner[c] = c; }
        for (let q = 0; q < feed.length; q++) {
            if (depotFed[feed[q]] >= DEPOT_FEED) continue;
            for (const n of cells.neighbours[feed[q]]) if (cells.owner[n] === side && depotFed[n] < 0) { depotFed[n] = depotFed[feed[q]] + 1; feed.push(n); }
        }
        for (const c of mine) depotList.push({ side, cell: c, lat: cells.centres[c * 2], lon: cells.centres[c * 2 + 1], fromRail: toRail[c] });
    }
    supplyPicture = null;
    return depotList;
}

// Supply as a picture: green fading with the hexes from the depot.
function supplyLayer() {
    depots();
    if (supplyPicture) return supplyPicture;
    supplyPicture = document.createElement('canvas');
    supplyPicture.width = cells.w; supplyPicture.height = cells.h;
    const g = supplyPicture.getContext('2d'), image = g.createImageData(cells.w, cells.h);
    for (let i = 0; i < cells.n; i++) {
        if (depotFed[i] < 0) continue;
        const alpha = 25 + 75 * (DEPOT_FEED + 1 - depotFed[i]) / (DEPOT_FEED + 1), rgb = RGB[cells.owner[i]] || [255, 255, 255];
        for (let k = cells.starts[i + 1]; k < cells.starts[i + 2]; k++) {
            const at = cells.pixels[k] * 4;
            image.data[at] = rgb[0]; image.data[at + 1] = rgb[1]; image.data[at + 2] = rgb[2]; image.data[at + 3] = alpha;
        }
    }
    g.putImageData(image, 0, 0);
    return supplyPicture;
}

function placeNew(g) {
    if (mode === 'base') {
        const name = unique('New base', n => C.bases.some(b => b.name === n)), id = unique('new_base', i => C.bases.some(b => b.id === i));
        // (The side whose land it is on, and that country's nation when it has one.)
        const c = cellAt(g.lat, g.lon), owner = c >= 0 ? cells.owner[c] : null, side = C.sides.some(s => s.id === owner) ? owner : C.sides[0].id;
        const nations = C.sides.find(s => s.id === side).nations || [], country = c >= 0 ? cells.countries[cells.country[c]] : null, nation = nations.includes(country) ? country : nations[0];
        if (!insideBounds(g.lat, g.lon)) return say(OUTSIDE);
        const item = { id, name, side, nation, kind: 'NavalBase', weight: 'minor', lat: round(g.lat), lon: round(g.lon), income: 1, _new: true };
        setMode('base'); add('bases', item); select('base', item);
    } else if (mode === 'division') {
        const c = cellAt(g.lat, g.lon);
        if (c < 0) return say('Click land in the war: not the sea or neutral ground.');
        // (Its nation, type and corps from the nearest unit of its side: the likeliest, and all three are to hand in the panel.)
        const side = cells.owner[c], [px, py] = toScreen(g.lat, g.lon);
        const near = nearest(placed().filter(d => d.side === side), d => d.at, px, py, 1e9);
        const name = unique('New division', n => divisions.some(d => d.name === n));
        const item = { name, side, nation: near?.nation || C.sides.find(s => s.id === side)?.nations?.[0], type: near?.type || 'infantry', corps: near?.corps, strength: 100, at: [cells.centres[c * 2], cells.centres[c * 2 + 1]], _key: name, _new: true };
        setMode('division'); add('divisions', item); select('division', item);
    }
}

const crossingOf = (a, b) => (war()?.rail?.crossings || []).find(c => (c.a === a && c.b === b) || (c.a === b && c.b === a));

function railClick(x, y, g) {
    // (A click on a node, or in a hex that has one, uses it; on a key city, makes its station, of the waypoint there if there is one; anywhere else, a waypoint.
    // One click is one undo step.)
    const base = undoStack.length, c = cellAt(g.lat, g.lon);
    let n = nearestNode(x, y, 10) || (c >= 0 ? war().rail.nodes.find(m => nodeCell(m) === c) : null);
    const city = !n || n.bend ? nearest(keyCities(), k => [k.lat, k.lon], x, y, 12) : null;
    if (city && (!n || cellAt(city.lat, city.lon) === nodeCell(n))) {
        try { n = addStation(city.name, city.lat, city.lon); } catch (error) { return say(error.message); }
    }
    if (!n) {
        if (c < 0) return say('Track runs on land in the war: not the sea or neutral ground.');
        const id = unique('bend', i => node(i));
        const country = cells.countries[cells.country[c]], theatre = lineFrom?.theatre || war().rail.nodes[0]?.theatre;
        n = { id, name: 'Waypoint', lat: cells.centres[c * 2], lon: cells.centres[c * 2 + 1], tags: [], bend: true, country, theatre, _new: true };
        add('railNodes', n);
    }
    const crossing = lineFrom && crossingOf(lineFrom.id, n.id);
    if (crossing) say(`${lineFrom.name} and ${n.name} are already joined by ${crossing.name}.`);
    else if (lineFrom && lineFrom !== n && !links().some(l => l.includes(lineFrom.id) && l.includes(n.id))) toggleLink(lineFrom.id, n.id);
    oneStep(base);
    lineFrom = n;
    redraw();
}

canvas.addEventListener('contextmenu', ev => ev.preventDefault());

function endStroke() {
    const before = stroke.before, wasFront = stroke.wasFront;
    stroke = null;
    if (!before.size) return;
    const changed = [...before.keys()], movedUnits = [...followFront(wasFront, new Set(changed)), ...fillFront(changed)];
    undoStack.push(() => {
        for (const [d, at] of [...movedUnits].reverse()) d.at = at;
        setOwners([...before].map(([i, [side]]) => [i, side]));
        for (const [i, [, paint]] of before) paint === undefined ? delete cells.painted[cells.ids[i]] : cells.painted[cells.ids[i]] = paint;
    });
    refresh();
}

// Esc in mid-stroke: the land goes back as it was.
function cancelStroke() {
    const before = stroke.before;
    stroke = null;
    setOwners([...before].map(([i, [side]]) => [i, side]));
    for (const [i, [, paint]] of before) paint === undefined ? delete cells.painted[cells.ids[i]] : cells.painted[cells.ids[i]] = paint;
    refresh();
}

// The button is up, or the pointer gone, with no pointerup seen: nothing stays held. A stroke keeps what it painted; a drag drops nothing.
function letGo() {
    if (stroke) endStroke();
    pan = null; drag = null; target = null;
    $('ghost').style.display = 'none';
    redraw();
}

canvas.addEventListener('pointerdown', ev => {
    if (!ready) return;
    try { canvas.setPointerCapture(ev.pointerId); } catch { /* the pointer is gone already */ }
    const [x, y] = point(ev), g = toGeo(x, y);
    if (ev.button === 2 || ev.button === 1) { pan = { x: ev.clientX, y: ev.clientY, moved: true }; return; }
    if (ev.button !== 0) return;
    if (mode && mode !== 'note' && !canEdit()) return;
    if (mode === 'station') {
        const city = nearest(keyCities(), c => [c.lat, c.lon], x, y, 12), name = city?.name || prompt('Name of the new node')?.trim();
        if (!name) return;
        const at = city || g;
        try { const made = addStation(name, at.lat, at.lon); setMode('station'); select('rail', made); } catch (error) { say(error.message); }
        return;
    }
    if (mode === 'base' || mode === 'division') return placeNew(g);
    if (mode === 'note') return noteAt(x, y, g);
    if (mode === 'line') return railClick(x, y, g);
    if (mode === 'erase') { const line = lineAt(x, y); if (line) eraseLine(line); else say('No line here.'); return; }
    if (tab === 'front' && cells) {
        if (!canEdit()) return;
        stroke = { before: new Map(), wasFront: unitsOnFront() };
        return paintAt(g.lat, g.lon);
    }
    const h = hit(x, y);
    if (h) startDrag(ev, h.type, h.obj, false);
    else pan = { x: ev.clientX, y: ev.clientY, moved: false };
});

addEventListener('pointercancel', () => { if (ready) letGo(); });
addEventListener('blur', () => { if (ready) letGo(); });

addEventListener('pointermove', ev => {
    if (!ready) return;
    if (ev.buttons === 0 && (stroke || pan || drag)) letGo();
    if (pan) {
        pan.moved ||= Math.hypot(ev.clientX - pan.x, ev.clientY - pan.y) > 1;
        view.x += ev.clientX - pan.x; view.y += ev.clientY - pan.y;
        pan.x = ev.clientX; pan.y = ev.clientY;
        return redraw();
    }
    const over = overMap(ev);
    if (over) {
        const p = point(ev), g = toGeo(...p), c = cellAt(g.lat, g.lon);
        mouse = p;
        $('pos').textContent = `${g.lat.toFixed(2)}, ${g.lon.toFixed(2)}` + (c >= 0 ? ` · ${cells.countries[cells.country[c]]}, cell ${cells.ids[c]}` : '');
        if (stroke) paintAt(g.lat, g.lon);
        if (tab === 'front' || lineFrom || mode === 'erase') redraw();
    }
    if (drag) {
        drag.moved ||= Math.hypot(ev.clientX - drag.x, ev.clientY - drag.y) > 3;
        if (!drag.moved) return;
        const ghost = $('ghost');
        ghost.style.display = 'block'; ghost.textContent = drag.obj.name;
        ghost.style.left = ev.clientX + 12 + 'px'; ghost.style.top = ev.clientY + 8 + 'px';
        target = drag.type === 'force' && over ? dockFor(drag.obj, ...point(ev)) : null;
        redraw();
    }
});

addEventListener('pointerup', ev => {
    if (!ready) return;
    if (stroke) return endStroke();
    if (pan) {
        if (!pan.moved) select(null, null);
        pan = null;
        return;
    }
    if (!drag) return;
    const d = drag;
    drag = null; target = null;
    $('ghost').style.display = 'none';
    if (!d.moved) return select(d.type, d.obj, d.fromList);
    if (!overMap(ev) || !canEdit()) return redraw();
    say('');
    const [x, y] = point(ev), g = toGeo(x, y);
    selected = { type: d.type, obj: d.obj };
    if (d.type === 'base') moveBase(d.obj, g.lat, g.lon);
    else if (d.type === 'force') dropForce(d.obj, g.lat, g.lon, dockFor(d.obj, x, y) || (nearestBase(x, y, 14)?.side !== d.obj.side ? nearestBase(x, y, 14) : null));
    else if (d.type === 'division') dropDivision(d.obj, g.lat, g.lon);
    else if (d.type === 'fleet') {
        const b = nearestBase(x, y, 14);
        if (b && b.side === d.obj.side && b.kind !== 'AirBase') change(d.obj, f => { f.base = b.id; }); else say('Drop a fleet on a port of its side to make it the fleet base.');
    } else if (d.type === 'rail') {
        const c = cellAt(g.lat, g.lon);
        if (c < 0) say('Stations stand on land in the war: not the sea or neutral ground.');
        else if (war().rail.nodes.some(m => m !== d.obj && nodeCell(m) === c)) say('That hex already has a node: one node a hex.');
        else change(d.obj, o => { const [lat, lon] = o.bend ? [cells.centres[c * 2], cells.centres[c * 2 + 1]] : placeInHex(c, o) || [round(g.lat), round(g.lon)]; o.lat = lat; o.lon = lon; });
    }
    refresh();
});

canvas.addEventListener('pointerleave', () => { mouse = null; redraw(); });

canvas.addEventListener('wheel', ev => {
    ev.preventDefault();
    if (!ready) return;
    const [x, y] = point(ev), r = canvas.getBoundingClientRect();
    const least = Math.min(r.width / coast.width, r.height / coast.height);
    const s = Math.min(8, Math.max(least, view.s * Math.exp(-ev.deltaY * 0.0015)));
    view.x = x - (x - view.x) * s / view.s; view.y = y - (y - view.y) * s / view.s; view.s = s;
    redraw();
}, { passive: false });

addEventListener('keydown', ev => {
    if (!ready) return;
    const typing = () => { const e = document.activeElement; return e.tagName === 'SELECT' || (e.tagName === 'INPUT' && !['checkbox', 'range'].includes(e.type)); };
    if (ev.ctrlKey && ev.key.toLowerCase() === 's') { ev.preventDefault(); if (!$('quicksave').disabled) quicksave(); }
    if (ev.ctrlKey && ev.key.toLowerCase() === 'z' && !typing()) { ev.preventDefault(); undo(); }
    if (ev.key === 'Delete' && selected?.type === 'rail' && !typing()) remove('railNodes', selected.obj);
    if (ev.key === 'Escape') {
        if (stroke) cancelStroke();
        drag = null; pan = null; target = null; $('ghost').style.display = 'none';
        if (mode) { mode = null; lineFrom = null; canvas.style.cursor = ''; say(''); refresh(); }
        redraw();
    }
});
addEventListener('resize', () => { if (coast) { size(); redraw(); } });

// --- Start ---------------------------------------------------------------------------------------------------------------------------

$('undo').onclick = undo;
$('noteButton').onclick = () => setMode('note', 'Click the map to pin a note for an agent, click a note to remove it.');
$('reset').onclick = () => {
    if (!confirm('Discard every change on this page? The quicksave stays.')) return;
    open(data.id);
};
$('export').onclick = exportEdit;
$('quicksave').onclick = () => quicksave();
$('quickload').onclick = () => quickload();
$('import').onclick = () => $('importFile').click();
$('importFile').onchange = async ev => {
    const file = ev.target.files[0];
    ev.target.value = '';
    if (!file || !ready) return;
    let e;
    try { e = JSON.parse(await file.text()); } catch { return say('That file is not an edit.'); }
    loadEdit(e, file.name || 'that file');
};
$('campaign').onchange = ev => {
    if (!leaveUnsaved()) { ev.target.value = data.id; return; }
    open(ev.target.value);
};
for (const [id, name] of [['tabFleets', 'fleets'], ['tabForces', 'forces'], ['tabBases', 'bases'], ['tabLand', 'land'], ['tabRail', 'rail'], ['tabFront', 'front']]) $(id).onclick = () => setTab(name);
$('search').oninput = () => { if (ready) list(); };
for (const id of ['showBases', 'showFleets', 'showForces', 'showLand', 'showRail', 'showSides', 'showCities', 'showDepots', 'showGrid', 'showSectors', 'showNames', 'showBorders']) $(id).onchange = redraw;

addEventListener('DOMContentLoaded', start);

function start() {
    if (!window.DCM_CAMPAIGNS?.length) return say('No campaign data: run tools/EditorExport.');
    $('campaign').append(...window.DCM_CAMPAIGNS.map(c => element('option', { value: c.id, textContent: c.draft ? `${c.name} (draft)` : c.name })));
    let last = null;
    try { last = localStorage.getItem('dcm-editor-last'); } catch { /* the page works without it */ }
    if (window.DCM_CAMPAIGNS.some(c => c.id === last)) $('campaign').value = last;
    open($('campaign').value);
}
