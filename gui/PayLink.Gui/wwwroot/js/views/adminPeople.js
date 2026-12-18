import { adminPeople } from '../api.js';
import { h, clear, dateTime, badge, field, input, modal, busy, alertBox, toast, emptyState } from '../ui.js';

const STAFF_ROLES = ['SUPPORT', 'ADMIN', 'AGENT'];
const select = (options, value) => h('select', { class: 'select' }, options.map(o => h('option', { value: o, selected: o === value }, o)));

/** Admin: create and manage Admin, Support and Agent accounts. */
export async function staff(ctx) {
  const { content } = ctx;
  ctx.setHeader('Staff', 'Create and manage Admin, Support and Agent accounts');
  let list = await adminPeople.staff();
  const reload = async () => { list = await adminPeople.staff(); draw(); };

  function draw() {
    clear(content).append(h('div', { class: 'stack' },
      h('div', { class: 'row between' }, h('span', { class: 'muted' }, `${list.length} staff account${list.length === 1 ? '' : 's'}`),
        h('button', { class: 'btn btn-primary', onclick: createDialog }, '+ New staff account')),
      h('div', { class: 'card' }, list.length === 0 ? emptyState('No staff yet', 'Create the first staff account.', 'users') :
        h('div', { class: 'table-wrap' }, h('table', null,
          h('thead', null, h('tr', null, ['Name', 'Email', 'Role', 'Status', 'Last login', ''].map(t => h('th', null, t)))),
          h('tbody', null, list.map(s => h('tr', null,
            h('td', null, h('b', null, s.fullName)), h('td', { class: 'muted' }, s.email), h('td', null, s.role), h('td', null, badge(s.status)),
            h('td', { class: 'muted nowrap' }, s.lastLoginAt ? dateTime(s.lastLoginAt) : 'Never'),
            h('td', { class: 'right nowrap' }, h('button', { class: 'btn btn-outline btn-sm', onclick: () => editDialog(s) }, 'Edit'))))))))));
  }

  function createDialog() {
    const name = input({ placeholder: 'Full name' }), email = input({ type: 'email', placeholder: 'name@paylink.example' });
    const role = select(STAFF_ROLES, 'SUPPORT'), pw = input({ type: 'password', autocomplete: 'new-password', placeholder: 'Leave empty to generate one' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Create account');
    const m = modal({ title: 'New staff account', body: h('div', null, err, field('Full name', name), field('Email', email), field('Role', role),
      field('Initial password', pw, { hint: 'The person must change it at first sign-in. If left empty, a temporary password is generated and shown once.' })),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save] });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        const r = await busy(save, () => adminPeople.createStaff({ fullName: name.value.trim(), email: email.value.trim(), role: role.value, initialPassword: pw.value || null }));
        m.el.querySelector('.modal-body').replaceChildren(alertBox('ok', `${r.staff.role} account created for ${r.staff.email}.`),
          r.temporaryPassword ? h('div', null, h('p', null, 'Temporary password (shown only once, give it to the employee securely):'), h('div', { class: 'mono', style: 'font-size:18px;padding:10px;background:#f3f4f6;border-radius:8px' }, r.temporaryPassword)) : h('p', { class: 'muted' }, 'The employee must change the password you chose at first sign-in.'));
        m.el.querySelector('.modal-foot').replaceChildren(h('button', { class: 'btn btn-primary', onclick: async () => { m.close(); await reload(); } }, 'Done'));
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }

  function editDialog(s) {
    const name = input({ value: s.fullName }), role = select(STAFF_ROLES, s.role), status = select(['ACTIVE', 'DISABLED'], s.status);
    const reason = input({ placeholder: 'Required when changing role or disabling' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Save');
    const m = modal({ title: `Edit ${s.email}`, body: h('div', null, err, field('Full name', name), field('Role', role), field('Status', status), field('Reason', reason)),
      footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), save] });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      try {
        await busy(save, () => adminPeople.updateStaff(s.id, { fullName: name.value.trim(), role: role.value, status: status.value, reason: reason.value.trim() || null }));
        m.close(); toast('Staff account updated'); await reload();
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  }
  draw();
}

/** Admin: customers, pending verification requests, and direct Basic/Verified changes. */
export async function customers(ctx) {
  const { content } = ctx;
  ctx.setHeader('Customers & verification', 'Basic accounts: 5,000 EGP per day · Verified: 30,000 EGP per day');
  let search = '';
  let [list, pending] = await Promise.all([adminPeople.customers(''), adminPeople.verificationRequests('PENDING')]);
  const reload = async () => { [list, pending] = await Promise.all([adminPeople.customers(search), adminPeople.verificationRequests('PENDING')]); draw(); };
  const reasonDialog = (title, action) => {
    const reason = input({ placeholder: 'Reason (required, kept in the audit log)' });
    const err = h('div'), go = h('button', { class: 'btn btn-primary' }, 'Confirm');
    const m = modal({ title, body: h('div', null, err, field('Reason', reason)), footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), go] });
    go.addEventListener('click', async () => {
      err.replaceChildren();
      try { await busy(go, () => action(reason.value.trim())); m.close(); toast('Saved'); await reload(); } catch (e) { err.append(alertBox('error', e.message)); }
    });
  };

  function pendingCard() {
    const rows = pending.map(r => h('tr', null,
      h('td', null, h('b', null, r.customerName), h('div', { class: 'muted' }, r.customerEmail)),
      h('td', { class: 'muted' }, r.note || '—'),
      h('td', { class: 'muted nowrap' }, dateTime(r.createdAt)),
      h('td', { class: 'right nowrap' }, h('div', { class: 'row', style: 'justify-content:flex-end' },
        h('button', { class: 'btn btn-primary btn-sm', onclick: () => reasonDialog('Approve verification', (reason) => adminPeople.decide(r.id, true, reason)) }, 'Approve'),
        h('button', { class: 'btn btn-outline btn-sm', onclick: () => reasonDialog('Reject verification', (reason) => adminPeople.decide(r.id, false, reason)) }, 'Reject')))));
    return h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, `Pending verification requests (${pending.length})`)),
      pending.length === 0 ? emptyState('Nothing pending', 'New requests from customers appear here.', 'inbox')
        : h('div', { class: 'table-wrap' }, h('table', null, h('tbody', null, rows))));
  }

  function customersCard() {
    const box = input({ placeholder: 'Search by email, name or phone', value: search });
    box.addEventListener('keydown', async (e) => { if (e.key === 'Enter') { search = box.value.trim(); await reload(); } });
    const rows = list.map(c => {
      const target = c.verificationLevel === 'VERIFIED' ? 'BASIC' : 'VERIFIED';
      return h('tr', null,
        h('td', null, h('b', null, c.fullName), h('div', { class: 'muted' }, c.email || c.phoneNumber || '')),
        h('td', null, badge(c.verificationLevel)),
        h('td', { class: 'muted' }, c.blockedUntil && new Date(c.blockedUntil) > new Date() ? 'Blocked' : '—'),
        h('td', { class: 'muted nowrap' }, dateTime(c.createdAt)),
        h('td', { class: 'right nowrap' }, h('button', { class: 'btn btn-outline btn-sm',
          onclick: () => reasonDialog(`Set ${c.fullName} to ${target === 'BASIC' ? 'Basic' : 'Verified'}`, (reason) => adminPeople.setVerification(c.id, target, reason)) },
          target === 'BASIC' ? 'Make Basic' : 'Make Verified')));
    });
    return h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, 'Customers'), box),
      list.length === 0 ? emptyState('No customers found', 'Try a different search.', 'users')
        : h('div', { class: 'table-wrap' }, h('table', null,
            h('thead', null, h('tr', null, ['Customer', 'Verification', 'Blocked', 'Registered', ''].map(t => h('th', null, t)))),
            h('tbody', null, rows))));
  }

  function draw() { clear(content).append(h('div', { class: 'stack' }, pendingCard(), customersCard())); }
  draw();
}
