import { wallets, payments } from '../api.js';
import { trackedPayments } from '../session.js';
import { h, clear, money, signedMoney, dateTime, pretty, badge, modal, field, input, busy, alertBox, skeleton, emptyState, GUID, toast } from '../ui.js';
import { visibleEntries } from '../ledger.js';

export async function render(ctx) {
  const { content, session } = ctx;
  ctx.setHeader('Transactions', 'Wallet activity and your payments');
  let tab = 'payments';
  const body = h('div');
  const tabs = h('div', { class: 'tabs' }, [['payments', 'Payments'], ['wallet', 'Wallet activity']].map(([k, label]) =>
    h('button', { class: `tab ${k === tab ? 'active' : ''}`, onclick: (e) => { tab = k; [...tabs.children].forEach(b => b.classList.toggle('active', b === e.currentTarget)); draw(); } }, label)));
  clear(content).append(tabs, body);
  const draw = () => (tab === 'payments' ? paymentsTab(ctx, body) : walletTab(ctx, body));
  draw();
}

// ---------- wallet ledger ----------
async function walletTab(ctx, body) {
  clear(body).append(skeleton(5));
  const ledger = await wallets.ledger(ctx.session.walletId);
  let type = 'ALL', q = '', showAll = false;
  const list = h('div', { class: 'card' });
  const draw = () => {
    const rows = (showAll ? ledger.map(entry => ({ entry, view: { title: pretty(entry.type), detail: `${pretty(entry.bucket)} bucket · ${entry.reason}`, tone: entry.amount >= 0 ? 'in' : 'out' } })) : visibleEntries(ledger))
      .filter(r => (type === 'ALL' || r.entry.type === type) && (r.view.title + r.view.detail).toLowerCase().includes(q.toLowerCase()));
    list.replaceChildren(rows.length === 0 ? emptyState('No matching entries', 'Try another filter.') :
      h('div', { class: 'table-wrap' }, h('table', null,
        h('thead', null, h('tr', null, h('th', null, 'Entry'), h('th', null, 'Date'), h('th', { class: 'right' }, 'Amount'))),
        h('tbody', null, rows.map(({ entry, view }) => h('tr', null,
          h('td', null, h('b', null, view.title), h('div', { class: 'muted' }, view.detail)),
          h('td', { class: 'muted nowrap' }, dateTime(entry.createdAt)),
          h('td', { class: `right nowrap ${view.tone === 'in' ? 'amt-pos' : 'amt-neg'}` }, view.settled ? money(Math.abs(entry.amount)) : signedMoney(entry.amount))))))));
  };
  const types = ['ALL', ...new Set(ledger.map(e => e.type))];
  clear(body).append(
    h('div', { class: 'toolbar' },
      h('div', { class: 'chips' }, types.map(t => h('button', { class: `chip ${t === type ? 'active' : ''}`, onclick: (e) => { type = t; e.currentTarget.parentNode.querySelectorAll('.chip').forEach(c => c.classList.toggle('active', c === e.currentTarget)); draw(); } }, pretty(t)))),
      input({ placeholder: 'Search entries', oninput: (e) => { q = e.target.value; draw(); } }),
      h('label', { class: 'check muted' }, h('input', { type: 'checkbox', onchange: (e) => { showAll = e.target.checked; draw(); } }), 'Show raw ledger rows')),
    list);
  draw();
}

// ---------- payments ----------
async function paymentsTab(ctx, body) {
  clear(body).append(skeleton(4));
  const tracked = trackedPayments.list(ctx.session.actorId);
  const loaded = await Promise.all(tracked.slice(0, 50).map(t => payments.get(t.id).then(p => ({ ...t, payment: p })).catch(() => ({ ...t, payment: null }))));
  let status = 'ALL', q = '';
  const list = h('div', { class: 'card' });
  const draw = () => {
    const rows = loaded.filter(r => (status === 'ALL' || r.payment?.status === status) && (`${r.reference} ${r.service || ''}`).toLowerCase().includes(q.toLowerCase()));
    list.replaceChildren(rows.length === 0 ? emptyState(loaded.length ? 'No matching payments' : 'No payments yet', loaded.length ? 'Try another filter.' : 'Payments you make in PayLink appear here.') :
      h('div', { class: 'table-wrap' }, h('table', null,
        h('thead', null, h('tr', null, h('th', null, 'Payment'), h('th', null, 'Date'), h('th', null, 'Status'), h('th', { class: 'right' }, 'Total'))),
        h('tbody', null, rows.map(r => h('tr', { class: 'click', onclick: () => r.payment && showPayment(r.payment) },
          h('td', null, h('b', null, r.service || 'Payment'), h('div', { class: 'mono muted' }, r.reference)),
          h('td', { class: 'muted nowrap' }, dateTime(r.at)),
          h('td', null, r.payment ? badge(r.payment.status) : h('span', { class: 'muted' }, 'Unavailable')),
          h('td', { class: 'right nowrap amt-neg' }, r.payment ? money(r.payment.total) : '—')))))));
  };
  const statuses = ['ALL', 'COMPLETED', 'UNKNOWN', 'SENT_TO_BILLER', 'REJECTED', 'FAILED', 'REFUNDED'];
  const lookupInput = input({ placeholder: 'Look up a payment by id', style: 'min-width:300px' });
  const lookup = h('button', { class: 'btn btn-outline', onclick: async () => {
    const id = lookupInput.value.trim();
    if (!GUID.test(id)) return alertToast('Enter a valid payment id.');
    try { showPayment(await busy(lookup, () => payments.get(id))); } catch (e) { alertToast(e.status === 404 ? 'No payment of yours has that id.' : e.message); }
  } }, 'Look up');
  clear(body).append(
    h('div', { class: 'toolbar' },
      h('div', { class: 'chips' }, statuses.map(t => h('button', { class: `chip ${t === status ? 'active' : ''}`, onclick: (e) => { status = t; e.currentTarget.parentNode.querySelectorAll('.chip').forEach(c => c.classList.toggle('active', c === e.currentTarget)); draw(); } }, t === 'ALL' ? 'All' : badgeText(t)))),
      input({ placeholder: 'Search reference or biller', oninput: (e) => { q = e.target.value; draw(); } })),
    list,
    h('div', { class: 'toolbar', style: 'margin-top:18px' }, lookupInput, lookup),
    h('p', { class: 'muted', style: 'font-size:12.5px' }, 'The API does not list payments, so this page shows the payments made from this device, with their live status from the API.'));
  draw();
}
const badgeText = (s) => ({ SENT_TO_BILLER: 'Processing', UNKNOWN: 'Awaiting biller' }[s] || pretty(s));
const alertToast = (m) => toast(m, 'error');

export function showPayment(p) {
  modal({ title: 'Payment details', body: h('div', null,
    h('div', { class: 'row between', style: 'margin-bottom:16px' }, h('b', { style: 'font-size:18px' }, money(p.total)), badge(p.status)),
    h('p', { class: 'muted', style: 'margin-bottom:16px' }, p.message),
    h('dl', { class: 'kv sm' },
      h('dt', null, 'Reference'), h('dd', { class: 'mono' }, p.reference), h('dt', null, 'Payment id'), h('dd', { class: 'mono' }, p.id),
      h('dt', null, 'Bill amount'), h('dd', null, money(p.amount)), h('dt', null, 'Service fee'), h('dd', null, money(p.fee)),
      p.failureReason ? [h('dt', null, 'Reason'), h('dd', null, p.failureReason)] : null)) });
}
