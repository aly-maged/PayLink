import { wallets, payments } from '../api.js';
import { trackedPayments } from '../session.js';
import { h, clear, money, dateTime, badge, skeleton, alertBox, emptyState } from '../ui.js';
import { showPayment } from './transactions.js';

export async function render(ctx) {
  const { content, session } = ctx;
  ctx.setHeader('Refunds', 'Money returned to your wallet');
  const tracked = trackedPayments.list(session.actorId).slice(0, 50);
  const [ledger, loaded] = await Promise.all([
    wallets.ledger(session.walletId),
    Promise.all(tracked.map(t => payments.get(t.id).then(p => ({ ...t, payment: p })).catch(() => null))),
  ]);
  const affected = loaded.filter(r => r && ['REFUNDED', 'FAILED', 'REJECTED', 'UNKNOWN', 'SENT_TO_BILLER'].includes(r.payment.status));
  const credits = ledger.filter(e => e.bucket === 'AVAILABLE' && (e.type === 'RELEASE' || e.type === 'REFUND'));

  clear(content).append(h('div', { class: 'stack' },
    alertBox('info', h('b', null, 'How refunds work. '), 'PayLink refunds automatically: if a biller refuses a payment, the held money returns to your wallet and the payment becomes “Refunded”. A payment that is still awaiting the biller is never refunded early. There is no manual refund request in the PayLink API, so none is offered here.'),
    h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Payments that did not complete')),
      affected.length === 0 ? emptyState('Nothing to refund', 'Every payment you made completed successfully.', 'check') :
        h('div', { class: 'table-wrap' }, h('table', null,
          h('thead', null, h('tr', null, h('th', null, 'Payment'), h('th', null, 'Date'), h('th', null, 'Refund status'), h('th', { class: 'right' }, 'Amount'))),
          h('tbody', null, affected.map(({ payment: p, ...r }) => h('tr', { class: 'click', onclick: () => showPayment(p) },
            h('td', null, h('b', null, r.service || 'Payment'), h('div', { class: 'mono muted' }, r.reference)),
            h('td', { class: 'muted nowrap' }, dateTime(r.at)),
            h('td', null, badge(p.status), h('div', { class: 'muted', style: 'font-size:12.5px;margin-top:3px' }, refundNote(p.status))),
            h('td', { class: 'right nowrap amt-neg' }, money(p.total)))))))),
    h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Returned to your wallet')),
      credits.length === 0 ? emptyState('No refunds yet', 'Refunded amounts appear here.', 'undo') :
        h('div', { class: 'table-wrap' }, h('table', null, h('tbody', null, credits.map(e => h('tr', null,
          h('td', null, h('b', null, 'Held funds returned'), h('div', { class: 'muted' }, e.reason)),
          h('td', { class: 'muted nowrap' }, dateTime(e.createdAt)),
          h('td', { class: 'right nowrap amt-pos' }, '+' + money(e.amount))))))))));
}
const refundNote = (s) => ({
  REFUNDED: 'Money returned to your wallet',
  FAILED: 'Refund in progress',
  REJECTED: 'Never charged — rejected before the biller',
  UNKNOWN: 'Awaiting the biller; funds stay held',
  SENT_TO_BILLER: 'Awaiting the biller; funds stay held',
}[s] || '');
