import { host, auth } from '../api.js';
import { session } from '../session.js';
import { h, icon, logoMark, field, input, busy, alertBox, modal } from '../ui.js';

/** Sign-in page: email + password (FR-1). The role comes from the server, never from a choice made on this page. */
export function renderLogin(root, app) {
  const err = h('div');
  const notice = sessionStorage.getItem('paylink.notice');
  if (notice) { err.append(alertBox('info', notice)); sessionStorage.removeItem('paylink.notice'); }

  const email = input({ type: 'email', placeholder: 'you@example.com', autocomplete: 'username', required: true });
  const password = input({ type: 'password', placeholder: 'Password', autocomplete: 'current-password', required: true });
  const submit = h('button', { class: 'btn btn-primary btn-block', type: 'submit' }, 'Sign in');
  const status = h('span', { class: 'pill' }, h('span', { class: 'dot' }), h('span', null, 'Checking API…'));
  host.health().then(r => {
    status.firstChild.className = 'dot ' + (r.online ? 'on' : 'off');
    status.lastChild.textContent = r.online ? `API online · ${r.apiBaseUrl}` : `API offline · ${r.apiBaseUrl}`;
  });

  const form = h('form', { novalidate: true, onsubmit: async (e) => {
    e.preventDefault(); err.replaceChildren();
    if (!email.value.trim() || !password.value) return err.append(alertBox('error', 'Enter your email address and password.'));
    try {
      const login = await busy(submit, () => auth.login(email.value.trim(), password.value));
      await finishLogin(app, login, password.value);
    } catch (ex) {
      err.append(alertBox('error', ex.status === 429 ? ex.message : ex.status === 401 ? 'Invalid email or password.' : ex.message));
    }
  } },
    err, field('Email', email), field('Password', password), submit,
    h('p', { class: 'muted', style: 'margin-top:18px;text-align:center' }, 'New to PayLink? ',
      h('button', { type: 'button', class: 'link-btn', onclick: () => registerDialog(app) }, 'Create a customer account')));

  root.append(h('div', { class: 'login' },
    h('section', { class: 'login-art' },
      h('div', { class: 'brand', style: 'padding:0;font-size:22px' }, logoMark(), 'PayLink'),
      h('div', null, h('h2', null, 'Pay every bill from one wallet.'),
        h('p', null, 'Electricity, water, mobile and internet. Every payment is a clear, auditable ledger entry.')),
      h('div', { class: 'feat' },
        ['Funds are held until the biller confirms', 'Failed payments are refunded automatically', 'Full payment history and delivery status']
          .map(t => h('span', null, icon('check'), t)))),
    h('section', { class: 'login-form' }, h('div', { class: 'login-box' },
      h('h1', null, 'Sign in'), h('p', { class: 'muted' }, 'Customers, agents and PayLink staff sign in here.'),
      form, h('div', { style: 'margin-top:26px' }, status)))));
}

/** Turns a login response into a session. A temporary password must be replaced before anything else works. */
async function finishLogin(app, login, currentPassword) {
  let token = login.accessToken, name = login.fullName;
  if (login.mustChangePassword) {
    token = await forcePasswordChange(currentPassword, token);
  }
  const profile = await auth.me(token);
  app.signIn({ token, role: profile.role, actorId: profile.id, name: profile.fullName, walletId: profile.walletId, verificationLevel: profile.verificationLevel, email: profile.email });
}

function forcePasswordChange(currentPassword, token) {
  return new Promise((resolve) => {
    const next = input({ type: 'password', autocomplete: 'new-password' }), again = input({ type: 'password', autocomplete: 'new-password' });
    const err = h('div'), save = h('button', { class: 'btn btn-primary' }, 'Change password');
    const m = modal({ title: 'Choose a new password',
      body: h('div', null, alertBox('info', 'Your account was created with a temporary password. Choose your own to continue.'), err,
        field('New password', next, { hint: 'At least 10 characters, with letters and digits.' }), field('Repeat new password', again)),
      footer: [save] });
    save.addEventListener('click', async () => {
      err.replaceChildren();
      if (next.value !== again.value) return err.append(alertBox('error', 'The two passwords do not match.'));
      try {
        const r = await busy(save, () => auth.changePassword(currentPassword, next.value, token));
        m.close(); resolve(r.accessToken);
      } catch (e) { err.append(alertBox('error', e.message)); }
    });
  });
}

function registerDialog(app) {
  const name = input({ placeholder: 'Full name', autocomplete: 'name' }), email = input({ type: 'email', placeholder: 'you@example.com', autocomplete: 'email' });
  const phone = input({ placeholder: '01012345678 (optional)', inputmode: 'tel' });
  const password = input({ type: 'password', autocomplete: 'new-password' });
  const err = h('div'), create = h('button', { class: 'btn btn-primary' }, 'Create account');
  const m = modal({ title: 'Create your account',
    body: h('div', null, err, field('Full name', name), field('Email', email), field('Phone number', phone),
      field('Password', password, { hint: 'At least 10 characters, with letters and digits. New accounts start with Basic verification (5,000 EGP per day).' })),
    footer: [h('button', { class: 'btn btn-outline', onclick: () => m.close() }, 'Cancel'), create] });
  create.addEventListener('click', async () => {
    err.replaceChildren();
    try {
      await busy(create, () => auth.register(email.value.trim(), password.value, name.value.trim(), phone.value.trim()));
      const login = await auth.login(email.value.trim(), password.value);
      m.close(); await finishLogin(app, login, password.value);
    } catch (e) { err.append(alertBox('error', e.message)); }
  });
}
