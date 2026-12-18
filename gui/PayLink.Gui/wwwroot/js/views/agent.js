import { wallets, catalog, payments, agent } from '../api.js';
import { h, clear, money, dateTime, badge, field, input, busy, alertBox, toast, emptyState, GUID, newKey } from '../ui.js';

/** Agent desk: own commission wallet, customer lookup, cash top-ups, and paying bills on behalf of customers (FR-17). */
export async function render(ctx) {
  const { content } = ctx;
  ctx.setHeader('Agent desk', 'Assist customers with cash top-ups and bill payments (40% fee commission)');

  let [mine, billers, history] = await Promise.all([
    wallets.mine(),
    catalog.billers().catch(() => []),
    agent.payments().catch(() => []),
  ]);

  let selectedCustomer = null;
  let searchResults = [];

  const balanceVal = h('div', { class: 'big' }, money(mine.availableBalance));
  const refreshBalance = async () => {
    mine = await wallets.mine();
    balanceVal.textContent = money(mine.availableBalance);
  };

  // --- Customer lookup (populates wallet id and customer id) ---
  const searchInput = input({ placeholder: 'Search customer by email, name, or phone' });
  const searchBtn = h('button', { class: 'btn btn-outline', type: 'submit' }, 'Find');
  const pickedBanner = h('div');
  const searchList = h('div');

  const walletInput = input({ placeholder: "Customer's wallet id (GUID)", spellcheck: 'false' });
  const customerInput = input({ placeholder: "Customer's user id (GUID)", spellcheck: 'false' });

  function selectCustomer(c) {
    selectedCustomer = c;
    if (c.walletId) walletInput.value = c.walletId;
    customerInput.value = c.id;
    pickedBanner.replaceChildren(alertBox('info',
      h('b', null, `${c.fullName}`), ` (${c.email || c.phoneNumber || c.id}) · `,
      h('span', { class: 'mono' }, c.verificationLevel)));
    searchList.replaceChildren();
  }

  const searchForm = h('form', {
    class: 'toolbar',
    onsubmit: async (e) => {
      e.preventDefault();
      searchList.replaceChildren();
      try {
        searchResults = await busy(searchBtn, () => agent.customers(searchInput.value.trim()));
        if (!searchResults.length) {
          searchList.append(alertBox('warn', 'No active customers matched your search.'));
          return;
        }
        searchList.append(h('div', { class: 'table-wrap', style: 'margin-top:10px' }, h('table', null,
          h('thead', null, h('tr', null, ['Customer', 'Level', 'Wallet', ''].map(t => h('th', null, t)))),
          h('tbody', null, searchResults.map(c => h('tr', null,
            h('td', null, h('b', null, c.fullName), h('div', { class: 'muted mono' }, c.email || c.phoneNumber || c.id)),
            h('td', null, badge(c.verificationLevel)),
            h('td', { class: 'mono muted' }, c.walletId || '—'),
            h('td', { class: 'right' }, h('button', { class: 'btn btn-outline btn-sm', type: 'button', onclick: () => selectCustomer(c) }, 'Select'))))))));
      } catch (err) {
        searchList.append(alertBox('error', err.message));
      }
    },
  }, searchInput, searchBtn);

  // --- Cash top-up ---
  const topUpAmount = input({ type: 'number', min: '0.01', step: '0.01', placeholder: '0.00' });
  const topUpOut = h('div');
  const topUpBtn = h('button', { class: 'btn btn-primary', type: 'button' }, 'Record cash top-up');
  topUpBtn.addEventListener('click', async () => {
    topUpOut.replaceChildren();
    if (!GUID.test(walletInput.value.trim())) return topUpOut.append(alertBox('error', 'Enter a valid customer wallet id.'));
    try {
      const r = await busy(topUpBtn, () => wallets.topUp(walletInput.value.trim(), Number(Number(topUpAmount.value).toFixed(2)), 'AGENT_CASH'));
      topUpOut.append(alertBox('ok', `Credited ${money(r.amount)}. Customer available balance is now ${money(r.availableBalance)}.`));
      toast('Cash top-up recorded');
    } catch (e) { topUpOut.append(alertBox('error', e.message)); }
  });

  // --- Pay bill on behalf of customer ---
  const payableServices = billers.flatMap(b => b.services.map(s => ({ biller: b, service: s })));
  const svcSelect = h('select', { class: 'select' },
    payableServices.map(({ biller, service }) => h('option', { value: service.id }, `${biller.name} · ${service.name}`)));
  const dynamicInputs = h('div');
  const payAmount = input({ type: 'number', step: '0.01', min: '0.01', placeholder: '0.00 (optional for ElectroCo/AquaCo)' });
  const payOut = h('div');
  const inquiryOut = h('div');
  let inputValues = {};
  let currentInquiry = null;
  let idempotencyKey = null;

  const selectedEntry = () => payableServices.find(x => x.service.id === svcSelect.value) || null;

  function renderServiceInputs() {
    currentInquiry = null;
    idempotencyKey = null;
    inquiryOut.replaceChildren();
    inputValues = {};
    const entry = selectedEntry();
    if (!entry) return clear(dynamicInputs);
    clear(dynamicInputs).append(
      entry.service.inputFields.map(f => field(
        f.label + (f.required ? '' : ' (optional)'),
        input({
          placeholder: f.pattern ? `Format: ${f.pattern}` : f.label,
          oninput: (e) => { inputValues[f.name] = e.target.value; currentInquiry = null; inquiryOut.replaceChildren(); },
        }))));
  }
  svcSelect.addEventListener('change', renderServiceInputs);
  renderServiceInputs();

  const inquireBtn = h('button', { class: 'btn btn-outline', type: 'button' }, 'Check bill & fee');
  inquireBtn.addEventListener('click', async () => {
    payOut.replaceChildren();
    inquiryOut.replaceChildren();
    const entry = selectedEntry();
    if (!entry) return payOut.append(alertBox('error', 'No active services available.'));
    const cleaned = Object.fromEntries(Object.entries(inputValues).map(([k, v]) => [k, String(v).trim()]).filter(([, v]) => v !== ''));
    try {
      const q = await busy(inquireBtn, () => payments.inquiry(entry.service.id, cleaned, payAmount.value === '' ? null : Number(payAmount.value)));
      currentInquiry = { serviceId: entry.service.id, inputs: cleaned, ...q };
      idempotencyKey = newKey();
      const estCommission = Math.round(q.fee * 0.40 * 100) / 100;
      const confirmBtn = h('button', { class: 'btn btn-accent', type: 'button' }, `Pay ${money(q.total)} for customer`);
      confirmBtn.addEventListener('click', async () => {
        payOut.replaceChildren();
        const cid = customerInput.value.trim();
        if (!GUID.test(cid)) return payOut.append(alertBox('error', 'Select a customer or enter a valid customer user id.'));
        try {
          const p = await busy(confirmBtn, () => agent.pay(cid, currentInquiry.serviceId, currentInquiry.inputs, currentInquiry.amount, idempotencyKey));
          payOut.append(alertBox(p.status === 'COMPLETED' ? 'ok' : p.status === 'REJECTED' || p.status === 'FAILED' || p.status === 'REFUNDED' ? 'error' : 'info',
            h('b', null, `${p.reference} · ${p.status}`),
            p.commission != null ? ` · Commission earned: ${money(p.commission)}` : '',
            p.failureReason ? ` · ${p.failureReason}` : ` · ${p.message}`));
          toast(`Payment ${p.status.toLowerCase()}`);
          await refreshBalance();
          await refreshHistory();
        } catch (err) {
          payOut.append(alertBox('error', err.message));
        }
      });
      inquiryOut.append(h('div', { class: 'card card-pad', style: 'margin:12px 0;box-shadow:none' },
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Bill amount'), h('span', null, money(q.amount))),
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Service fee'), h('span', null, money(q.fee))),
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Estimated commission (40%)'), h('span', { class: 'amt-pos' }, money(estCommission))),
        h('div', { class: 'summary-row total' }, h('span', null, 'Total debited from customer'), h('span', null, money(q.total))),
        h('div', { class: 'row', style: 'justify-content:flex-end;margin-top:12px' }, confirmBtn)));
    } catch (err) {
      payOut.append(alertBox('error', err.message));
    }
  });

  // --- Recent agent payments ---
  const historyCard = h('div', { class: 'card' });
  function drawHistory() {
    clear(historyCard).append(
      h('div', { class: 'card-head' }, h('h2', null, 'Recent agent payments')),
      history.length === 0 ? emptyState('No agent payments yet', 'Bills you pay on behalf of customers appear here.', 'send') :
        h('div', { class: 'table-wrap' }, h('table', null,
          h('thead', null, h('tr', null, ['Reference', 'Customer', 'Service', 'Total', 'Commission', 'Status', 'Date'].map(t => h('th', null, t)))),
          h('tbody', null, history.map(p => h('tr', null,
            h('td', { class: 'mono' }, p.reference),
            h('td', null, p.customerName),
            h('td', null, p.serviceName),
            h('td', { class: 'nowrap' }, money(p.total)),
            h('td', { class: 'nowrap amt-pos' }, p.commission != null ? money(p.commission) : '—'),
            h('td', null, badge(p.status)),
            h('td', { class: 'muted nowrap' }, dateTime(p.createdAt))))))));
  }
  async function refreshHistory() {
    history = await agent.payments().catch(() => []);
    drawHistory();
  }
  drawHistory();

  clear(content).append(h('div', { class: 'stack' },
    h('div', { class: 'card balance' },
      h('div', { class: 'label' }, 'Your commission wallet'),
      balanceVal),
    h('div', { class: 'card card-pad' },
      h('h2', null, 'Find customer'),
      searchForm, pickedBanner, searchList),
    h('div', { class: 'grid cols-2' },
      h('div', { class: 'card card-pad' },
        h('h2', null, 'Pay bill for customer'),
        payOut,
        field('Customer user id', customerInput),
        field('Service', svcSelect),
        dynamicInputs,
        field('Amount (EGP)', payAmount),
        inquireBtn,
        inquiryOut),
      h('div', { class: 'card card-pad' },
        h('h2', null, 'Cash top-up'),
        topUpOut,
        field('Customer wallet id', walletInput),
        field('Amount (EGP)', topUpAmount),
        topUpBtn)),
    historyCard));
}
