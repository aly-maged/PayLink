import { wallets } from '../api.js';
import { h, clear, money, field, input, busy, alertBox, toast, GUID } from '../ui.js';

/** Agent: own wallet balance and cash top-ups for customers (the API records the signed-in agent, never a typed id). */
export async function render(ctx) {
  const { content } = ctx;
  ctx.setHeader('Agent', 'Take cash from a customer and credit their wallet');
  const mine = await wallets.mine();
  const wallet = input({ placeholder: "Customer's wallet id (GUID)", spellcheck: 'false' }), amount = input({ type: 'number', min: '0.01', step: '0.01', placeholder: '0.00' });
  const out = h('div'), go = h('button', { class: 'btn btn-primary' }, 'Record cash top-up');
  go.addEventListener('click', async () => {
    out.replaceChildren();
    if (!GUID.test(wallet.value.trim())) return out.append(alertBox('error', 'Enter a valid wallet id.'));
    try {
      const r = await busy(go, () => wallets.topUp(wallet.value.trim(), Number(Number(amount.value).toFixed(2)), 'AGENT_CASH'));
      out.append(alertBox('ok', `Credited ${money(r.amount)}. The customer's available balance is now ${money(r.availableBalance)}.`));
    } catch (e) { out.append(alertBox('error', e.message)); }
  });
  clear(content).append(h('div', { class: 'stack' },
    h('div', { class: 'card balance' }, h('div', { class: 'label' }, 'Your wallet (commission is credited here)'), h('div', { class: 'big' }, money(mine.availableBalance))),
    h('div', { class: 'card card-pad' }, h('h2', null, 'Cash top-up'), out, field('Customer wallet id', wallet), field('Amount (EGP)', amount), go)));
}
