import { admin } from '../api.js';
import { h, clear, money, pretty, field, input, modal, busy, alertBox, toast, emptyState, today } from '../ui.js';

/** Admin configuration: edit limits, service fee rules, and zero-fee promotions without redeployment (FR-24). */
export async function render(ctx) {
  const { content } = ctx;
  ctx.setHeader('Fees & limits', 'Edit transaction limits, fee rules, and biller promotions without redeployment');
  let [cfg, billers] = await Promise.all([admin.config(), admin.billers()]);

  const reload = async () => {
    [cfg, billers] = await Promise.all([admin.config(), admin.billers()]);
    draw();
  };

  function draw() {
    const limitsCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Transaction limits')),
      h('div', { class: 'table-wrap' }, h('table', null,
        h('thead', null, h('tr', null, ['Limit', 'Level', 'Value', ''].map(t => h('th', null, t)))),
        h('tbody', null, cfg.limits.map(l => h('tr', null,
          h('td', null, h('b', null, pretty(l.kind))),
          h('td', null, l.verificationLevel ? pretty(l.verificationLevel) : 'All customers'),
          h('td', { class: 'nowrap' }, money(l.value)),
          h('td', { class: 'right' }, h('button', { class: 'btn btn-outline btn-sm', onclick: () => editLimitModal(l) }, 'Edit'))
        )))
      ))
    );

    const feesCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Service fee rules')),
      h('div', { class: 'table-wrap' }, h('table', null,
        h('thead', null, h('tr', null, ['Service', 'Strategy', 'Rule', ''].map(t => h('th', null, t)))),
        h('tbody', null, cfg.feeRules.map(f => h('tr', null,
          h('td', null, h('b', null, `${f.billerName} · ${f.serviceName}`), h('div', { class: 'muted mono' }, f.serviceCode)),
          h('td', null, f.strategy ? pretty(f.strategy) : 'Not configured'),
          h('td', { class: 'muted' }, formatFeeRule(f)),
          h('td', { class: 'right' }, h('button', { class: 'btn btn-outline btn-sm', onclick: () => editFeeModal(f) }, 'Edit'))
        )))
      ))
    );

    const promosCard = h('div', { class: 'card' },
      h('div', { class: 'card-head' },
        h('h2', null, 'Zero-fee promotions'),
        h('button', { class: 'btn btn-primary btn-sm', onclick: () => promotionModal(null) }, '+ New promotion')),
      cfg.promotions.length === 0
        ? emptyState('No promotions', 'Create a zero-fee promotion window for a biller.', 'clock')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Biller', 'Start date', 'End date', ''].map(t => h('th', null, t)))),
            h('tbody', null, cfg.promotions.map(p => h('tr', null,
              h('td', null, h('b', null, p.billerName), h('span', { class: 'muted mono' }, ` (${p.billerCode})`)),
              h('td', { class: 'mono' }, p.startDate),
              h('td', { class: 'mono' }, p.endDate),
              h('td', { class: 'right nowrap' }, h('div', { class: 'row', style: 'justify-content:flex-end' },
                h('button', { class: 'btn btn-outline btn-sm', onclick: () => promotionModal(p) }, 'Edit'),
                h('button', { class: 'btn btn-danger btn-sm', onclick: () => removePromotionModal(p) }, 'Remove')))
            )))
          ))
    );

    clear(content).append(h('div', { class: 'stack' }, limitsCard, feesCard, promosCard));
  }

  function editLimitModal(l) {
    const val = input({ type: 'number', step: '0.01', min: '0.01', value: l.value });
    const reason = input({ placeholder: 'Why are you changing this limit?' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({
      title: `Edit ${pretty(l.kind)}${l.verificationLevel ? ` (${pretty(l.verificationLevel)})` : ''}`,
      body: h('div', null, err, field('Value (EGP)', val), field('Audit reason', reason)),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save],
    });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        await busy(save, () => admin.updateLimit({ kind: l.kind, verificationLevel: l.verificationLevel, value: Number(val.value), reason: reason.value.trim() }));
        m.close(); toast('Limit updated'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function editFeeModal(f) {
    const strategy = h('select', { class: 'select' },
      ['FIXED', 'PERCENTAGE', 'TIERED'].map(s => h('option', { value: s, selected: (f.strategy || 'FIXED') === s }, pretty(s))));
    const fixedFee = input({ type: 'number', step: '0.01', min: '0', value: f.fixedFee ?? '2.50' });
    const percentage = input({ type: 'number', step: '0.0001', min: '0', max: '1', value: f.percentage ?? '0.0150' });
    const minimumFee = input({ type: 'number', step: '0.01', min: '0', value: f.minimumFee ?? '1.00' });
    const tierThreshold = input({ type: 'number', step: '0.01', min: '0.01', value: f.tierThreshold ?? '200.00' });
    const tierLowFee = input({ type: 'number', step: '0.01', min: '0', value: f.tierLowFee ?? '2.00' });
    const tierHighFee = input({ type: 'number', step: '0.01', min: '0', value: f.tierHighFee ?? '4.00' });
    const reason = input({ placeholder: 'Why are you updating this fee rule?' });
    const fieldsHolder = h('div');

    const drawFields = () => {
      const s = strategy.value;
      if (s === 'FIXED') fieldsHolder.replaceChildren(field('Fixed fee (EGP)', fixedFee));
      else if (s === 'PERCENTAGE') fieldsHolder.replaceChildren(
        field('Rate (decimal, e.g. 0.015 for 1.5%)', percentage),
        field('Minimum fee (EGP)', minimumFee));
      else fieldsHolder.replaceChildren(
        field('Threshold (EGP)', tierThreshold),
        field('Fee up to threshold (EGP)', tierLowFee),
        field('Fee above threshold (EGP)', tierHighFee));
    };
    strategy.addEventListener('change', drawFields);
    drawFields();

    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({
      title: `Fee rule · ${f.billerName} · ${f.serviceName}`,
      body: h('div', null, err, field('Strategy', strategy), fieldsHolder, field('Audit reason', reason)),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save],
    });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      const s = strategy.value;
      const body = {
        strategy: s,
        fixedFee: s === 'FIXED' ? Number(fixedFee.value) : null,
        percentage: s === 'PERCENTAGE' ? Number(percentage.value) : null,
        minimumFee: s === 'PERCENTAGE' ? Number(minimumFee.value) : null,
        tierThreshold: s === 'TIERED' ? Number(tierThreshold.value) : null,
        tierLowFee: s === 'TIERED' ? Number(tierLowFee.value) : null,
        tierHighFee: s === 'TIERED' ? Number(tierHighFee.value) : null,
        reason: reason.value.trim(),
      };
      try {
        await busy(save, () => admin.updateFeeRule(f.serviceId, body));
        m.close(); toast('Fee rule updated'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function promotionModal(p) {
    const billerSel = h('select', { class: 'select' },
      billers.map(b => h('option', { value: b.id, selected: p?.billerId === b.id }, `${b.name} (${b.code})`)));
    const start = input({ type: 'date', value: p?.startDate ?? today() });
    const end = input({ type: 'date', value: p?.endDate ?? today() });
    const reason = input({ placeholder: 'Why are you scheduling/updating this promotion?' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({
      title: p ? 'Edit promotion' : 'New zero-fee promotion',
      body: h('div', null, err, field('Biller', billerSel),
        h('div', { class: 'grid cols-2' }, field('Start date', start), field('End date', end)),
        field('Audit reason', reason)),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save],
    });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      const body = { billerId: billerSel.value, startDate: start.value, endDate: end.value, reason: reason.value.trim() };
      try {
        await busy(save, () => p ? admin.updatePromotion(p.id, body) : admin.createPromotion(body));
        m.close(); toast('Promotion saved'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function removePromotionModal(p) {
    const reason = input({ placeholder: 'Why are you removing this promotion?' });
    const err = h('div'), del = h('button', { class: 'btn btn-danger' }, 'Remove');
    const m = modal({
      title: `Remove promotion · ${p.billerName}`,
      body: h('div', null, err, field('Audit reason', reason)),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), del],
    });
    del.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        await busy(del, () => admin.deletePromotion(p.id, reason.value.trim()));
        m.close(); toast('Promotion removed'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  draw();
}

function formatFeeRule(f) {
  if (f.strategy === 'FIXED') return `Fixed ${money(f.fixedFee)}`;
  if (f.strategy === 'PERCENTAGE') return `${(Number(f.percentage) * 100).toFixed(2)}% (min ${money(f.minimumFee)})`;
  if (f.strategy === 'TIERED') return `${money(f.tierLowFee)} up to ${money(f.tierThreshold)}, else ${money(f.tierHighFee)}`;
  return '—';
}
