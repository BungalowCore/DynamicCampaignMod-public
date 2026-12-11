// ((Campaign editor 1.1, P2a) The closed lists the game's loader accepts, as the host gives them (GET /api/vocab, src/Core/Editor/EditorVocab.cs:
// the loader's own arrays, constants and enums, read at run time). The page holds no copy of any of them: app.js fills this once, before a
// campaign opens, and every module reads its list here when it needs it (never at load), so a kind the mod gains is offered with no change to
// the page. The page keeps only the words it shows for an id (a word missing: the id itself, as "Kind" shows it).
export const vocab = {};

export function setVocab(answer) {
  for (const key of Object.keys(vocab)) delete vocab[key];
  Object.assign(vocab, answer || {});
}

// A list of the vocabulary as a picker's choices, each with its word from `words` (or the id itself): in the order the words are written
// (the order the page has always shown), then any the page has no word for yet, in the host's order.
export function choices(list, words = {}) {
  const ids = (vocab[list] || []).map(x => x && typeof x === 'object' ? x.id : x), order = Object.keys(words);
  const rank = id => { const i = order.indexOf(id); return i < 0 ? order.length + ids.indexOf(id) : i; };
  return ids.slice().sort((a, b) => rank(a) - rank(b)).map(id => [id, words[id] || id]);
}
