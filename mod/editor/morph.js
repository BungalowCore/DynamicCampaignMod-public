// A window drawn again over itself: the new markup is laid onto the elements already there, which are kept where they match (same tag,
// same data-key), so a control the person is using keeps its focus and an open list stays open. Drawing it from scratch (innerHTML)
// threw away the select a click had just opened when a change elsewhere in the window, its text field's, drew the window again.
//
// A field the person is typing in keeps what they typed until they commit it (its change event, after which the window shows what the
// campaign took, refused or not): a change from elsewhere, the agent's for one, does not wipe it.

export function morph(el, html) {
  const t = document.createElement('template');
  t.innerHTML = html;
  children(el, t.content);
}

const same = (x, y) => x.nodeType === y.nodeType && x.nodeName === y.nodeName
  && (x.nodeType !== 1 || (x.getAttribute('data-key') === y.getAttribute('data-key') && x.getAttribute('type') === y.getAttribute('type') && x.id === y.id));

function children(a, b) {
  const was = [...a.childNodes], want = [...b.childNodes];
  for (let i = 0; i < want.length; i++) {
    const x = was[i], y = want[i];
    if (!x) a.appendChild(y);
    else if (same(x, y)) patch(x, y);
    else a.replaceChild(y, x);
  }
  for (let i = want.length; i < was.length; i++) a.removeChild(was[i]);
}

// (A control may take the new value: it is not being typed in, or what is in it was committed or never touched.)
const free = (x, shown) => x !== document.activeElement || x._committed || x.value === shown;

function patch(x, y) {
  if (x.nodeType !== 1) {
    if (x.nodeValue !== y.nodeValue) x.nodeValue = y.nodeValue;
    return;
  }
  const tag = x.nodeName, shown = x._shown !== undefined ? x._shown : tag === 'SELECT' ? x.value : x.defaultValue;
  for (const { name } of [...x.attributes]) if (!y.hasAttribute(name)) x.removeAttribute(name);
  for (const { name, value } of [...y.attributes]) if (x.getAttribute(name) !== value) x.setAttribute(name, value);
  if (tag === 'INPUT') {
    const want = y.getAttribute('value') || '';
    if (x.value !== want && free(x, shown)) x.value = want;
    x._shown = want;
  } else if (tag === 'TEXTAREA') {
    const want = y.textContent;
    if (x.value !== want && free(x, shown)) x.value = want;
    x._shown = want;
    return;
  } else if (tag === 'SELECT') {
    children(x, y);
    const option = y.querySelector('option[selected]') || y.querySelector('option'), want = option ? option.getAttribute('value') || '' : '';
    if (x.value !== want && free(x, shown)) x.value = want;
    x._shown = want;
    return;
  }
  children(x, y);
}
