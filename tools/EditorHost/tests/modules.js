// The page's own modules, the very instances its app.js uses (one module map a document), for the tests in run.html.
import * as model from '/model.js';
import * as state from '/state.js';
import * as maps from '/maps.js';
import * as rules from '/rules.js';
import * as landwar from '/landwar.js';
import * as quick from '/quicksave.js';
import * as edits from '/edits.js';
import * as notes from '/notes.js';
import * as draw from '/draw.js';
import * as globe from '/globe.js';
import * as bridge from '/bridge.js';
import * as bases from '/panels/bases.js';
import * as forces from '/panels/forces.js';
import * as land from '/panels/land.js';
import * as front from '/panels/front.js';
import * as sea from '/panels/sea.js';
import * as patrols from '/panels/patrols.js';
import * as opening from '/panels/opening.js';
import * as campaign from '/panels/campaign.js';
import { textsWindow } from '/panels/texts.js';
import * as vocab from '/vocab.js';
import { tablesWindow } from '/panels/tables.js';
import * as tablesModule from '/panels/tables.js';
import * as traffic from '/panels/traffic.js';
import * as shapes from '/panels/shapes.js';
import * as fronts from '/panels/fronts.js';
import * as kit from '/panels/kit.js';

window.M = { model: model.model, clone: model.clone, S: state.S, maps, R: rules, L: landwar, quick, edits, notes, draw, Globe: globe.Globe, bridge, bases, forces, land, front, sea, patrols, opening, campaign, texts: textsWindow,
    vocab: vocab.vocab, tables: tablesWindow, tablesModule, traffic, shapes, fronts, kit };
