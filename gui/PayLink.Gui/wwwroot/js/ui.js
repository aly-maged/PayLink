// Small UI toolkit: element builder, icons, formatters, badges, modal, toast. No framework, no innerHTML with data.

export function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v == null || v === false) continue;
    if (k === 'class') el.className = v;
    else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
    else if (k === 'value') el.value = v;
    else if (v === true) el.setAttribute(k, '');
    else el.setAttribute(k, v);
  }
  append(el, kids);
  return el;
}
function append(el, kids) {
  for (const kid of kids.flat(Infinity)) {
    if (kid == null || kid === false) continue;
    el.append(kid instanceof Node ? kid : document.createTextNode(String(kid)));
  }
}
export const clear = (el) => { el.replaceChildren(); return el; };

const ICONS = {
  home: '<path d="M3 11l9-8 9 8M5 10v10h5v-6h4v6h5V10"/>',
  send: '<path d="M4 12h15M13 6l6 6-6 6"/>',
  list: '<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
  undo: '<path d="M9 14L4 9l5-5"/><path d="M4 9h10a6 6 0 010 12h-3"/>',
  bell: '<path d="M6 8a6 6 0 0112 0c0 7 3 8 3 8H3s3-1 3-8M10 21a2 2 0 004 0"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="M21 21l-4-4"/>',
  shield: '<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"/>',
  users: '<circle cx="9" cy="8" r="3.5"/><path d="M2.5 20c.6-3.6 3.2-5.5 6.5-5.5s5.9 1.9 6.5 5.5M17 4.5a3.5 3.5 0 010 7M21.5 20c-.3-2.4-1.5-4-3.5-4.8"/>',
  scale: '<path d="M12 3v18M5 7h14M5 7l-3 7a3.5 3.5 0 006 0zM19 7l-3 7a3.5 3.5 0 006 0z"/>',
  building: '<path d="M4 21V5l8-2 8 2v16M9 9h2M13 9h2M9 13h2M13 13h2M10 21v-4h4v4"/>',
  check: '<path d="M5 13l4 4L19 7"/>',
  x: '<path d="M6 6l12 12M18 6L6 18"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  inbox: '<path d="M3 13l3-8h12l3 8v6H3zM3 13h5l1 3h6l1-3h5"/>',
  arrow: '<path d="M5 12h14M13 6l6 6-6 6"/>',
  upload: '<path d="M12 16V4M6 10l6-6 6 6M4 20h16"/>',
};
export function icon(name) {
  const wrap = document.createElement('span');
  wrap.style.display = 'inline-flex';
  wrap.innerHTML = `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${ICONS[name] || ''}</svg>`;
  return wrap.firstChild;
}
export const logoMark = () => h('div', { class: 'brand-mark' }, icon('send'));

// ---- formatting ----
const moneyFmt = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export const money = (n, currency = 'EGP') => `${currency} ${moneyFmt.format(Number(n ?? 0))}`;
export const signedMoney = (n) => `${n > 0 ? '+' : n < 0 ? '−' : ''}${moneyFmt.format(Math.abs(Number(n)))}`;
export function dateTime(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  return isNaN(d) ? String(iso) : d.toLocaleString(undefined, { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}
export const pretty = (s) => String(s ?? '').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase().replace(/_/g, ' ').replace(/^./, c => c.toUpperCase());
export const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
export const newKey = () => (crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`);
export const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// ---- badges ----
const STATUS_TONE = {
  COMPLETED: 'green', ACTIVE: 'green', SENT: 'green', DELIVERED: 'green', APPROVED: 'green', MATCHED: 'green',
  REJECTED: 'red', FAILED: 'red', UNDELIVERED: 'red', DISABLED: 'red',
  REFUNDED: 'blue',
  UNKNOWN: 'amber', SENT_TO_BILLER: 'amber', FUNDS_HELD: 'amber', PENDING: 'amber', INITIATED: 'amber', QUEUED: 'amber', OPEN: 'amber',
};
export const STATUS_LABEL = { SENT_TO_BILLER: 'Processing', FUNDS_HELD: 'Funds held', UNKNOWN: 'Awaiting biller', COMPLETED: 'Completed', INITIATED: 'Initiated' };
export const badge = (status) => h('span', { class: `badge ${STATUS_TONE[String(status).toUpperCase()] || ''}` }, STATUS_LABEL[status] || pretty(status));

// ---- feedback ----
export function toast(message, kind = 'info') {
  const el = h('div', { class: `toast ${kind === 'error' ? 'error' : ''}` }, message);
  document.getElementById('toasts').append(el);
  setTimeout(() => el.remove(), kind === 'error' ? 6000 : 3500);
}
export const alertBox = (kind, ...kids) => h('div', { class: `alert ${kind}`, role: kind === 'error' ? 'alert' : null }, h('div', null, ...kids));
export const skeleton = (n = 3) => h('div', { class: 'stack' }, Array.from({ length: n }, () => h('div', { class: 'skeleton', style: 'height:44px' })));
export const emptyState = (title, text, ic = 'inbox') => h('div', { class: 'empty' }, icon(ic), h('b', null, title), h('div', null, text));

/** Runs fn while the button shows a spinner; always restores it. */
export async function busy(button, fn) {
  const label = [...button.childNodes];
  button.disabled = true;
  button.replaceChildren(h('span', { class: 'spinner' }));
  try { return await fn(); }
  finally { button.disabled = false; button.replaceChildren(...label); }
}

export function modal({ title, body, footer, wide = false, onClose }) {
  const overlay = h('div', { class: 'overlay' });
  const close = () => { overlay.remove(); document.removeEventListener('keydown', onKey); onClose?.(); };
  const onKey = (e) => { if (e.key === 'Escape') close(); };
  document.addEventListener('keydown', onKey);
  overlay.addEventListener('mousedown', (e) => { if (e.target === overlay) close(); });
  overlay.append(h('div', { class: `modal ${wide ? 'wide' : ''}`, role: 'dialog', 'aria-label': title },
    h('div', { class: 'modal-head' }, h('h2', null, title), h('button', { class: 'x', 'aria-label': 'Close', onclick: close }, '×')),
    h('div', { class: 'modal-body' }, body),
    footer ? h('div', { class: 'modal-foot' }, footer) : null));
  document.body.append(overlay);
  overlay.querySelector('input,select,textarea')?.focus();
  return { close, el: overlay };
}

/** A labelled form field. */
export function field(label, control, { hint, error } = {}) {
  return h('div', { class: 'field' }, h('label', null, label), control,
    hint ? h('div', { class: 'hint' }, hint) : null, error ? h('div', { class: 'err' }, error) : null);
}
export const input = (props = {}) => h('input', { class: 'input', ...props });
