import { catalog, payments } from '../api.js';
import { trackedPayments } from '../session.js';
import { h, icon, clear, money, field, input, busy, alertBox, skeleton, emptyState, badge, newKey, pretty } from '../ui.js';
import { topUp } from './dashboard.js';

const STEPS = ['Biller', 'Details', 'Review', 'Result'];
const PENDING = new Set(['UNKNOWN', 'SENT_TO_BILLER', 'FUNDS_HELD', 'INITIATED']);

export async function render(ctx) {
  const { content, session } = ctx;
  ctx.setHeader('Pay a bill', 'Choose a biller, enter the details and confirm');
  clear(content).append(skeleton(3));
  const billers = await catalog.billers();

  const s = { step: 0, query: '', biller: null, service: null, values: {}, amount: '', errors: {}, error: null,
    inquiry: null, key: null, result: null, payError: null, poll: null };
  const stopPolling = () => { clearTimeout(s.poll); s.poll = null; };
  window.addEventListener('hashchange', stopPolling, { once: true });

  function stepper() {
    return h('div', { class: 'stepper' }, STEPS.flatMap((label, i) => [
      i ? h('span', { class: 'step-sep' }) : null,
      h('span', { class: `step ${i === s.step ? 'active' : i < s.step ? 'done' : ''}` }, h('i', null, i < s.step ? '✓' : i + 1), label)]));
  }
  const reset = () => { stopPolling(); Object.assign(s, { step: 0, biller: null, service: null, values: {}, amount: '', errors: {}, error: null, inquiry: null, key: null, result: null, payError: null }); draw(); };

  function draw() {
    clear(content).append(h('div', { class: 'narrow-wrap' }, stepper(), [pickBiller, details, review, result][s.step]()));
  }

  // 1 — biller
  function pickBiller() {
    if (!billers.length) return h('div', { class: 'card' }, emptyState('No billers available', 'Billers appear here once an administrator activates them.', 'building'));
    const search = input({ placeholder: 'Search billers', value: s.query, oninput: (e) => { s.query = e.target.value; grid(); } });
    const holder = h('div');
    const grid = () => {
      const list = billers.filter(b => b.name.toLowerCase().includes(s.query.toLowerCase()) && b.services.length);
      holder.replaceChildren(list.length ? h('div', { class: 'biller-grid' }, list.map(b =>
        h('button', { class: 'biller', onclick: () => { s.biller = b; s.service = b.services.length === 1 ? b.services[0] : null; s.values = {}; s.errors = {}; s.step = 1; draw(); } },
          h('div', { class: 'logo' }, b.name.slice(0, 2).toUpperCase()), h('b', null, b.name),
          h('small', null, b.services.map(x => x.name).join(' · '))))) : emptyState('No match', 'Try a different name.', 'search'));
    };
    grid();
    return h('div', null, h('div', { class: 'toolbar' }, search), holder);
  }

  // 2 — details
  function details() {
    const b = s.biller, svc = s.service;
    const serviceSelect = b.services.length > 1 ? field('Service', (() => {
      const sel = h('select', { class: 'select', onchange: (e) => { s.service = b.services.find(x => x.id === e.target.value) || null; s.values = {}; s.errors = {}; draw(); } },
        h('option', { value: '' }, 'Select a service'), b.services.map(x => h('option', { value: x.id, selected: svc?.id === x.id }, x.name)));
      return sel;
    })()) : null;

    const inputs = svc ? svc.inputFields.map(f => field(f.label + (f.required ? '' : ' (optional)'),
      input({ value: s.values[f.name] ?? '', inputmode: f.type === 'number' ? 'numeric' : null, autocomplete: 'off',
        class: `input ${s.errors[f.name] ? 'invalid' : ''}`, oninput: (e) => { s.values[f.name] = e.target.value; } }),
      { error: s.errors[f.name] })) : [];

    const amount = svc ? field('Amount (EGP)', input({ type: 'number', step: '0.01', min: svc.minAmount, max: svc.maxAmount, value: s.amount, placeholder: '0.00',
      class: `input ${s.errors.amount ? 'invalid' : ''}`, oninput: (e) => { s.amount = e.target.value; } }),
      { hint: `Between ${money(svc.minAmount)} and ${money(svc.maxAmount)}. Billers that look up your bill ignore this and use the amount they report.`, error: s.errors.amount }) : null;

    const next = h('button', { class: 'btn btn-primary', disabled: !svc, onclick: async () => {
      if (!validate()) return draw();
      try {
        s.error = null;
        s.inquiry = await busy(next, () => payments.inquiry(svc.id, cleanInputs(), s.amount === '' ? null : Number(s.amount)));
        s.key = newKey(); s.payError = null; s.step = 2; await ctx.refreshWallet(); draw();
      } catch (e) {
        if (/amount is required/i.test(e.message)) s.errors.amount = 'This biller needs you to enter the amount.'; else s.error = e.message;
        draw();
      }
    } }, 'Continue');

    return h('div', { class: 'card narrow' },
      h('div', { class: 'card-head' }, h('h2', null, b.name), h('button', { class: 'link-btn', onclick: () => { s.step = 0; draw(); } }, 'Change biller')),
      h('div', { class: 'card-pad' }, s.error ? alertBox('error', s.error) : null, serviceSelect, inputs, amount,
        h('div', { class: 'row', style: 'justify-content:flex-end;margin-top:8px' }, next)));
  }
  const cleanInputs = () => Object.fromEntries(Object.entries(s.values).map(([k, v]) => [k, String(v).trim()]).filter(([, v]) => v !== ''));
  function validate() {
    s.errors = {}; const svc = s.service;
    for (const f of svc.inputFields) {
      const v = String(s.values[f.name] ?? '').trim();
      if (!v) { if (f.required) s.errors[f.name] = `${f.label} is required.`; continue; }
      let ok = true; try { if (f.pattern) ok = new RegExp(f.pattern).test(v); } catch { /* server decides */ }
      if (!ok) s.errors[f.name] = `${f.label} is not in the expected format.`;
      else if (f.type === 'number' && !/^\d+(\.\d+)?$/.test(v)) s.errors[f.name] = `${f.label} must be a number.`;
    }
    if (s.amount !== '') {
      const a = Number(s.amount);
      if (!(a > 0) || Math.abs(a * 100 - Math.round(a * 100)) > 1e-6) s.errors.amount = 'Use a positive amount with at most two decimals.';
      else if (a < svc.minAmount || a > svc.maxAmount) s.errors.amount = `Amount must be between ${money(svc.minAmount)} and ${money(svc.maxAmount)}.`;
    }
    return Object.keys(s.errors).length === 0;
  }

  // 3 — review & confirm
  function review() {
    const q = s.inquiry, svc = s.service, available = ctx.wallet?.availableBalance ?? 0;
    const short = q.total > available;
    const confirm = h('button', { class: 'btn btn-accent', disabled: short, onclick: async () => {
      s.payError = null;
      try {
        // Same idempotency key on every retry of this review: the API will never create a second payment.
        const p = await busy(confirm, () => payments.pay(svc.id, cleanInputs(), q.amount, s.key));
        trackedPayments.add(session.actorId, { id: p.id, reference: p.reference, at: new Date().toISOString(), service: `${s.biller.name} · ${svc.name}` });
        s.result = p; s.step = 3; ctx.refreshWallet(); draw();
        if (PENDING.has(p.status)) schedulePoll();
      } catch (e) { s.payError = e.status === 0 || e.status === 502
          ? `${e.message} Your payment may or may not have been created. You can press Confirm again safely: it uses the same payment request, so it cannot be charged twice.`
          : e.message; draw(); }
    } }, `Pay ${money(q.total)}`);

    return h('div', { class: 'card narrow' },
      h('div', { class: 'card-head' }, h('h2', null, 'Review your payment')),
      h('div', { class: 'card-pad' },
        s.payError ? alertBox('error', s.payError) : null,
        short ? alertBox('warn', `Your available balance (${money(available)}) is lower than the total. `, h('button', { class: 'link-btn', onclick: () => topUp(ctx) }, 'Add funds')) : null,
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Biller'), h('span', null, s.biller.name)),
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Service'), h('span', null, svc.name)),
        svc.inputFields.filter(f => s.values[f.name]).map(f => h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, f.label), h('span', { class: 'mono' }, String(s.values[f.name]).trim()))),
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Bill amount'), h('span', null, money(q.amount))),
        h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, 'Service fee'), h('span', null, money(q.fee))),
        h('div', { class: 'summary-row total' }, h('span', null, 'Total'), h('span', null, money(q.total))),
        h('div', { class: 'row', style: 'justify-content:space-between;margin-top:20px' },
          h('button', { class: 'btn btn-outline', onclick: () => { s.step = 1; draw(); } }, 'Back'), confirm)));
  }

  // 4 — result, always the status the backend reports
  function result() {
    const p = s.result;
    const kind = p.status === 'COMPLETED' ? 'ok' : PENDING.has(p.status) ? 'wait' : 'bad';
    const ic = kind === 'ok' ? 'check' : kind === 'wait' ? 'clock' : 'x';
    const title = { COMPLETED: 'Payment completed', REJECTED: 'Payment rejected', REFUNDED: 'Payment failed — refunded', FAILED: 'Payment failed' }[p.status] || 'Payment is being processed';
    return h('div', { class: 'card narrow' }, h('div', { class: `result ${kind}` },
      h('div', { class: 'icon' }, icon(ic)), h('h2', null, title), p.message && p.message !== title + '.' ? h('p', { class: 'muted' }, p.message) : null,
      kind === 'wait' ? h('p', { class: 'muted', style: 'margin-top:8px' }, 'This page updates automatically. You do not need to pay again.') : null,
      h('div', { style: 'margin:22px 0;text-align:left' },
        row('Status', badge(p.status)), row('Reference', h('span', { class: 'mono' }, p.reference)),
        row('Bill amount', money(p.amount)), row('Service fee', money(p.fee)), row('Total', money(p.total)),
        p.failureReason ? row('Reason', p.failureReason) : null),
      h('div', { class: 'row', style: 'justify-content:center' },
        h('button', { class: 'btn btn-outline', onclick: reset }, 'Make another payment'),
        h('button', { class: 'btn btn-primary', onclick: () => ctx.navigate('transactions') }, 'View transactions'))));
  }
  const row = (k, v) => h('div', { class: 'summary-row' }, h('span', { class: 'muted' }, k), h('span', null, v));

  let polls = 0;
  function schedulePoll() {
    stopPolling();
    if (++polls > 60) return;
    s.poll = setTimeout(async () => {
      try {
        const p = await payments.get(s.result.id);
        const changed = p.status !== s.result.status; s.result = p;
        if (changed && s.step === 3) { draw(); ctx.refreshWallet(); }
      } catch { /* keep trying */ }
      if (PENDING.has(s.result.status) && s.step === 3) schedulePoll();
    }, 5000);
  }

  draw();
}
