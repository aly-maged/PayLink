import { admin } from '../api.js';
import { h, clear, money, pretty, badge, field, input, modal, busy, alertBox, toast, skeleton, emptyState } from '../ui.js';

export async function render(ctx) {
  const { content } = ctx;
  ctx.setHeader('Billers & services', 'Manage the catalog customers pay from');
  let billers = await admin.billers();
  const open = new Set();

  const reload = async () => { billers = await admin.billers(); draw(); };
  const act = (fn, msg) => async (e) => {
    try { await busy(e.currentTarget, fn); toast(msg); await reload(); } catch (ex) { toast(ex.message, 'error'); }
  };

  function draw() {
    clear(content).append(h('div', { class: 'stack' },
      h('div', { class: 'row between' }, h('span', { class: 'muted' }, `${billers.length} biller${billers.length === 1 ? '' : 's'}`),
        h('button', { class: 'btn btn-primary', onclick: () => billerForm() }, '+ New biller')),
      billers.length === 0 ? h('div', { class: 'card' }, emptyState('No billers yet', 'Create the first biller.', 'building')) :
        billers.map(b => h('div', { class: 'card' },
          h('div', { class: 'card-head' },
            h('div', { class: 'row' }, h('button', { class: 'x', onclick: () => { open.has(b.id) ? open.delete(b.id) : open.add(b.id); draw(); }, 'aria-label': 'Toggle' }, open.has(b.id) ? '▾' : '▸'),
              h('div', null, h('b', null, b.name), h('div', { class: 'muted mono' }, `${b.code} · adapter ${b.adapterKey}`)), badge(b.status)),
            h('div', { class: 'row' },
              h('button', { class: 'btn btn-outline btn-sm', onclick: () => billerForm(b) }, 'Edit'),
              h('button', { class: 'btn btn-outline btn-sm', onclick: () => serviceForm(b) }, '+ Service'),
              h('button', { class: `btn btn-sm ${b.status === 'ACTIVE' ? 'btn-danger' : 'btn-outline'}`, onclick: act(() => admin.setBillerStatus(b.id, b.status !== 'ACTIVE'), b.status === 'ACTIVE' ? 'Biller disabled' : 'Biller enabled') }, b.status === 'ACTIVE' ? 'Disable' : 'Enable'))),
          open.has(b.id) ? (b.services.length === 0 ? emptyState('No services', 'Add a service to make this biller payable.') :
            h('div', { class: 'table-wrap' }, h('table', null,
              h('thead', null, h('tr', null, ['Service', 'Inputs', 'Amount range', 'Status', ''].map(t => h('th', null, t)))),
              h('tbody', null, b.services.map(s => h('tr', null,
                h('td', null, h('b', null, s.name), h('div', { class: 'muted mono' }, s.code)),
                h('td', { class: 'muted' }, s.inputFields.map(f => f.label).join(', ') || '—'),
                h('td', { class: 'nowrap' }, `${money(s.minAmount)} – ${money(s.maxAmount)}`), h('td', null, badge(s.status)),
                h('td', { class: 'right nowrap' }, h('div', { class: 'row', style: 'justify-content:flex-end' },
                  h('button', { class: 'btn btn-outline btn-sm', onclick: () => serviceForm(b, s) }, 'Edit'),
                  h('button', { class: 'btn btn-outline btn-sm', onclick: act(() => admin.setServiceStatus(s.id, s.status !== 'ACTIVE'), s.status === 'ACTIVE' ? 'Service disabled' : 'Service enabled') }, s.status === 'ACTIVE' ? 'Disable' : 'Enable'))))))))) : null))));
  }

  function billerForm(b) {
    const code = input({ value: b?.code ?? '', disabled: !!b, placeholder: 'ELECTROCO' });
    const name = input({ value: b?.name ?? '' }), adapter = input({ value: b?.adapterKey ?? '', placeholder: 'electroco' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({ title: b ? 'Edit biller' : 'New biller', body: h('div', null, err,
      field('Code', code, { hint: b ? 'The code cannot be changed.' : 'Capital letters, digits or underscore, 2–32 characters.' }),
      field('Name', name), field('Adapter key', adapter, { hint: 'Lower-case key of the integration (e.g. electroco, aquaco, topupnet).' })),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save] });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        await busy(save, () => b ? admin.updateBiller(b.id, { name: name.value.trim(), adapterKey: adapter.value.trim() })
          : admin.createBiller({ code: code.value.trim(), name: name.value.trim(), adapterKey: adapter.value.trim() }));
        m.close(); toast('Biller saved'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function serviceForm(b, s) {
    const code = input({ value: s?.code ?? '', disabled: !!s, placeholder: 'PREPAID' });
    const name = input({ value: s?.name ?? '' });
    const min = input({ type: 'number', step: '0.01', value: s?.minAmount ?? '' }), max = input({ type: 'number', step: '0.01', value: s?.maxAmount ?? '' });
    const fields = (s?.inputFields ?? []).map(f => ({ ...f }));
    const list = h('div', { class: 'stack', style: 'gap:10px' });
    const drawFields = () => list.replaceChildren(...fields.map((f, i) => h('div', { class: 'card card-pad', style: 'padding:12px;box-shadow:none' },
      h('div', { class: 'row', style: 'gap:8px;margin-bottom:8px' },
        input({ value: f.name, placeholder: 'name (meter_number)', oninput: (e) => { f.name = e.target.value; } }),
        input({ value: f.label, placeholder: 'Label shown to customers', oninput: (e) => { f.label = e.target.value; } }),
        h('button', { class: 'x', title: 'Remove', onclick: () => { fields.splice(i, 1); drawFields(); } }, '×')),
      h('div', { class: 'row', style: 'gap:8px' },
        h('select', { class: 'select', style: 'width:110px', onchange: (e) => { f.type = e.target.value; } }, ['string', 'number'].map(t => h('option', { value: t, selected: f.type === t }, t))),
        input({ value: f.pattern ?? '', placeholder: 'Optional regex, e.g. ^[0-9]{6,12}$', oninput: (e) => { f.pattern = e.target.value || null; } }),
        h('label', { class: 'check nowrap' }, h('input', { type: 'checkbox', checked: f.required, onchange: (e) => { f.required = e.target.checked; } }), 'Required')))));
    drawFields();
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({ wide: true, title: s ? `Edit service · ${s.name}` : `New service · ${b.name}`, body: h('div', null, err,
      h('div', { class: 'grid cols-2' }, field('Code', code, { hint: s ? 'The code cannot be changed.' : 'Capital letters, digits or underscore.' }), field('Name', name)),
      h('div', { class: 'grid cols-2' }, field('Minimum amount (EGP)', min), field('Maximum amount (EGP)', max)),
      h('div', { class: 'row between', style: 'margin-bottom:8px' }, h('b', null, 'Customer input fields'),
        h('button', { class: 'btn btn-outline btn-sm', onclick: () => { if (fields.length < 10) { fields.push({ name: '', label: '', type: 'string', required: true, pattern: null }); drawFields(); } } }, '+ Add field')), list),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save] });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      const payload = { name: name.value.trim(), minAmount: Number(min.value), maxAmount: Number(max.value),
        inputFields: fields.map(f => ({ name: f.name.trim(), label: f.label.trim(), type: f.type || 'string', required: !!f.required, pattern: f.pattern || null })) };
      try {
        await busy(save, () => s ? admin.updateService(s.id, payload) : admin.createService(b.id, { code: code.value.trim(), ...payload }));
        m.close(); toast('Service saved'); open.add(b.id); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }
  draw();
}
