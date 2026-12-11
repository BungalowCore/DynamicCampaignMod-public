# Agent bridge

The Campaign Editor page (`mod/editor`) can be driven by an agent (a script, or an AI coding assistant you run yourself) while a person
watches it. It is meant for people who want to build a new campaign together with an agent: the agent reads what the page shows and sends
the same edits a person makes with the mouse.

The agent never touches the page directly. The page and the agent both talk to the editor's host, which only passes messages on:

```
page  --POST /api/sync-->     host  <--POST /api/do--      agent
page  --POST /api/results-->  host  <--GET /api/result--   agent
                              host  <--GET /api/state--    agent
```

- `mod/editor/bridge.js`: the page's side. It polls `/api/sync` (every 700 ms while idle, 100 ms after commands, 3 s after a failure, not
  at all while its tab is hidden), runs the commands it gets, and posts what each did to `/api/results`.
- `src/Core/Editor/EditorBridge.cs`: the host's side. It keeps the page's last state, the queued commands and the results in memory only;
  nothing of it is written to disk.

## Where it works

The routes are part of `EditorApi` (`src/Core/Editor/EditorApi.cs`), so every host built on it answers them:

- the developers' host, `tools/EditorHost` (`dotnet run --project tools/EditorHost -c Release -- [--port 8773]`, then
  http://localhost:8773/). This is the one to use with an agent: it reads and writes the repository's campaigns, and the page's NOTES
  tooltip mentions the agent only here (`/api/info` says `"host": "dev"`);
- the game's own editor server (`src/Game/Editor/EditorServer.cs`, http://127.0.0.1:8780-8789/), which serves the same page and the same
  answers.

Every host answers on its own address only: the request's `Host` must be `localhost:<port>` or `127.0.0.1:<port>`; a POST must carry the
header `X-DCM-Editor: 1` and, if it has an `Origin`, the host's own. Commands go to whichever page polls the host, so keep one editor page
open per host while an agent works.

The older flat editor (`tools/CampaignEditor`, served by `serve.ps1` on port 8770) has the same routes and its own `bridge.js`.

## Routes for the agent

| Route | Body / query | Answer |
|---|---|---|
| `GET /api/state` | | `{"secondsSincePageSpoke": n, "newCampaigns": [], "page": {...}}`; `-1` seconds: no page has spoken yet |
| `POST /api/do` | `{"id": "<your id>", "commands": [ {...}, ... ]}` | `{}`; the commands are queued for the page's next sync |
| `GET /api/result?id=<your id>` | | `null` until the page has run them, then `{"id", "results": [...], "page": {...}}` once (then forgotten) |

`page` is the page's snapshot (`snapshot()` in bridge.js): the open campaign (`campaign`, `id`, `name`, `mine`), the tool and mode, the
globe's view, the selection and the pointer (with the land cell, country and owner under them), counts, the status line, changes and the
undo/redo labels, the page's own problems, the last Check, and the notes.

## Commands

Each command is an object with an `op` and its own fields. Each result is `{"op", "ok": true, "value"}` or `{"op", "ok": false, "error"}`.
A command that changes the campaign runs as one undo step (labelled `Agent: <op>`); if the page refuses any part of it (the red status
line a person would see), the whole step is taken back and the refusal is the error.

Things are named by `kind` and `name` (an id or a name; a unique part of a name also works). Kinds: `force`, `fleet`, `base`, `unit`,
`corps`, `rail`, `city`.

| op | Fields | What it does |
|---|---|---|
| `open` | `campaign` | opens another campaign (refused while changes are not saved) |
| `reload` | | reloads the page (refused while changes are not saved) |
| `view` | `lat`, `lon`, `ppd` (or `zoom`) | moves the globe |
| `tab` | `tab` | opens a tool: `setup`, `texts`, `sectors`, `patrols`, `supply`, `bases`, `forces`, `land`, `front`, `rail`, `opening`, `check`, or `null` |
| `layers` | `layers: { name: bool }` | shows or hides map layers |
| `select` | `kind`, `name` | selects a thing, as a click does |
| `find` | `text`, optional `kind` | lists up to 40 matching things |
| `cells` | optional `polygon` `[[lat, lon], ...]` | counts land hexes by country and owner |
| `moveBase` | `name`, `lat`, `lon` | |
| `moveForce` | `name`, `base` or `lat`/`lon` | to a base, or out to sea |
| `moveUnit` | `name`, `lat`, `lon` | a land division |
| `set` | `kind`, `name`, `fields: {...}` | sets fields (`null` removes one), with the page's own checks |
| `addForce` | `base`, optional `name`, `type`, `units`, `nation`, `at` | |
| `addUnit` | `lat`, `lon`, optional `name`, `side`, `nation`, `type`, `corps`, `strength`, `brigade` | |
| `remove` | `kind`, `name`, optional `goesTo` (a base's) | |
| `paint` | `side` (or `default`), and `cells`, `polygon`, `country`, or `lat`/`lon`/`radius` | sets who holds land hexes at the start |
| `addNode` | `lat`, `lon`, optional `name`, `kind` | a rail station |
| `railLine` | `points`: node ids or `[lat, lon]` | lays track through them, as clicks do |
| `eraseLine` | `a`, `b` | lifts the track between two nodes |
| `shot` | optional `width` | a JPEG data URL of the globe as the person sees it |
| `audit` | | the page's problems and the last Check |
| `note` | `lat`, `lon`, `text` | pins a note on the globe, marked as the agent's |
| `clearNotes` | optional `from` (`agent` or `you`) | removes notes |
| `undo`, `redo` | | |
| `check` | | runs the game's own loader on the campaign |
| `save` | | saves it (the mod's own campaigns only where the host may write them) |
| `quicksave`, `quickload` | | the browser's quicksave slot; a slot the page did not make is never written over |

Example:

```
POST /api/do
X-DCM-Editor: 1

{"id": "a1", "commands": [{"op": "find", "text": "Murmansk"}, {"op": "moveBase", "name": "murmansk", "lat": 68.97, "lon": 33.08}]}
```

then poll `GET /api/result?id=a1` until it is not `null`.
