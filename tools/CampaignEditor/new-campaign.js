'use strict';
// The New campaign box. An empty map takes a name, a date, an area drawn on the world map and two sides with their nations; a copy takes a name and a date, and keeps the
// map of the campaign it copies unless an area is drawn. Hexes can't be made in a browser, so Create leaves a request (drafts/requests, or a file to save when the page
// has no server) and new-campaign.ps1 is run, which bakes the draft and lists it in the campaign selector.

const newBox = { el: {}, nations: new Map(), box: null, view: { s: 1, x: 0, y: 0 }, drag: null, image: null };
const AREA_LEAST = 3, AREA_SNAP = 0.5;

const slugOf = name => name.trim().toLowerCase().normalize('NFD').replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '');

function worldXY(lat, lon) {
    const W = window.DCM_WORLD, v = newBox.view;
    return [(lon - W.lonMin) * W.pixelsPerDegree * v.s + v.x, (mercator(W.latMax) - mercator(lat)) * W.pixelsPerDegree * v.s + v.y];
}

function worldGeo(x, y) {
    const W = window.DCM_WORLD, v = newBox.view, my = mercator(W.latMax) - (y - v.y) / (W.pixelsPerDegree * v.s);
    return { lat: (2 * Math.atan(Math.exp(my * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI, lon: W.lonMin + (x - v.x) / (W.pixelsPerDegree * v.s) };
}

function worldDraw() {
    const { canvas: c, image } = newBox, W = window.DCM_WORLD, r = c.getBoundingClientRect(), dpr = devicePixelRatio || 1;
    if (!r.width) return;
    if (c.width !== Math.round(r.width * dpr) || c.height !== Math.round(r.height * dpr)) { c.width = Math.round(r.width * dpr); c.height = Math.round(r.height * dpr); }
    const g = c.getContext('2d'), v = newBox.view;
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.fillStyle = '#162a3c'; g.fillRect(0, 0, r.width, r.height);
    g.imageSmoothingEnabled = v.s < 2;
    if (image) g.drawImage(image, v.x, v.y, W.width * v.s, W.height * v.s);
    const b = newBox.box;
    if (!b) return;
    const [x0, y0] = worldXY(b.latMax, b.lonMin), [x1, y1] = worldXY(b.latMin, b.lonMax);
    g.fillStyle = '#e0a93b33'; g.fillRect(x0, y0, x1 - x0, y1 - y0);
    g.strokeStyle = '#e0a93b'; g.lineWidth = 2; g.strokeRect(x0, y0, x1 - x0, y1 - y0);
}

function worldFit() {
    const W = window.DCM_WORLD, r = newBox.canvas.getBoundingClientRect(), s = Math.min(r.width / W.width, r.height / W.height);
    newBox.view = { s, x: (r.width - W.width * s) / 2, y: (r.height - W.height * s) / 2 };
}

// (Smaller than the window, the world stands in the middle of it.)
function clampWorld() {
    const W = window.DCM_WORLD, v = newBox.view, r = newBox.canvas.getBoundingClientRect();
    const hold = (at, size, room) => size <= room ? (room - size) / 2 : Math.min(0, Math.max(room - size, at));
    v.x = hold(v.x, W.width * v.s, r.width);
    v.y = hold(v.y, W.height * v.s, r.height);
}

const snap = v => Math.round(v / AREA_SNAP) * AREA_SNAP;

function areaFrom(a, b) {
    const W = window.DCM_WORLD, lat = v => Math.min(W.latMax, Math.max(W.latMin, snap(v))), lon = v => Math.min(W.lonMax, Math.max(W.lonMin, snap(v)));
    return { latMin: Math.min(lat(a.lat), lat(b.lat)), latMax: Math.max(lat(a.lat), lat(b.lat)), lonMin: Math.min(lon(a.lon), lon(b.lon)), lonMax: Math.max(lon(a.lon), lon(b.lon)) };
}

function showArea() {
    const b = newBox.box, copy = !!newBox.el.from.value;
    if (!b) { newBox.el.area.textContent = copy ? 'Keeps the map of the campaign it copies. Draw on the map to change the area.' : 'Drag on the map to draw the area.'; return; }
    const km = (b.lonMax - b.lonMin) * 111 * Math.cos((b.latMin + b.latMax) * Math.PI / 360), high = (b.latMax - b.latMin) * 111;
    newBox.el.area.textContent = `${b.latMin} to ${b.latMax} N, ${b.lonMin} to ${b.lonMax} E: about ${Math.round(km)} by ${Math.round(high)} km.`;
}

const sideName = i => newBox.el.sides[i].value.trim() || `Side ${i + 1}`;

// Each country one row, with a button per side; those on a side first, then the rest alphabetically.
function nationRows() {
    const q = newBox.el.filter.value.trim().toLowerCase(), all = window.DCM_WORLD.countries, side = newBox.nations;
    const shown = all.filter(c => side.has(c) || c.toLowerCase().includes(q)).sort((a, b) => Number(side.has(b)) - Number(side.has(a)) || a.localeCompare(b));
    newBox.el.nations.replaceChildren(...shown.map(c => {
        const row = element('div', { className: 'nation' + (side.has(c) ? ' on' : '') }, element('span', { textContent: c }));
        for (const i of [0, 1]) row.append(element('button', { textContent: sideName(i), className: side.get(c) === i ? 'on' : '', onclick: () => { side.get(c) === i ? side.delete(c) : side.set(c, i); nationRows(); } }));
        return row;
    }));
}

function showFrom() {
    const copy = !!newBox.el.from.value;
    newBox.el.emptyOnly.hidden = copy;
    showArea();
}

function openNewBox() {
    if (!window.DCM_WORLD) return say('No world map: run tools/EditorExport --world.');
    const e = newBox.el;
    e.from.replaceChildren(element('option', { value: '', textContent: 'Empty map' }), ...window.DCM_CAMPAIGNS.map(c => element('option', { value: c.id, textContent: `Copy of ${c.name}` })));
    e.name.value = ''; e.date.value = '1985-06-01'; e.sides[0].value = ''; e.sides[1].value = ''; e.filter.value = '';
    newBox.nations.clear(); newBox.box = null; e.message.textContent = ''; e.create.disabled = false;
    $('newBox').hidden = false;
    worldFit(); showFrom(); nationRows(); worldDraw();
    e.name.focus();
}

function newRequest() {
    const name = newBox.el.name.value.trim(), folder = slugOf(name), from = newBox.el.from.value || null, start = newBox.el.date.value, b = newBox.box;
    if (!name) throw new Error('Give it a name.');
    if (/[;#[\]]|\/\//.test(name)) throw new Error('A name can\'t have ; # // [ or ].');
    if (!folder) throw new Error('The name needs some Latin letters or digits: it also names the campaign\'s folder.');
    if (window.DCM_CAMPAIGNS.some(c => c.id === folder || c.name === name)) throw new Error(`A campaign called that already exists: ${name}.`);
    if (!start) throw new Error('Give it a start date.');
    if (+start.slice(0, 4) < 1900) throw new Error('That start date is too early.');
    if (b && (b.latMax - b.latMin < AREA_LEAST || b.lonMax - b.lonMin < AREA_LEAST)) throw new Error(`The area must be at least ${AREA_LEAST} degrees each way.`);
    if (from) return { folder, name, start, from, bounds: b, sides: [] };
    if (!b) throw new Error('Draw the area on the map.');
    const sides = [0, 1].map(i => ({ name: newBox.el.sides[i].value.trim(), countries: [...newBox.nations].filter(([, side]) => side === i).map(([c]) => c).sort() }));
    if (sides.some(s => !s.name)) throw new Error('Name both sides.');
    if (sides[0].name === sides[1].name) throw new Error('The two sides need different names.');
    if (sides.some(s => !s.countries.length)) throw new Error('Each side needs a nation.');
    return { folder, name, start, from: null, bounds: b, sides };
}

async function createCampaign() {
    const e = newBox.el;
    let request;
    try { request = newRequest(); } catch (error) { e.message.textContent = error.message; return; }
    const text = JSON.stringify(request);
    let sent = false;
    try { sent = (await fetch('/api/new', { method: 'POST', body: text })).ok; } catch { /* no server: the file below */ }
    if (!sent) download(`dcm_new_${request.folder}.json`, text);
    e.create.disabled = true;
    e.message.textContent = sent
        ? `Ready. Run new-campaign.ps1 (or ask your agent to) to bake "${request.name}". When it is done, reload this page and it is in the campaign list.`
        : `The page has no server, so the request was saved as a file. Run new-campaign.ps1 -Request on it (or ask your agent to) to bake "${request.name}".`;
}

function startNewBox() {
    const e = newBox.el;
    for (const id of ['from', 'name', 'date', 'filter', 'nations', 'area', 'message', 'create', 'emptyOnly']) e[id] = $(`new-${id}`);
    e.sides = [$('new-side0'), $('new-side1')];
    const c = newBox.canvas = $('new-world');
    if (window.DCM_WORLD) {
        const image = new Image();
        image.onload = () => { newBox.image = image; worldDraw(); };
        image.src = window.DCM_WORLD.picture;
    }
    $('newCampaign').onclick = openNewBox;
    $('new-cancel').onclick = () => { $('newBox').hidden = true; };
    e.create.onclick = createCampaign;
    e.from.onchange = showFrom;
    e.filter.oninput = nationRows;
    for (const side of e.sides) side.oninput = nationRows;
    addEventListener('keydown', ev => { if (ev.key === 'Escape' && !$('newBox').hidden) $('newBox').hidden = true; });
    addEventListener('resize', () => { if (!$('newBox').hidden) { worldFit(); worldDraw(); } });
    const at = ev => { const r = c.getBoundingClientRect(); return [ev.clientX - r.left, ev.clientY - r.top]; };
    c.oncontextmenu = ev => ev.preventDefault();
    c.onpointerdown = ev => {
        c.setPointerCapture(ev.pointerId);
        const [x, y] = at(ev);
        newBox.drag = ev.button === 0 ? { from: worldGeo(x, y) } : { pan: [x, y] };
    };
    c.onpointermove = ev => {
        const d = newBox.drag, [x, y] = at(ev);
        if (!d) return;
        if (d.pan) { newBox.view.x += x - d.pan[0]; newBox.view.y += y - d.pan[1]; d.pan = [x, y]; clampWorld(); }
        else { newBox.box = areaFrom(d.from, worldGeo(x, y)); showArea(); }
        worldDraw();
    };
    c.onpointerup = () => { newBox.drag = null; };
    c.onpointercancel = () => { newBox.drag = null; };
    c.onwheel = ev => {
        ev.preventDefault();
        const [x, y] = at(ev), v = newBox.view, r = c.getBoundingClientRect();
        const least = Math.min(r.width / window.DCM_WORLD.width, r.height / window.DCM_WORLD.height);
        const s = Math.min(least * 12, Math.max(least, v.s * (ev.deltaY < 0 ? 1.25 : 0.8)));
        v.x = x - (x - v.x) * s / v.s; v.y = y - (y - v.y) * s / v.s; v.s = s;
        clampWorld(); worldDraw();
    };
}

addEventListener('DOMContentLoaded', startNewBox);
