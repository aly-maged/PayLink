import { support, catalog } from '../api.js';
import { recentRuns } from '../session.js';
import { h, clear, money, dateTime, pretty, badge, field, input, busy, alertBox, toast, emptyState, today, GUID, modal } from '../ui.js';

// ---------- payment lookup (history + notifications) ----------
function lookupPage(focus) {
  return {
    async render(ctx) {
      const isNotif = focus === 'notifications';
      ctx.setHeader(isNotif ? 'Notifications' : 'Payment lookup', isNotif ? 'SMS and push delivery status of a payment' : 'Find a payment by its reference');
      const ref = input({ placeholder: 'PL-…', style: 'min-width:340px', class: 'input mono' });
      const out = h('div', { style: 'margin-top:20px' });
      const go = h('button', { class: 'btn btn-primary', type: 'submit' }, 'Search');
      const form = h('form', { class: 'toolbar', onsubmit: async (e) => {
        e.preventDefault();
        const reference = ref.value.trim();
        if (!reference) return;
        out.replaceChildren();
        try { out.append(detail(await busy(go, () => support.payment(reference)), isNotif)); }
        catch (ex) { out.append(alertBox('error', ex.status === 404 ? `No payment with reference “${reference}”.` : ex.message)); }
      } }, ref, go);
      clear(ctx.content).append(form, out, isNotif ? h('p', { class: 'muted' }, 'Notifications are queued when a payment completes or fails. One attempt plus three retries are made, then the message is marked undelivered.') : null);
      ref.focus();
    },
  };
}
export const lookup = lookupPage('payments');
export const notifications = lookupPage('notifications');

function notificationsCard(list) {
  return h('div', { class: 'card' }, h('div', { class: 'card-head' }, h('h2', null, 'Notifications')),
    list.length === 0 ? emptyState('No notifications', 'None have been queued for this payment (yet).', 'bell') :
      h('div', { class: 'table-wrap' }, h('table', null, h('thead', null, h('tr', null, ['Channel', 'Template', 'Status', 'Attempts'].map(t => h('th', null, t)))),
        h('tbody', null, list.map(n => h('tr', null, h('td', null, n.channel), h('td', null, pretty(n.template)), h('td', null, badge(n.status)), h('td', null, n.attempts)))))));
}
function detail({ payment: p, history, notifications }, notifFocus) {
  const summary = h('div', { class: 'card card-pad' },
    h('div', { class: 'row between', style: 'margin-bottom:14px' }, h('h2', { class: 'mono', style: 'font-size:15px' }, p.reference), badge(p.status)),
    h('dl', { class: 'kv sm' },
      h('dt', null, 'Customer id'), h('dd', { class: 'mono' }, p.customerId), h('dt', null, 'Bill amount'), h('dd', null, money(p.amount)),
      h('dt', null, 'Service fee'), h('dd', null, money(p.fee)), h('dt', null, 'Total'), h('dd', null, money(p.total)),
      p.failureReason ? [h('dt', null, 'Reason'), h('dd', null, p.failureReason)] : null));
  const timeline = h('div', { class: 'card' }, h('div', { class: 'card-head' }, h('h2', null, 'Payment history')),
    h('div', { class: 'card-pad' }, h('ul', { class: 'timeline' }, history.map(e => h('li', null,
      h('b', null, pretty(e.eventType)), e.toStatus ? h('span', { class: 'muted' }, ` → ${pretty(e.toStatus)}`) : null,
      e.detail ? h('div', { class: 'muted' }, e.detail) : null, h('div', { class: 'faint', style: 'font-size:12px' }, dateTime(e.at)))))));
  return h('div', { class: 'stack' }, notifFocus ? [notificationsCard(notifications), summary, timeline] : [summary, timeline, notificationsCard(notifications)]);
}

// ---------- accounts ----------
export const accounts = {
  async render(ctx) {
    ctx.setHeader('Accounts', 'Block or unblock a customer account');
    const id = input({ placeholder: 'Customer user id (GUID)', class: 'input mono' });
    const out = h('div');
    const act = (blocked) => async (e) => {
      out.replaceChildren();
      const userId = id.value.trim();
      if (!GUID.test(userId)) return out.append(alertBox('error', 'Enter a valid user id.'));
      try {
        await busy(e.currentTarget, () => (blocked ? support.block(userId) : support.unblock(userId)));
        out.append(alertBox('ok', `Account ${blocked ? 'blocked' : 'unblocked'}.`)); toast(`Account ${blocked ? 'blocked' : 'unblocked'}`);
      } catch (ex) { out.append(alertBox('error', ex.status === 404 ? 'No account with that id.' : ex.message)); }
    };
    clear(ctx.content).append(h('div', { class: 'card narrow' }, h('div', { class: 'card-pad' },
      out, field('User id', id, { hint: 'A blocked account cannot make payments. Unblocking also resets its payment-velocity window.' }),
      h('div', { class: 'row' }, h('button', { class: 'btn btn-danger', onclick: act(true) }, 'Block account'), h('button', { class: 'btn btn-outline', onclick: act(false) }, 'Unblock account')))));
  },
};

// ---------- reconciliation ----------
export const reconciliation = {
  async render(ctx) {
    ctx.setHeader('Reconciliation', 'Compare a biller settlement file with PayLink payments');
    const billers = await catalog.billers().catch(() => []);
    const biller = h('select', { class: 'select' }, billers.map(b => h('option', { value: b.code }, `${b.name} (${b.code})`)));
    const date = input({ type: 'date', value: today() });
    let csv = ''; const fileName = h('span', { class: 'muted' }, 'No file chosen');
    const file = h('input', { type: 'file', accept: '.csv,text/csv', class: 'hidden', onchange: async (e) => { const f = e.target.files[0]; if (f) { csv = await f.text(); fileName.textContent = `${f.name} · ${f.size} bytes`; } } });
    const err = h('div'), report = h('div', { style: 'margin-top:22px' });
    const submit = h('button', { class: 'btn btn-primary' }, 'Run reconciliation');
    submit.addEventListener('click', async () => {
      err.replaceChildren();
      if (!biller.value) return err.append(alertBox('error', 'No billers are available.'));
      if (!csv.trim()) return err.append(alertBox('error', 'Choose a settlement CSV file (header: reference,amount,status).'));
      try {
        const r = await busy(submit, () => support.submitReconciliation(biller.value, date.value, csv));
        recentRuns.add({ id: r.id, biller: biller.value, date: date.value });
        toast('Settlement file accepted'); track(r.id);
      } catch (e) { err.append(alertBox('error', e.status === 409 ? 'This exact file was already submitted for this biller.' : [e.message, ...(e.body?.errors || [])].join(' '))); }
    });

    let timer;
    window.addEventListener('hashchange', () => clearTimeout(timer), { once: true });
    async function track(id) {
      clearTimeout(timer);
      try {
        const r = await support.reconciliation(id);
        report.replaceChildren(renderReport(r));
        if (r.status === 'PENDING') timer = setTimeout(() => track(id), 2000);
      } catch (e) { report.replaceChildren(alertBox('error', e.message)); }
    }
    const openId = input({ placeholder: 'Open a run by id', class: 'input mono' });
    const recent = recentRuns.list();
    clear(ctx.content).append(h('div', { class: 'stack' },
      h('div', { class: 'card narrow' }, h('div', { class: 'card-pad' }, err,
        field('Biller', biller), field('Business date', date, { hint: 'Cairo business date the file covers.' }),
        field('Settlement file', h('div', { class: 'row' }, h('button', { class: 'btn btn-outline btn-sm', onclick: () => file.click() }, 'Choose CSV…'), fileName, file),
          { hint: 'Header reference,amount,status — amount without the PayLink fee; status SETTLED or FAILED. Max 10,000 records.' }),
        h('div', { class: 'row', style: 'justify-content:flex-end' }, submit))),
      h('div', { class: 'toolbar' }, openId, h('button', { class: 'btn btn-outline', onclick: () => GUID.test(openId.value.trim()) ? track(openId.value.trim()) : toast('Enter a valid run id.', 'error') }, 'Open'),
        recent.length ? h('span', { class: 'muted' }, 'Recent: ') : null,
        recent.slice(0, 4).map(r => h('button', { class: 'chip', onclick: () => track(r.id) }, `${r.biller} · ${r.date}`))),
      report));
  },
};

function renderReport(r) {
  const pending = r.status === 'PENDING';
  return h('div', { class: 'stack' },
    h('div', { class: 'card card-pad' }, h('div', { class: 'row between', style: 'margin-bottom:12px' },
      h('h2', { style: 'font-size:16px' }, `${r.biller} · ${r.businessDate}`), badge(r.status)),
      pending ? alertBox('info', h('span', { class: 'spinner', style: 'margin-right:8px' }), 'The report is being prepared…') : null,
      r.error ? alertBox('error', r.error) : null,
      h('dl', { class: 'kv sm' }, h('dt', null, 'Run id'), h('dd', { class: 'mono' }, r.id), h('dt', null, 'Submitted'), h('dd', null, dateTime(r.submittedAt)),
        h('dt', null, 'Completed'), h('dd', null, dateTime(r.completedAt)), h('dt', null, 'Records'), h('dd', null, r.totalRecords),
        h('dt', null, 'Matched'), h('dd', null, r.matchedRecords ?? '—'), h('dt', null, 'Differences'), h('dd', null, r.discrepancies.length))),
    pending ? null : h('div', { class: 'card' }, h('div', { class: 'card-head' }, h('h2', null, 'Differences')),
      r.discrepancies.length === 0 ? emptyState('No differences', 'Every record matches.', 'check') :
        h('div', { class: 'table-wrap' }, h('table', null,
          h('thead', null, h('tr', null, ['Reference', 'Type', 'File', 'PayLink', 'Review'].map(t => h('th', null, t)))),
          h('tbody', null, r.discrepancies.map(d => h('tr', null,
            h('td', { class: 'mono' }, d.reference), h('td', null, pretty(d.type)),
            h('td', null, d.fileAmount != null ? money(d.fileAmount) : '—', d.fileStatus ? h('div', { class: 'muted' }, d.fileStatus) : null),
            h('td', null, d.paylinkAmount != null ? money(d.paylinkAmount) : '—', d.paylinkStatus ? h('div', { class: 'muted' }, d.paylinkStatus) : null),
            h('td', null, badge(d.reviewStatus)))))))),
    h('p', { class: 'muted', style: 'font-size:12.5px' }, 'Reconciliation only reports differences; it never changes a payment or moves money.'));
}

// ---------- refund requests (FR-27) ----------
export const refunds = {
  async render(ctx) {
    ctx.setHeader('Refund requests', 'Approve or decline customer refund requests for completed payments');
    let statusFilter = 'PENDING';
    const listCard = h('div', { class: 'card' });

    const load = async () => {
      const items = await support.refundRequests(statusFilter === 'ALL' ? '' : statusFilter);
      listCard.replaceChildren(
        items.length === 0 ? emptyState('No refund requests', `No ${statusFilter.toLowerCase()} refund requests.`, 'undo') :
          h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Payment', 'Customer', 'Reason', 'Amount', 'Status', ''].map(t => h('th', null, t)))),
            h('tbody', null, items.map(r => h('tr', null,
              h('td', null, h('b', null, r.serviceName), h('div', { class: 'mono muted' }, r.paymentReference)),
              h('td', null, r.customerName, h('div', { class: 'muted mono' }, r.customerEmail || r.customerId)),
              h('td', null, r.requestReason || '—', r.decisionReason ? h('div', { class: 'muted', style: 'font-size:12px' }, `Decision: ${r.decisionReason}`) : null),
              h('td', { class: 'nowrap' }, money(r.amount)),
              h('td', null, badge(r.status)),
              h('td', { class: 'right nowrap' }, r.status === 'PENDING'
                ? h('div', { class: 'row', style: 'justify-content:flex-end' },
                    h('button', { class: 'btn btn-primary btn-sm', onclick: () => decideModal(r, true) }, 'Approve'),
                    h('button', { class: 'btn btn-danger btn-sm', onclick: () => decideModal(r, false) }, 'Decline'))
                : h('span', { class: 'muted' }, dateTime(r.decidedAt)))))))));
    };

    function decideModal(r, approve) {
      const reason = input({ placeholder: approve ? 'Reason for approving refund' : 'Reason for declining refund' });
      const err = h('div');
      const go = h('button', { class: `btn ${approve ? 'btn-primary' : 'btn-danger'}` }, approve ? 'Approve & credit wallet' : 'Decline request');
      const m = modal({
        title: `${approve ? 'Approve' : 'Decline'} refund · ${r.paymentReference}`,
        body: h('div', null, err,
          h('p', { class: 'muted', style: 'margin-bottom:12px' }, `${r.customerName} · ${money(r.amount)} · Customer reason: ${r.requestReason || '—'}`),
          field('Decision reason', reason)),
        footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), go],
      });
      go.addEventListener('click', async () => {
        err.replaceChildren();
        try {
          await busy(go, () => approve ? support.approveRefund(r.id, reason.value.trim()) : support.rejectRefund(r.id, reason.value.trim()));
          m.close(); toast(approve ? 'Refund approved and credited' : 'Refund declined'); await load();
        } catch (e) { err.append(alertBox('error', e.message)); }
      });
    }

    const chips = h('div', { class: 'chips' }, ['PENDING', 'APPROVED', 'DECLINED', 'ALL'].map(s =>
      h('button', {
        class: `chip ${s === statusFilter ? 'active' : ''}`,
        onclick: async (e) => {
          statusFilter = s;
          chips.querySelectorAll('.chip').forEach(c => c.classList.toggle('active', c === e.currentTarget));
          await load();
        },
      }, pretty(s))));

    clear(ctx.content).append(h('div', { class: 'stack' }, h('div', { class: 'toolbar' }, chips), listCard));
    await load();
  },
};
