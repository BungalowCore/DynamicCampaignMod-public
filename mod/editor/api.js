// The host's requests, as the page's contract with its host (version 1) gives them. The host is the running game or the developers'
// own (tools/EditorHost); the page asks it for everything it shows and for every check and save. A failure comes back as
// { error: "text for the person" }, which is what the page says.

// (A web page of somebody else's cannot send this header without asking first: the host refuses a POST without it.)
const POST_HEADERS = { 'X-DCM-Editor': '1', 'Content-Type': 'text/plain; charset=utf-8' };

async function failure(response) {
  let text = '';
  try {
    const body = await response.json();
    text = body && body.error;
  } catch { /* not JSON: say the status instead */ }
  const error = new Error(text || `The editor's host answered ${response.status} ${response.statusText}.`);
  // (Some answers mean something of their own: a 422 is the game refusing, a 501 a host that can't do it.)
  error.status = response.status;
  return error;
}

async function ask(path, options) {
  let response;
  try {
    response = await fetch(path, Object.assign({ cache: 'no-store' }, options));
  } catch {
    throw new Error('The editor\'s host does not answer: is the game (or the host) still running?');
  }
  if (!response.ok)
    throw await failure(response);
  return response;
}

const json = async (path, options) => (await ask(path, options)).json();
const post = (path, body) => json(path, { method: 'POST', headers: POST_HEADERS, body: typeof body === 'string' ? body : JSON.stringify(body) });
const q = folder => '?folder=' + encodeURIComponent(folder);
// (The campaign's text alone, or the pair the host reads: "campaign" first, then what goes with it.)
const body = (text, regions, sidecars) => regions === undefined && !sidecars ? text
  : Object.assign({ campaign: text }, regions === undefined ? {} : { regions }, sidecars || {});

// (From the root: the host serves the page at its root, and an absolute path keeps working whatever the page's own address.)
export const api = {
  info: () => json('/api/info'),
  campaigns: () => json('/api/campaigns'),
  campaign: folder => json('/api/campaign' + q(folder)),
  land: folder => json('/api/land' + q(folder)),
  sectors: folder => json('/api/sectors' + q(folder)),
  units: () => json('/api/units'),
  nations: () => json('/api/nations'),
  wording: () => json('/api/wording'),
  // ((Campaign editor 1.1, P2a) The closed lists the loader accepts (vocab.js), and one mod-wide file by its id ("awards", "navies", "traits",
  // "intel", "portraits", "map_names.<theatre>"): never a path.)
  vocab: () => json('/api/vocab'),
  modFile: id => json('/api/modfile?id=' + encodeURIComponent(id)),
  // ((Campaign editor 1.1, P2b) The war will's numbers the game takes when a campaign gives none, each with its plain name, and the top.)
  warWill: () => json('/api/warwill'),
  heightmap: async () => new Int16Array(await (await ask('/api/heightmap')).arrayBuffer()),
  // (With regions, the campaign and its sea regions go together: checked as a pair, and written both or neither.) ((P2a) So do the
  // campaign's hull_names.json and seal_spots.json when `sidecars` names them ({ hullNames, sealSpots }: each the file's content, or null to
  // take it away; one left out stays as it is).
  // ((Campaign editor 1.1, P2c part 3) `sea`: with tools/NavCheck's five tests of the places against the sea (the Check window's own).)
  check: (folder, text, regions, sidecars, sea) => post('/api/check' + q(folder) + (sea ? '&sea=1' : ''), body(text, regions, sidecars)),
  save: (folder, text, regions, sidecars) => post('/api/save' + q(folder), body(text, regions, sidecars)),
  copy: (from, folder, name) => post('/api/copy', { from, folder, name }),
  // The countries a campaign's land may be made of (the names the land map knows), and a new campaign on an empty map.
  countries: async () => (await json('/api/countries')).countries || [],
  newCampaign: request => post('/api/new', request),
  // The game's own fill of the sectors and its own sea lanes for the campaign as it is on the page, nothing written.
  sectorsPreview: (folder, text, regions) => post('/api/sectors/preview' + q(folder), { campaign: text, regions }),
  lanes: (folder, text, regions) => post('/api/lanes' + q(folder), { campaign: text, regions }),
};

// Base64 to bytes, for the rasters the host sends inside its JSON.
export function bytesOf(base64) {
  const text = atob(base64), out = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++)
    out[i] = text.charCodeAt(i);
  return out;
}
