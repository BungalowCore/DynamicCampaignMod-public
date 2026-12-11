// The pieces the tool windows are made of, in the editor's markup (editor.css): fields, choices, ticks, tiles, rows. A control that
// edits carries data-key, which its window's change() reads; one whose tool comes later is shown greyed with the reason as its tooltip.

import { esc } from '../state.js';
import { NEXT_PACKAGE } from '../rules.js';
import { model } from '../model.js';

export { esc };
const later = ` disabled title="${esc(NEXT_PACKAGE)}"`;

export const field = (name, html) => `<div class="field"><label>${esc(name)}</label>${html}</div>`;
export const value = v => `<span class="value">${esc(v)}</span>`;

export const text = (key, v, off) => `<input type="text" data-key="${esc(key)}" value="${esc(v == null ? '' : v)}"${off ? later : ''}>`;
export const number = (key, v, off) => `<input type="number" data-key="${esc(key)}" value="${esc(v == null ? '' : v)}"${off ? later : ''}>`;

// options: [value, label] pairs (or plain values).
export function pick(key, options, v, off) {
  const rows = options.map(o => Array.isArray(o) ? o : [o, o]);
  return `<select data-key="${esc(key)}"${off ? later : ''}>${rows.map(([ov, label]) => `<option value="${esc(ov)}"${String(ov) === String(v == null ? '' : v) ? ' selected' : ''}>${esc(label)}</option>`).join('')}</select>`;
}

export const tick = (key, name, on, off) =>
  `<div class="check${on ? ' on' : ''}${off ? ' off' : ''}" ${off ? `title="${esc(NEXT_PACKAGE)}"` : `data-tick="${esc(key)}"`}><i></i>${esc(name)}</div>`;

// A tile or button whose tool comes later.
export const laterTile = name => `<div class="tile off" title="${esc(NEXT_PACKAGE)}">${esc(name)}</div>`;
export const laterButton = name => `<button class="btn"${later}>${esc(name)}</button>`;
export const laterChip = name => `<span class="chip add off" title="${esc(NEXT_PACKAGE)}">${esc(name)}</span>`;

export const dot = side => { const n = model.tint(side); return `<span class="dot ${n === 1 ? 'blue' : n === 2 ? 'redc' : 'grey'}"></span>`; };
export const sideTabs = (tab) => `<div class="tabs">${model.C.sides.map((s, i) => `<button class="${i === tab ? 'on' : ''}" data-side="${i}">${esc(s.name.split(/[ /]/)[0])}</button>`).join('')}</div>`;
export const byName = (a, b) => String(a.name).localeCompare(String(b.name));
// A game nation's id as words ("South_Korea": South Korea), the same in every window.
export const nationLabel = n => String(n == null ? '' : n).replace(/_/g, ' ');
// (The other names a nation is searched by: the game's own English names (language_en/nations.ini: US as USA,
// Soviet as USSR, DDR as GDR, RoC as China (KMT)), which the host doesn't send, and the common ones of the time. Only the nations whose id
// isn't their common name; the search finds the id's own words too. A search aid for the game's nations, not a country table: the land
// map's countries come from the host alone.)
const NATION_ALIASES = {
  US: 'USA, United States, America', Soviet: 'USSR, Soviet Union, Russia', UK: 'United Kingdom, Britain, Great Britain', DDR: 'GDR, East Germany',
  Germany: 'West Germany, FRG', Czech: 'Czechoslovakia', RoC: 'China (KMT), Taiwan, Republic of China', China: 'PRC, People\'s Republic of China',
  Saudi: 'Saudi Arabia', NewZealand: 'New Zealand', North_Korea: 'DPRK', South_Korea: 'ROK',
};
export const nationAliases = n => NATION_ALIASES[n] || '';
