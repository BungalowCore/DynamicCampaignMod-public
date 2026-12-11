'use strict';
// Working on the editor with an agent: while the page is served by serve.ps1 it tells the server what is open and selected, and runs the commands
// the agent sends. The agent's changes go through the same steps as a person's, so they show at once and undo the same way.
// Notes are pins on the map, from either of you. Opened from disk, none of this runs.

let notes = [], synced = '', linked = false;
const notesKey = () => `dcm-editor-notes-${data?.id}`;

function saveNotes() {
    try { localStorage.setItem(notesKey(), JSON.stringify(notes)); } catch { /* the page works without it */ }
}

function loadNotes() {
    try { notes = JSON.parse(localStorage.getItem(notesKey()) || '[]'); } catch { notes = []; }
}

function drawNotes() {
    ctx.font = '12px "Segoe UI",system-ui,sans-serif';
    for (const n of notes) {
        const [x, y] = toScreen(n.lat, n.lon), mine = n.from === 'you';
        ctx.fillStyle = mine ? '#7fd1a8' : '#e0a93b'; ctx.strokeStyle = '#0f1b26'; ctx.lineWidth = 1;
        ctx.beginPath(); ctx.moveTo(x, y); ctx.lineTo(x - 6, y - 12); ctx.lineTo(x + 6, y - 12); ctx.closePath(); ctx.fill(); ctx.stroke();
        const w = ctx.measureText(n.text).width;
        ctx.fillStyle = '#0f1b26dd'; ctx.fillRect(x + 8, y - 22, w + 10, 18);
        ctx.fillStyle = mine ? '#7fd1a8' : '#e0a93b'; ctx.fillText(n.text, x + 13, y - 9);
    }
}

function noteAt(x, y, g) {
    const hit = notes.findIndex(n => { const [nx, ny] = toScreen(n.lat, n.lon); return Math.hypot(nx - x, ny - y + 6) < 12; });
    if (hit >= 0) notes.splice(hit, 1);
    else {
        const text = prompt('Note for the agent');
        if (text) notes.push({ from: 'you', lat: round(g.lat), lon: round(g.lon), text });
    }
    saveNotes(); refresh();
}

function where(lat, lon) {
    const c = cellAt(lat, lon);
    return c < 0 ? { lat: round(lat), lon: round(lon) } : { lat: round(lat), lon: round(lon), cell: cells.ids[c], country: cells.countries[cells.country[c]], owner: cells.owner[c] };
}

function snapshot() {
    const o = selected?.obj, r = canvas.getBoundingClientRect();
    const at = o && (o.at || (o.lat !== undefined ? [o.lat, o.lon] : null));
    const centre = toGeo(r.width / 2, r.height / 2), corner = toGeo(0, 0), far = toGeo(r.width, r.height);
    const pointer = mouse ? toGeo(...mouse) : null;
    return {
        campaign: data.id, name: C.name, tab, mode,
        view: { lat: round(centre.lat), lon: round(centre.lon), zoom: Math.round(view.s * 100) / 100, north: round(corner.lat), south: round(far.lat), west: round(corner.lon), east: round(far.lon) },
        selected: o ? { kind: selected.type, name: o.name, id: o.id, side: o.side, base: o.base, ...(at ? where(...at) : {}) } : null,
        pointer: pointer ? where(pointer.lat, pointer.lon) : null,
        counts: $('counts').textContent, message: $('msg').textContent, changed: editCount(edit()), undoSteps: undoStack.length, notes, edit: edit(),
    };
}

// --- The agent's commands -------------------------------------------------------------------------------------------------------

let unitsPlaced = new Set();
const byName = name => { const all = divisions.filter(d => d.name.startsWith(name)); return all.length === 1 ? all[0] : divisions.find(d => d.name === name) || all[0] || null; };

const KINDS = {
    force: { list: () => C.forces, name: 'forces', keys: ['_key', 'name'] },
    fleet: { list: () => C.fleets || [], name: 'fleets', keys: ['id', 'name'] },
    base: { list: () => C.bases, name: 'bases', keys: ['id', 'name'] },
    unit: { list: () => divisions, name: 'divisions', keys: ['_key', 'name'] },
    corps: { list: () => war()?.corps || [], name: 'corps', keys: ['id', 'name'] },
    rail: { list: () => war()?.rail?.nodes || [], name: 'railNodes', keys: ['id', 'name'] },
    city: { list: () => cityList, name: 'cities', keys: ['name'] },
};

function pick(kind, name) {
    const list = KINDS[kind]?.list();
    if (!list) throw new Error(`No kind "${kind}": ${Object.keys(KINDS).join(', ')}.`);
    const exact = list.filter(i => KINDS[kind].keys.some(k => i[k] === name));
    if (exact.length === 1) return exact[0];
    const near = exact.length ? exact : list.filter(i => String(i.name).toLowerCase().includes(String(name).toLowerCase()));
    if (near.length === 1) return near[0];
    throw new Error(near.length ? `"${name}" matches ${near.length}: ${near.slice(0, 8).map(i => i.name).join('; ')}` : `No ${kind} "${name}".`);
}

function refused(step) {
    const before = undoStack.length;
    say('');
    step();
    if (undoStack.length === before) throw new Error($('msg').textContent || 'Refused.');
}

function inPolygon(lat, lon, polygon) {
    let inside = false;
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        const [ay, ax] = polygon[i], [by, bx] = polygon[j];
        if ((ay > lat) !== (by > lat) && lon < (bx - ax) * (lat - ay) / (by - ay) + ax) inside = !inside;
    }
    return inside;
}

function paintCells(side, chosen) {
    const before = [], changes = [], wasFront = unitsOnFront();
    for (const i of chosen) {
        const next = side === 'default' ? cells.base[i] : side;
        if (cells.owner[i] === next) continue;
        before.push([i, cells.owner[i], cells.painted[cells.ids[i]]]);
        changes.push([i, next]);
        if (side === 'default') delete cells.painted[cells.ids[i]]; else cells.painted[cells.ids[i]] = side;
    }
    setOwners(changes);
    const movedUnits = changes.length ? [...followFront(wasFront, new Set(changes.map(([i]) => i))), ...fillFront(changes.map(([i]) => i))] : [];
    if (changes.length) undoStack.push(() => {
        for (const [d, at] of [...movedUnits].reverse()) d.at = at;
        setOwners(before.map(([i, was]) => [i, was]));
        for (const [i, , paint] of before) paint === undefined ? delete cells.painted[cells.ids[i]] : cells.painted[cells.ids[i]] = paint;
    });
    return changes.length;
}

// A command can't answer the page's question before it leaves, so it doesn't leave: changes this page alone holds would go with it.
function stayWithWork() {
    if (unsavedWork()) throw new Error(`${C.name} has changes that are neither quicksaved nor exported. Quicksave or export them first.`);
}

const OPS = {
    async open(c) {
        if (data?.id === c.campaign) return data.id;
        if (!window.DCM_CAMPAIGNS.some(x => x.id === c.campaign)) throw new Error(`No campaign ${c.campaign}: ${window.DCM_CAMPAIGNS.map(x => x.id).join(', ')}.`);
        stayWithWork();
        $('campaign').value = c.campaign; open(c.campaign);
        for (let t = 0; t < 300 && !(data?.id === c.campaign && ready); t++) await new Promise(r => setTimeout(r, 100));
        if (!(data?.id === c.campaign && ready)) throw new Error(`${c.campaign} did not load: ${$('msg').textContent}`);
        return c.campaign;
    },
    view(c) {
        const r = canvas.getBoundingClientRect();
        if (c.zoom) view.s = Math.min(8, Math.max(0.05, c.zoom));
        const [x, y] = toMap(c.lat, c.lon);
        view.x = r.width / 2 - x * view.s; view.y = r.height / 2 - y * view.s;
        redraw();
    },
    tab(c) { setTab(c.tab); },
    layers(c) { for (const [k, v] of Object.entries(c.layers)) { const box = $('show' + k[0].toUpperCase() + k.slice(1)); if (!box) throw new Error(`No layer ${k}.`); box.checked = !!v; } redraw(); },
    select(c) { const o = pick(c.kind, c.name); select({ unit: 'division' }[c.kind] || c.kind, o, true); return o.name; },
    find(c) {
        const q = String(c.text || '').toLowerCase(), out = [];
        for (const [kind, k] of Object.entries(KINDS)) {
            if (c.kind && c.kind !== kind) continue;
            for (const i of k.list()) if (`${i.name} ${i.id || ''} ${i.nation || ''} ${i.base || ''}`.toLowerCase().includes(q) && out.length < 40) out.push({ kind, name: i.name, id: i.id, side: i.side, nation: i.nation, base: i.base, at: i.at || (i.lat !== undefined ? [i.lat, i.lon] : undefined), units: i.units });
        }
        return out;
    },
    cells(c) {
        const out = {};
        for (let i = 0; i < cells.n; i++) {
            if (c.polygon && !inPolygon(cells.centres[i * 2], cells.centres[i * 2 + 1], c.polygon)) continue;
            const key = `${cells.countries[cells.country[i]]}: ${cells.owner[i]}`;
            out[key] = (out[key] || 0) + 1;
        }
        return out;
    },
    moveBase(c) { const b = pick('base', c.name); refused(() => moveBase(b, c.lat, c.lon)); },
    moveForce(c) { const f = pick('force', c.name); refused(() => dropForce(f, c.lat, c.lon, c.base ? pick('base', c.base) : null)); },
    moveUnit(c) { const u = pick('unit', c.name); refused(() => dropDivision(u, c.lat, c.lon)); },
    set(c) {
        const o = pick(c.kind, c.name), was = o.id, fields = c.kind === 'rail' ? cleanNode({ ...c.fields }, o.bend) : { ...c.fields };
        if (c.kind === 'base' && fields.side && fields.side !== o.side) {
            if (!C.sides.some(s => s.id === fields.side)) throw new Error(`No side "${fields.side}".`);
            const why = sideHeld(o);
            if (why) throw new Error(why);
            setBaseSide(o, fields.side);
            delete fields.side;
        }
        if (c.kind === 'base' && 'depot' in fields && !fields.depot) { const why = depotInUse(o); if (why) throw new Error(why); }
        if (c.kind === 'force' && fields.base) {
            const home = pick('base', fields.base);
            if (home.side !== o.side || !fitsBase(o, home)) throw new Error(`${o.name} can't base at ${home.name}.`);
            fields.base = home.id;
        }
        change(o, x => { for (const [k, v] of Object.entries(fields)) v === null ? delete x[k] : x[k] = v; });
        if (c.kind === 'rail' && c.fields.id && c.fields.id !== was) {
            const before = links().map(l => [...l]);
            war().rail.links = links().map(l => l.map(id => id === was ? c.fields.id : id));
            undoStack.push(() => { war().rail.links = before; });
        }
    },
    // Each node at the true place of its city, by name, else of what stands in its hex.
    snapNodes() {
        let moved = 0;
        for (const n of war().rail.nodes.filter(m => !m.bend)) {
            const city = cityList.find(k => k.name === n.name), at = city ? [city.lat, city.lon] : placeInHex(nodeCell(n), n);
            if (at && (at[0] !== n.lat || at[1] !== n.lon)) { change(n, o => { o.lat = at[0]; o.lon = at[1]; }); moved++; }
        }
        return moved;
    },
    doubles() {
        const seen = new Map(), out = [];
        for (const n of war().rail.nodes) { const c = nodeCell(n); if (c >= 0 && seen.has(c)) out.push([seen.get(c).name, n.name]); else seen.set(c, n); }
        return out;
    },
    addForce(c) {
        const base = pick('base', c.base), name = unique(c.name, n => C.forces.some(f => f.name === n));
        const force = { name, side: base.side, base: base.id, type: c.type || (base.kind === 'AirBase' ? 'Air' : 'Surface'), units: c.units || [], _key: name, _new: true };
        if (!fitsBase(force, base)) throw new Error(`${name} can't base at ${base.name}: ${force.type === 'Air' ? 'squadrons use airfields' : 'ships use ports'}.`);
        if (c.nation) force.nation = c.nation;
        if (c.at) force.at = c.at;
        add('forces', force);
        return name;
    },
    addUnit(c) {
        const cell = cellAt(c.lat, c.lon);
        if (cell < 0) throw new Error('Not on land in the war.');
        const name = unique(c.name, n => divisions.some(d => d.name === n));
        add('divisions', { name, side: c.side || cells.owner[cell], nation: c.nation, type: c.type || 'infantry', corps: c.corps, strength: c.strength || 100, brigade: c.brigade || undefined, at: [cells.centres[cell * 2], cells.centres[cell * 2 + 1]], _key: name, _new: true });
        return name;
    },
    remove(c) { const name = KINDS[c.kind].name, o = pick(c.kind, c.name), why = whyNotRemoved(name, o); if (why) throw new Error(why); remove(name, o); },
    paint(c) {
        if (!cells) throw new Error('This campaign has no land war.');
        if (c.side !== 'default' && !C.sides.some(s => s.id === c.side)) throw new Error(`No side "${c.side}": ${C.sides.map(s => s.id).join(', ')}, or default.`);
        let chosen = [];
        if (c.cells) chosen = c.cells.map(id => cells.byId.get(id)).filter(i => i !== undefined);
        else if (c.polygon) for (let i = 0; i < cells.n; i++) { if (inPolygon(cells.centres[i * 2], cells.centres[i * 2 + 1], c.polygon)) chosen.push(i); }
        else if (c.country) for (let i = 0; i < cells.n; i++) { if (cells.countries[cells.country[i]] === c.country) chosen.push(i); }
        else {
            const km = (c.radius || 2) * 25;
            for (let i = 0; i < cells.n; i++) if (nm(c.lat, c.lon, cells.centres[i * 2], cells.centres[i * 2 + 1]) * 1.852 <= km) chosen.push(i);
        }
        return paintCells(c.side, chosen);
    },
    addNode(c) { return addStation(c.name, c.lat, c.lon, c.tags).id; },
    railLine(c) {
        let last = null;
        for (const p of c.points) {
            let n;
            if (typeof p === 'string') n = pick('rail', p);
            else {
                const cell = cellAt(p[0], p[1]);
                if (cell < 0) throw new Error(`${p}: not on land in the war.`);
                // (As a click does: the node on the hex, a key city's station, else a waypoint.)
                n = war().rail.nodes.find(m => nodeCell(m) === cell);
                const city = !n || n.bend ? cityList.find(k => cellAt(k.lat, k.lon) === cell) : null;
                if (city) n = addStation(city.name, city.lat, city.lon);
                if (!n) {
                    const id = unique('bend', i => node(i));
                    n = { id, name: 'Waypoint', lat: cells.centres[cell * 2], lon: cells.centres[cell * 2 + 1], tags: [], bend: true, country: cells.countries[cells.country[cell]], theatre: last?.theatre || war().rail.nodes[0]?.theatre, _new: true };
                    add('railNodes', n);
                }
            }
            if (last && last !== n && !crossingOf(last.id, n.id) && !links().some(l => l.includes(last.id) && l.includes(n.id))) toggleLink(last.id, n.id);
            last = n;
        }
    },
    eraseLine(c) {
        const a = pick('rail', c.a).id, b = pick('rail', c.b).id, line = drawnLines().segments.find(l => l.pairs.flat().includes(a) && l.pairs.flat().includes(b));
        if (!line) throw new Error(`No line from ${c.a} to ${c.b}.`);
        eraseLine(line);
    },
    frontline() {
        if (!cells) throw new Error('This campaign has no land war.');
        return deployUnits();
    },
    reload() { stayWithWork(); setTimeout(() => location.reload(), 300); },
    // The map as this page shows it, for the agent to look at.
    shot() { draw(); return canvas.toDataURL('image/jpeg', 0.85); },
    // Each station's and listed city's distance from the nearest drawn line, in km, the worst first.
    onLine() {
        const points = drawnLines().lines.flatMap(l => l.points), out = [];
        const check = (name, place) => out.push([name, Math.round(Math.min(...points.map(p => nm(p[0], p[1], place[0], place[1]))) * 18.52) / 10]);
        for (const n of war().rail.nodes) if (!n.bend && links().some(l => l.includes(n.id))) check(n.name, nodePlace(n));
        for (const k of cityList) if (railHexes().has(cellAt(k.lat, k.lon))) check(k.name, [k.lat, k.lon]);
        return out.sort((a, b) => b[1] - a[1]).slice(0, 8);
    },
    // Every unit as it stands, by corps.
    oob() {
        return placed().map(d => {
            const c = unitCell(d), s = orig.divisions[d._key]?.at || d.at, h = unitCell({ at: s });
            return [d.name, d.side, d.nation, d.type, d.brigade ? 'bde' : 'div', war().corps?.find(k => k.id === d.corps)?.name || '-', d.at.join(','), c >= 0 ? cells.countries[cells.country[c]] : '?', s.join(','), h >= 0 ? cells.countries[cells.country[h]] : '?', c >= 0 && isFront(c, d.side) ? 'FRONT' : ''].join('|');
        });
    },
    // Each stretch of front: connected front hexes of a side, with what stands on it and across from it.
    fronts() {
        const out = [];
        for (const side of C.sides.map(s => s.id)) {
            const seen = new Set();
            for (let i = 0; i < cells.n; i++) {
                if (!isFront(i, side) || seen.has(i)) continue;
                const group = [i];
                seen.add(i);
                for (let q = 0; q < group.length; q++) {
                    const near = new Set(cells.neighbours[group[q]].flatMap(n => [n, ...cells.neighbours[n]]));
                    for (const n of near) if (!seen.has(n) && isFront(n, side)) { seen.add(n); group.push(n); }
                }
                const on = placed().filter(d => d.side === side && group.includes(unitCell(d))).length, lats = group.map(c => cells.centres[c * 2]), lons = group.map(c => cells.centres[c * 2 + 1]);
                const countries = [...new Set(group.map(c => cells.countries[cells.country[c]]))].join('+');
                out.push(`${side}|${group.length} hexes|${on} units|${countries}|lat ${Math.min(...lats)}..${Math.max(...lats)}|lon ${Math.min(...lons)}..${Math.max(...lons)}`);
            }
        }
        return out;
    },
    // A list of hexes along the front on a side, north to south or as asked: for placing by hand.
    frontHexes(c) {
        const list = [];
        for (let i = 0; i < cells.n; i++) {
            const la = cells.centres[i * 2], lo = cells.centres[i * 2 + 1];
            if (isFront(i, c.side) && la >= c.south && la <= c.north && lo >= c.west && lo <= c.east) list.push([la, lo]);
        }
        return list.sort((a, b) => b[0] - a[0]);
    },
    // Every unit back to where the campaign starts it, on its own side's ground. For laying out a plan by hand.
    resetUnits() {
        const before = [];
        for (const d of placed()) {
            const start = orig.divisions[d._key]?.at;
            if (!start) continue;
            before.push([d, d.at]);
            let c = unitCell({ at: start });
            if (c >= 0 && cells.owner[c] !== d.side) c = nearestHex(c, d.side, n => cells.owner[n] === d.side, true);
            d.at = c >= 0 ? [cells.centres[c * 2], cells.centres[c * 2 + 1]] : start;
        }
        undoStack.push(() => { for (const [d, at] of before) d.at = at; });
        unitsPlaced = new Set();
    },
    // A named list of units along a stretch of front, in the order given, evenly spaced from its north end.
    line(c) {
        const inBox = i => { const la = cells.centres[i * 2], lo = cells.centres[i * 2 + 1]; return isFront(i, c.side) && la >= c.south && la <= c.north && lo >= c.west && lo <= c.east; };
        const hexes = [];
        for (let i = 0; i < cells.n; i++) if (inBox(i)) hexes.push(i);
        if (!hexes.length) throw new Error(`No ${c.side} front in that box.`);
        // (Walks the front from its north end, hex to nearest hex.)
        const left = new Set(hexes), chain = [];
        let at = hexes.reduce((a, b) => cells.centres[b * 2] > cells.centres[a * 2] ? b : a);
        while (left.size) {
            chain.push(at); left.delete(at);
            let next = -1, far = 1e9;
            for (const h of left) { const d = nm(cells.centres[at * 2], cells.centres[at * 2 + 1], cells.centres[h * 2], cells.centres[h * 2 + 1]); if (d < far) { far = d; next = h; } }
            at = next;
        }
        const before = [], missing = [], count = c.units.length;
        c.units.forEach((name, k) => {
            const d = byName(name);
            if (!d) { missing.push(name); return; }
            let spot = Math.min(chain.length - 1, Math.floor((k + 0.5) * chain.length / count));
            while (unitsPlaced.has(chain[spot]) && spot + 1 < chain.length) spot++;
            while (unitsPlaced.has(chain[spot]) && spot > 0) spot--;
            const hex = chain[spot];
            before.push([d, d.at]);
            unitsPlaced.add(hex);
            d.at = [cells.centres[hex * 2], cells.centres[hex * 2 + 1]];
        });
        undoStack.push(() => { for (const [d, at] of before) d.at = at; });
        return { hexes: chain.length, missing };
    },
    // Units to the places given, one undo step: [[name, lat, lon], ...], each on the nearest free hex of its side there.
    placeUnits(c) {
        const before = [], missing = [];
        for (const d of placed()) unitsPlaced.add(unitCell(d));
        for (const [name, lat, lon] of c.units) {
            const d = byName(name);
            let cell = cellAt(lat, lon);
            if (cell < 0) { let best = 40; for (let i = 0; i < cells.n; i++) { const away = nm(lat, lon, cells.centres[i * 2], cells.centres[i * 2 + 1]); if (away < best) { best = away; cell = i; } } }
            if (!d || cell < 0) { missing.push(name); continue; }
            const hex = nearestHex(cell, d.side, n => cells.owner[n] === d.side && !unitsPlaced.has(n), true);
            if (hex < 0) { missing.push(name); continue; }
            before.push([d, d.at]);
            unitsPlaced.add(hex);
            d.at = [cells.centres[hex * 2], cells.centres[hex * 2 + 1]];
        }
        undoStack.push(() => { for (const [d, at] of before) d.at = at; });
        return { missing };
    },
    // Bring units up to the front in a box, or everywhere with no box.
    fillFront(c) {
        const box = c.south === undefined ? null : [];
        if (box) for (let i = 0; i < cells.n; i++) { const la = cells.centres[i * 2], lo = cells.centres[i * 2 + 1]; if (la >= c.south && la <= c.north && lo >= c.west && lo <= c.east) box.push(i); }
        const moved = fillFront(box);
        undoStack.push(() => { for (const [d, at] of [...moved].reverse()) d.at = at; });
        return moved.map(([d]) => d.name);
    },
    audit() {
        const wrong = placed().filter(d => { const c = unitCell(d); return c >= 0 && cells.owner[c] !== d.side; });
        const sample = placed().slice(0, 400).map(d => ({ name: d.name, side: d.side, nation: d.nation, at: d.at, cellOwner: cells.owner[unitCell(d)], country: cells.countries[cells.country[unitCell(d)]] }));
        return { wrong: wrong.map(d => d.name), sides: C.sides.map(s => ({ id: s.id, name: s.name, nations: s.nations })), sample };
    },
    note(c) { notes.push({ from: 'agent', lat: c.lat, lon: c.lon, text: c.text }); saveNotes(); redraw(); },
    clearNotes(c) { notes = c.from ? notes.filter(n => n.from !== c.from) : []; saveNotes(); redraw(); },
    undo() { undo(); },
    quicksave() { if (!quicksave(() => false)) throw new Error($('msg').textContent || 'The slot holds a quicksave this page did not load: the user decides.'); return slotText(slot); },
    async quickload() {
        stayWithWork();
        if (!quickload(() => false)) throw new Error($('msg').textContent);
        const id = data.id;
        for (let t = 0; t < 300 && !ready; t++) await new Promise(r => setTimeout(r, 100));
        if (!ready) throw new Error(`${id} did not load: ${$('msg').textContent}`);
        return $('msg').textContent;
    },
};

// One command is one undo step, however many it took.
async function run(c) {
    const base = undoStack.length;
    try {
        if (!OPS[c.op]) throw new Error(`No command "${c.op}": ${Object.keys(OPS).join(', ')}.`);
        if (!ready && c.op !== 'open') throw new Error('The page is still loading.');
       const value = await OPS[c.op](c);
        oneStep(base);

        refresh();
        return { op: c.op, ok: true, value };
    } catch (e) {
        // (A command that stopped halfway leaves nothing behind.)
        const left = undoStack.length > base;
        while (undoStack.length > base) undoStack.pop()();
        if (left) refresh();
        return { op: c.op, ok: false, error: e.message };
    }
}

// --- The link ------------------------------------------------------------------------------------------------------------------------

function showLink(on) {
    if (on === linked) return;
    linked = on;
    $('link').textContent = on ? 'Linked with an agent' : 'Not linked';
    $('link').style.color = on ? '#7fd1a8' : '';
}

async function sync() {
    let wait = 700;
    try {
        // (Hidden, it leaves the link to the page in use: two pages would take each other's commands.)
        if (!ready || document.hidden) { setTimeout(sync, 500); return; }
        const state = JSON.stringify(snapshot());
        const reply = await fetch('/api/sync', { method: 'POST', body: state === synced ? '' : state });
        synced = state;
        const { commands, needState } = await reply.json();
        if (needState) synced = '';   // (A server started since: it has nothing of this page yet.)
        showLink(true);
        for (const message of commands) {
            const results = [];
            for (const c of message.commands) results.push(await run(c));
            await fetch('/api/results', { method: 'POST', body: JSON.stringify({ id: message.id, results, page: snapshot() }) });
            wait = 100;
        }
    } catch {
        showLink(false);
        wait = 3000;
    }
    setTimeout(sync, wait);
}

if (location.protocol.startsWith('http')) sync();
else $('link').style.display = 'none';
