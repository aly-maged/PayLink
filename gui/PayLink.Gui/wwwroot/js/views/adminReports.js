import { admin } from '../api.js';
import { h, clear, money, dateTime, pretty, badge, input, busy, alertBox, emptyState, today } from '../ui.js';

/** FR-28: Admin daily statistics (totals from ledger entries and failures per biller). */
export async function stats(ctx) {
  const { content } = ctx;
  ctx.setHeader('Daily statistics', 'Payments, fees earned, commissions paid, and failures per biller (Africa/Cairo day)');

  let date = today();
  const dateInput = input({ type: 'date', value: date });
  const loadBtn = h('button', { class: 'btn btn-primary', type: 'submit' }, 'Load');
  const body = h('div');

  async function refresh() {
    clear(body).append(h('div', { class: 'card card-pad muted' }, 'Loading daily statistics…'));
    try {
      const s = await admin.dailyStats(date);

      const metrics = h('div', { class: 'grid cols-2' },
        metricCard('Completed payments', `${s.completedCount}`, `Bill total ${money(s.totalPaymentsAmount)} · Collected ${money(s.totalCollectedAmount)}`),
        metricCard('Fees earned', money(s.feesEarned), 'Credited to PayLink system wallet'),
        metricCard('Commissions paid', money(s.commissionsPaid), 'Credited to agent wallets (40% of fee)'),
        metricCard('Biller failures', `${s.failedCount}`, `Rejected pre-biller: ${s.rejectedCount} · Approved refunds: ${s.refundsApprovedCount} (${money(s.refundsApprovedAmount)})`)
      );

      const billerTable = s.byBiller.length === 0
        ? emptyState('No billers', 'No biller activity recorded.', 'building')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Biller', 'Completed', 'Bill volume', 'Fees earned', 'Commissions', 'Failed', 'Rejected'].map(t => h('th', null, t)))),
            h('tbody', null, s.byBiller.map(b => h('tr', null,
              h('td', null, h('b', null, b.billerName), h('div', { class: 'muted mono' }, b.billerCode)),
              h('td', null, b.completedCount),
              h('td', { class: 'nowrap' }, money(b.completedAmount)),
              h('td', { class: 'nowrap amt-pos' }, money(b.feesEarned)),
              h('td', { class: 'nowrap' }, money(b.commissionsPaid)),
              h('td', null, b.failedCount > 0 ? h('span', { class: 'badge red' }, String(b.failedCount)) : '0'),
              h('td', null, String(b.rejectedCount))
            )))
          ));

      const billerCard = h('div', { class: 'card' },
        h('div', { class: 'card-head' }, h('h2', null, `Breakdown by biller · ${s.date}`)),
        billerTable
      );

      clear(body).append(h('div', { class: 'stack' }, metrics, billerCard));
    } catch (e) {
      clear(body).append(alertBox('error', e.message));
    }
  }

  const form = h('form', {
    class: 'toolbar',
    onsubmit: async (e) => {
      e.preventDefault();
      if (!dateInput.value) return;
      date = dateInput.value;
      await busy(loadBtn, refresh);
    },
  }, dateInput, loadBtn);

  clear(content).append(h('div', { class: 'stack' }, form, body));
  await refresh();
}

function metricCard(label, value, hint) {
  return h('div', { class: 'card card-pad' },
    h('div', { class: 'muted', style: 'font-size:13px;margin-bottom:6px' }, label),
    h('div', { style: 'font-size:24px;font-weight:700;margin-bottom:4px' }, value),
    h('div', { class: 'muted', style: 'font-size:12.5px' }, hint));
}

/** Audit log viewing for admins (FR-25). */
export async function auditLogs(ctx) {
  const { content } = ctx;
  ctx.setHeader('Audit logs', 'Immutable, append-only record of money movements and administrative actions');

  const search = input({ placeholder: 'Search reason, actor, action, or entity id' });
  const entityType = input({ placeholder: 'Entity type (e.g. User, Wallet, Refund)', style: 'max-width:210px' });
  const action = input({ placeholder: 'Action (e.g. LIMIT_SETTING_UPDATED)', style: 'max-width:230px' });
  const from = input({ type: 'date', title: 'From date' });
  const to = input({ type: 'date', title: 'To date' });
  const goBtn = h('button', { class: 'btn btn-primary', type: 'submit' }, 'Filter');
  const clearBtn = h('button', { class: 'btn btn-outline', type: 'button' }, 'Reset');

  let offset = 0;
  const limit = 50;
  const listCard = h('div', { class: 'card' });
  const pager = h('div', { class: 'row between' });

  async function load() {
    clear(listCard).append(h('div', { class: 'card-pad muted' }, 'Loading audit logs…'));
    try {
      const page = await admin.auditLogs({
        search: search.value,
        entityType: entityType.value,
        action: action.value,
        from: from.value,
        to: to.value,
        limit,
        offset,
      });

      const table = page.items.length === 0
        ? emptyState('No matching audit logs', 'Try clearing or widening your filters.', 'shield')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['When', 'Who', 'Action', 'Entity', 'Why'].map(t => h('th', null, t)))),
            h('tbody', null, page.items.map(a => h('tr', null,
              h('td', { class: 'muted nowrap' }, dateTime(a.when)),
              h('td', null,
                a.actorName ? [h('b', null, a.actorName), a.actorRole ? h('span', { class: 'muted' }, ` (${a.actorRole})`) : null] : h('span', { class: 'mono' }, a.who),
                a.actorName ? h('div', { class: 'muted mono', style: 'font-size:11.5px' }, a.who) : null),
              h('td', null, badge(actionTone(a.action)), h('div', { class: 'mono muted', style: 'font-size:11.5px;margin-top:2px' }, a.action)),
              h('td', null, h('b', null, a.entityType), h('div', { class: 'mono muted', style: 'font-size:11.5px' }, a.entityId)),
              h('td', null, a.why, a.ledgerEntryId ? h('div', { class: 'mono muted', style: 'font-size:11.5px' }, `Ledger: ${a.ledgerEntryId}`) : null)
            )))
          ));

      clear(listCard).append(
        h('div', { class: 'card-head' },
          h('h2', null, 'Audit entries'),
          h('span', { class: 'muted' }, `${page.totalCount} total`)),
        table
      );

      const start = page.totalCount === 0 ? 0 : offset + 1;
      const end = Math.min(offset + page.items.length, page.totalCount);
      clear(pager).append(
        h('span', { class: 'muted' }, `Showing ${start}–${end} of ${page.totalCount}`),
        h('div', { class: 'row' },
          h('button', { class: 'btn btn-outline btn-sm', disabled: offset === 0, onclick: () => { offset = Math.max(0, offset - limit); load(); } }, 'Previous'),
          h('button', { class: 'btn btn-outline btn-sm', disabled: offset + limit >= page.totalCount, onclick: () => { offset += limit; load(); } }, 'Next')));
    } catch (e) {
      clear(listCard).append(alertBox('error', e.message));
      clear(pager);
    }
  }

  const form = h('form', {
    class: 'toolbar',
    onsubmit: async (e) => {
      e.preventDefault();
      offset = 0;
      await busy(goBtn, load);
    },
  }, search, entityType, action, from, to, goBtn, clearBtn);

  clearBtn.addEventListener('click', () => {
    search.value = ''; entityType.value = ''; action.value = ''; from.value = ''; to.value = '';
    offset = 0;
    load();
  });

  clear(content).append(h('div', { class: 'stack' }, form, listCard, pager));
  await load();
}

function actionTone(action) {
  if (action.includes('FAILED') || action.includes('LOCKED') || action.includes('BLOCKED') || action.includes('DECLINED') || action.includes('REJECTED') || action.includes('DISABLED'))
    return 'FAILED';
  if (action.includes('APPROVED') || action.includes('CREATED') || action.includes('ENABLED') || action.includes('COMPLETED'))
    return 'COMPLETED';
  return pretty(action);
}
