import { wallets, payments } from '../api.js';
import { trackedPayments } from '../session.js';
import { h, clear, money, dateTime, badge, field, input, modal, busy, alertBox, toast, emptyState } from '../ui.js';
import { showPayment } from './transactions.js';

export async function render(ctx) {
  const { content, session } = ctx;
  ctx.setHeader('Refunds', 'Request a refund for completed payments and view returned funds');

  let [ledger, myRequests, loaded] = await loadData();

  async function loadData() {
    const tracked = trackedPayments.list(session.actorId).slice(0, 50);
    return Promise.all([
      wallets.ledger(session.walletId),
      payments.myRefundRequests().catch(() => []),
      Promise.all(tracked.map(t => payments.get(t.id).then(p => ({ ...t, payment: p })).catch(() => null))),
    ]);
  }

  async function reload() {
    [ledger, myRequests, loaded] = await loadData();
    await ctx.refreshWallet();
    draw();
  }

  function requestModal(p, label) {
    const reason = input({ placeholder: 'Why are you requesting a refund?' });
    const err = h('div'), submit = h('button', { class: 'btn btn-primary' }, 'Submit refund request');
    const m = modal({
      title: `Request refund · ${p.reference}`,
      body: h('div', null, err,
        h('p', { class: 'muted', style: 'margin-bottom:12px' }, `${label || 'Payment'} · ${money(p.total)}`),
        field('Reason', reason, { hint: 'Support staff will review your request.' })),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), submit],
    });
    submit.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        await busy(submit, () => payments.requestRefund(p.id, reason.value.trim()));
        m.close(); toast('Refund request submitted'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function draw() {
    const byPayment = new Map(myRequests.map(r => [r.paymentId, r]));
    const completed = loaded.filter(r => r && r.payment.status === 'COMPLETED');
    const affected = loaded.filter(r => r && ['REFUNDED', 'FAILED', 'REJECTED', 'UNKNOWN', 'SENT_TO_BILLER'].includes(r.payment.status));
    const credits = ledger.filter(e => e.bucket === 'AVAILABLE' && (e.type === 'RELEASE' || e.type === 'REFUND'));

    const completedCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Completed payments (eligible for refund request)')),
      completed.length === 0
        ? emptyState('No completed payments', 'Completed payments you make appear here so you can request a refund if needed.', 'check')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Payment', 'Date', 'Total', 'Refund', ''].map(t => h('th', null, t)))),
            h('tbody', null, completed.map(({ payment: p, ...r }) => {
              const req = byPayment.get(p.id);
              const canRequest = !req || req.status === 'DECLINED';
              return h('tr', null,
                h('td', { class: 'click', onclick: () => showPayment(p) }, h('b', null, r.service || 'Payment'), h('div', { class: 'mono muted' }, r.reference)),
                h('td', { class: 'muted nowrap' }, dateTime(r.at)),
                h('td', { class: 'nowrap' }, money(p.total)),
                h('td', null, req ? badge(req.status) : h('span', { class: 'muted' }, 'None')),
                h('td', { class: 'right' }, canRequest
                  ? h('button', { class: 'btn btn-outline btn-sm', onclick: () => requestModal(p, r.service) }, 'Request refund')
                  : h('span', { class: 'muted' }, req.status === 'APPROVED' ? 'Refunded' : 'Pending'))
              );
            }))
          ))
    );

    const requestsCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Your refund requests')),
      myRequests.length === 0
        ? emptyState('No refund requests', 'Submitted refund requests appear here.', 'undo')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Payment', 'Reason', 'Status', 'Decision note', 'Amount'].map(t => h('th', null, t)))),
            h('tbody', null, myRequests.map(r => h('tr', null,
              h('td', null, h('b', null, r.serviceName), h('div', { class: 'mono muted' }, r.paymentReference)),
              h('td', null, r.requestReason || '—'),
              h('td', null, badge(r.status)),
              h('td', { class: 'muted' }, r.decisionReason || '—'),
              h('td', { class: 'right nowrap' }, money(r.amount))
            )))
          ))
    );

    const affectedCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Payments that did not complete')),
      affected.length === 0
        ? emptyState('Nothing to refund', 'No failed or pending payments.', 'check')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, h('th', null, 'Payment'), h('th', null, 'Date'), h('th', null, 'Refund status'), h('th', { class: 'right' }, 'Amount'))),
            h('tbody', null, affected.map(({ payment: p, ...r }) => h('tr', { class: 'click', onclick: () => showPayment(p) },
              h('td', null, h('b', null, r.service || 'Payment'), h('div', { class: 'mono muted' }, r.reference)),
              h('td', { class: 'muted nowrap' }, dateTime(r.at)),
              h('td', null, badge(p.status), h('div', { class: 'muted', style: 'font-size:12.5px;margin-top:3px' }, refundNote(p.status))),
              h('td', { class: 'right nowrap amt-neg' }, money(p.total))
            )))
          ))
    );

    const creditsCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Returned to your wallet')),
      credits.length === 0
        ? emptyState('No refunds yet', 'Refunded amounts appear here.', 'undo')
        : h('div', { class: 'table-wrap' }, h('table', null, h('tbody', null, credits.map(e => h('tr', null,
            h('td', null, h('b', null, e.type === 'REFUND' ? 'Approved refund' : 'Held funds returned'), h('div', { class: 'muted' }, e.reason)),
            h('td', { class: 'muted nowrap' }, dateTime(e.createdAt)),
            h('td', { class: 'right nowrap amt-pos' }, '+' + money(e.amount))
          )))))
    );

    clear(content).append(h('div', { class: 'stack' },
      alertBox('info', h('b', null, 'Refunds. '), 'Failed payments are refunded automatically. For completed payments, you can submit a refund request below for support review. Unknown payments stay held until the biller answers.'),
      completedCard,
      requestsCard,
      affectedCard,
      creditsCard
    ));
  }

  draw();
}

const refundNote = (s) => ({
  REFUNDED: 'Money returned to your wallet',
  FAILED: 'Refund in progress',
  REJECTED: 'Never charged — rejected before the biller',
  UNKNOWN: 'Awaiting the biller; funds stay held',
  SENT_TO_BILLER: 'Awaiting the biller; funds stay held',
}[s] || '');
