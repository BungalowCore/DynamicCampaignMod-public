// Check: what the game itself says of the campaign (the host loads it with the game's own loader and checks), errors in red and
// warnings in sand, and under them what the page can tell by itself.

import { S } from '../state.js';
import { esc } from './kit.js';

// (The loader names the file first, "C:\...\campaign.json: base ..."; the window is about this campaign already.)
export const plain = text => String(text || '').replace(/^.*?campaign\.json:\s*/i, '');

// ((Campaign editor 1.1, P2c part 3; the design page tools/GlobeEditor/places.html, part G "NEW CHECKS") tools/NavCheck's five tests, the host's own
// list beside the loader's ("sea", asked for by this window only): under a heading of their own, sand marks, and never in the top bar's count
// (app.js stats: the loader's alone, so it reads the same whichever check came last).
function seaHtml(list) {
  return `<h4>Ships and water · ${list.length}</h4>`
    + (list.length ? list.map(w => `<div class="problem sea"><i></i><div>${esc(plain(w.text))}</div></div>`).join('') : '<div class="note">Nothing.</div>');
}

export const check = {
  title: 'Check',
  html() {
    const c = S.check, a = c.answer, own = S.problems || [];
    const errors = a ? a.errors || [] : [], warnings = a ? a.warnings || [] : [];
    const status = c.busy ? 'Asking the game…'
      : c.error ? c.error
      : !a ? 'Not asked yet.'
      : c.stale ? 'The campaign changed since the game last looked.'
      : errors.length ? 'The game would not load this campaign.'
      : warnings.length ? 'The game would load it, with warnings.'
      : 'The game would load this campaign.';
    const game = errors.map(e => `<div class="problem stop"><i></i><div>${esc(plain(e.text))}</div></div>`).join('')
      + warnings.map(w => `<div class="problem"><i></i><div>${esc(plain(w.text))}</div></div>`).join('');
    return `
      <div class="note">The game's own loader, the one that starts a campaign, in its own words. A red mark stops the campaign from loading; a sand mark is a warning.</div>
      <div class="card" style="border-left:3px solid ${c.error || errors.length ? 'var(--red)' : !a || c.stale || c.busy ? 'var(--lines)' : warnings.length ? 'var(--sand)' : 'var(--green)'}"><b>${esc(status)}</b>
        <small>${a && !c.busy ? `${errors.length} error${errors.length === 1 ? '' : 's'} · ${warnings.length} warning${warnings.length === 1 ? '' : 's'}` : ''}</small></div>
      <button class="btn" data-recheck${c.busy ? ' disabled title="The game is looking at it now"' : ''}>CHECK AGAIN</button>
      ${game ? `<h4>The game says</h4>${game}` : ''}
      ${a && Array.isArray(a.sea) && !c.busy ? seaHtml(a.sea) : ''}
      <h4>The editor sees · ${own.length}</h4>
      ${own.length ? own.map((p, i) => `<div class="problem${p.stop ? ' stop' : ''}" data-problem="${i}"><i></i><div>${esc(p.text)}<small>${esc(p.more || '')}</small></div></div>`).join('') : '<div class="note">Nothing.</div>'}
      <h4>On saving</h4>
      <div class="note">The land map and the sea sectors are made again by the game when they no longer match the campaign. A campaign the game refuses is not written.</div>`;
  },
};
