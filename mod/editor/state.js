// What the page shows and which tool is open: shared by the drawing, the panels and the pointer. The campaign itself is the model's
// (model.js); nothing here is saved.

export const S = {
  tool: null,                 // the rail's open tool
  selected: null,             // { kind: 'base' | 'force' | 'fleet' | 'division' | 'corps' | 'node' | 'patrol' | 'invasion' | 'sector' | 'strait'
                              // | 'traffic' | ((P2c part 3) 'territory' | 'startArea', ref }
  hovered: null,              // the hit under the pointer
  hits: [],                   // what is drawn, for the pointer: { x, y, r, kind, ref, name, more } (draw.js fills it)
  layers: { graticule: true, borders: true, grid: true, sides: true, front: true, sectors: true, names: true,
            bases: true, atSea: true, land: true, rail: true, patrols: true, opening: true, supply: true, notes: true },
  sideTab: 0, forceTab: 'sea', brushSide: 1, brushSize: 3,
  follow: true, fill: true,   // after a stroke: units fall back to the new line, units come up to man it
  countryMode: false,         // the front's whole countries: 'paint' (the next click paints a country to the brush's side) | 'neutral'
                              // (the next click makes a country neutral) | false
  theatreDraw: null,          // a theatre being drawn on the globe (theatre.js)
  setupAdd: null,             // Setup's "+ nation" or "+ country" pick: { side (0 or 1), what: 'nation' | 'country' }
  setupQuery: '',             // its search
  newForm: null,              // the new campaign's window, while it is open (panels/newcampaign.js)
  leaving: false,             // the page is going to another campaign the person chose to open: no browser question about unsaved work
  landMode: null,             // the land tools' click mode: 'division' | 'station' | 'line' | 'erase'
  lineFrom: null,             // Lay track: the node the next click joins to
  mouse: null,                // the pointer on the globe in screen pixels, for the track being laid
  trackHits: [],              // the track as drawn, for Lift track: { segment, pts: [x, y, ...] } (draw.js fills it)
  doomed: null,               // the stretch of track Lift track would take
  corpsForm: null,            // the New corps form: { name, side, nation, echelon, parent }
  nodeQuery: '',
  unitQuery: '', unitType: '', anyYear: false,      // the unit picker's search
  moving: null,               // a base or force being dragged: { kind, ref, lat, lon } where it would go
  noteMode: false,            // NOTES: a click on the globe pins a note
  noteOpen: null,             // the note whose window is open
  pointer: null,              // the place under the pointer, { lat, lon } (the bridge's snapshot)
  asking: false,              // a question of the page's own is open (dialog.js): the globe and the keys wait
  seaMode: null,              // the sea's click mode: 'sector' (draw a new one) | 'area' (one more for the chosen sector) | 'strait'
                              // (draw one) | 'reshape' (the chosen sector's or strait's points)
  sketch: [],                 // the points clicked so far for a new area or strait, [[lat, lon], ...] (not in the campaign yet)
  fleetForm: null,            // the New fleet form: { name, navy, base, depot }
  chipOpen: null,             // the chosen fleet's sector whose navy pick shows (its region id)
  chipAdd: false,             // the chosen fleet's "+ sector" pick shows
  supplyAt: null,             // the depot open in the Supply window
  supplyAdd: null,            // its "+ feeds" or "+ tops up" pick shows: 'feeds' | 'topsUp'
  makingDepot: false,         // MAKE A BASE A DEPOT's pick shows
  crossFrom: null,            // Sea crossing: the station the next click joins to
  crossForm: null,            // Sea crossing: the two stations chosen, { a, b, kind, name }
  preview: { busy: false, error: '' },              // the game's fill of the sectors as they will be, being asked for or refused
  lanes: { key: '', list: null, off: '', busy: false },   // the game's sea lanes: list as routed, off: why the host can't (straight lines then)
  routeMode: null,            // Patrol routes: 'pick' (New route: choose the group) | 'points' (click its points)
  route: null,                // the route being laid: { force, points: [[lat, lon], ...] } (not in the campaign yet)
  landingForm: null,          // NEW LANDING's form: { side, landing, escort, target, troops, sailHours }
  troopsAdd: false,           // the chosen landing's "+ troops" pick shows
  captureForm: null,          // "+ base": { base, side, nation }
  enemyForm: null,            // a form of what the enemy may try: { list: 'enemyLandings' | 'enemyDistractions', ref (null: a new one), e: the draft }
  fromAdd: false,             // that form's "+ port" pick shows
  openPick: null,             // the next click on the globe gives the enemy form its place: 'beach' | 'point'
  textsAt: null,            // the text the Texts window opens on (Setup's "Edit in Texts": the description)
  tablesAt: null,             // ((P2c) the table the Tables window opens on (Setup's map labels: "labels"), once
  orderPick: false,           // ((P2c part 2) Career starts: the next click on the globe gives the open first order its place
  trafficTab: 'lanes',        // ((P2c part 2) Traffic: the list shown, 'lanes' | 'airways'
  trafficMode: null,          // Traffic: 'points' while a new line's points are clicked
  trafficDraft: null,         // the new line: { kind: 'lanes' | 'airways', points: [[lat, lon], ...] } (not in the campaign yet)
  airlinerAdd: null,          // the chosen airway's "+ airliner" pick: { unit } (unit '' until one is chosen)
  frontLine: null,           // ((P2c) Setup's front latitude while its field has the focus: the latitude drawn dashed on the globe, or null
  orphans: null,             // what the last edit file loaded could not place: { lines, file }
  landReady: false,           // the land map has come (or the campaign has none)
  info: { writeShipped: false, host: '' },
  campaigns: [],
  nations: [],
  check: { answer: null, stale: true, busy: false, error: '', sea: false },   // the host's last Check, and whether the campaign changed since
                              // ((P2c part 3) sea: whether it held the five sea checks, which only the Check window asks for)
  territoryTab: 0,            // ((P2c part 3) Territories: the side whose list shows (its place in "sides")
  shapeMode: null,            // Territories and the Land tool's start areas: 'draw' while a new shape's points are clicked
  shapeDraft: null,           // the new shape: { kind: 'territory' | 'startArea', side, points: [[lat, lon], ...] } (not in the campaign yet)
  frontTab: 'fronts',         // ((P2d part 3) Fronts: the list shown, 'fronts' | 'mainland'
  frontMode: null,            // Fronts: 'area' | 'line' | 'pocket' while a new one's points are clicked, 'city' | 'mainland' while a click places one
  frontDraft: null,           // the points clicked so far: { points: [[lat, lon], ...] } (not in the campaign yet)
  frontEdit: null,            // the chosen front's part whose points are the squares: { of: region, part: 'area' | 'line' | a pocket's place }
  frontPlace: null,           // the mainland place chosen in the window (its place in "mainland"), or null

  // (Set by app.js.)
  redraw: () => {},
  openPanel: () => {},
  say: () => {},
  fly: () => {},
  select: () => {},
  setTool: () => {},
  newRedraw: () => {},        // (set by panels/newcampaign.js: its window drawn again)
  // (Also set by app.js, for the bridge: save, runCheck, buildLayers, quicksave, quickload, open, stats, message.)
};

export const esc = s => String(s == null ? '' : s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
export const sideColour = n => n === 1 ? '#277dcd' : n === 2 ? '#d35b55' : '#949aa1';
