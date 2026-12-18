import { wallets, auth } from '../api.js';
import { h, clear, money, signedMoney, dateTime, field, input, modal, busy, alertBox, toast, emptyState } from '../ui.js';
import { visibleEntries, stats } from '../ledger.js';

export async function render(ctx) {
  const { content, session } = ctx;
  ctx.setHeader('Dashboard', 'Your wallet at a glance');
  const [wallet, ledger, profile, requests] = await Promise.all([ctx.refreshWallet(), wallets.ledger(session.walletId), auth.me(), auth.myVerificationRequests()]);
  const pendingRequest = requests.find(r => r.status === 'PENDING');
  const st = stats(ledger);
  const rows = visibleEntries(ledger).slice(0, 7);

  clear(content).append(h('div', { class: 'stack' },
    h('div', { class: 'grid split' },
      h('div', { class: 'card balance' },
        h('div', { class: 'label' }, 'Available balance'),
        h('div', { class: 'big' }, money(wallet?.availableBalance)),
        h('div', { class: 'row between' },
          h('span', { class: 'held' }, `${money(wallet?.heldBalance)} held for pending payments`),
          h('button', { class: 'btn btn-accent btn-sm', onclick: () => topUp(ctx) }, '+ Add funds'))),
      h('div', { class: 'card card-pad stack', style: 'gap:12px' },
        h('b', null, 'Quick actions'),
        h('button', { class: 'btn btn-primary', onclick: () => ctx.navigate('pay') }, 'Pay a bill'),
        h('button', { class: 'btn btn-outline', onclick: () => ctx.navigate('transactions') }, 'View transactions'),
        h('div', { class: 'muted' }, `Account: ${profile.verificationLevel === 'VERIFIED' ? 'Verified · 30,000 EGP daily limit' : 'Basic · 5,000 EGP daily limit'}`),
        profile.verificationLevel === 'BASIC' ? (pendingRequest ? h('div', { class: 'muted' }, 'Verification request pending review.') :
          h('button', { class: 'btn btn-outline btn-sm', onclick: async (e) => { try { await busy(e.currentTarget, () => auth.requestVerification(null)); toast('Verification requested'); render(ctx); } catch (ex) { toast(ex.message, 'error'); } } }, 'Request Verified status')) : null)),
    h('div', { class: 'grid cols-4' },
      stat('Total added', money(st.added)), stat('Total paid', money(st.paid)),
      stat('Returned to wallet', money(st.returned)), stat('Completed payments', st.paymentCount)),
    h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Recent activity'), h('button', { class: 'link-btn', onclick: () => ctx.navigate('transactions') }, 'See all')),
      rows.length === 0 ? emptyState('No activity yet', 'Add funds to your wallet to get started.') :
        h('div', { class: 'table-wrap' }, h('table', null, h('tbody', null, rows.map(({ entry, view }) =>
          h('tr', null,
            h('td', null, h('b', null, view.title), h('div', { class: 'muted' }, view.detail)),
            h('td', { class: 'muted nowrap' }, dateTime(entry.createdAt)),
            h('td', { class: `right nowrap ${view.tone === 'in' ? 'amt-pos' : 'amt-neg'}` }, view.settled ? money(Math.abs(entry.amount)) : signedMoney(entry.amount)))))))),
  ));
}

const stat = (label, value) => h('div', { class: 'card stat' }, h('div', { class: 'label' }, label), h('div', { class: 'value' }, value));

export function topUp(ctx) {
  const amount = input({ type: 'number', min: '0.01', step: '0.01', placeholder: '0.00', inputmode: 'decimal' });
  const err = h('div');
  const go = h('button', { class: 'btn btn-primary' }, 'Add funds');
  const m = modal({
    title: 'Add funds',
    body: h('div', null, err, field('Amount (EGP)', amount, { hint: 'Paid by simulated card, as supported by the PayLink API.' })),
    footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), go],
  });
  go.addEventListener('click', async () => {
    err.replaceChildren();
    const value = Number(amount.value);
    if (!(value > 0) || Math.round(value * 100) !== value * 100 && Math.abs(Math.round(value * 100) - value * 100) > 1e-6)
      return err.append(alertBox('error', 'Enter an amount greater than zero with at most two decimals.'));
    try {
      const r = await busy(go, () => wallets.topUp(ctx.session.walletId, Number(value.toFixed(2))));
      m.close(); toast(`Added ${money(r.amount)}. New balance ${money(r.availableBalance)}.`);
      ctx.refreshWallet(); if (location.hash.endsWith('dashboard')) render(ctx);
    } catch (e) { err.append(alertBox('error', e.message)); }
  });
}
