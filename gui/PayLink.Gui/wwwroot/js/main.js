import { session } from './session.js';
import { host, wallets, auth } from './api.js';
import { h, icon, logoMark, clear, money, skeleton, alertBox } from './ui.js';
import { renderLogin } from './views/login.js';
import * as dashboard from './views/dashboard.js';
import * as pay from './views/pay.js';
import * as transactions from './views/transactions.js';
import * as refunds from './views/refunds.js';
import * as supportViews from './views/support.js';
import * as adminViews from './views/admin.js';
import * as adminPeople from './views/adminPeople.js';
import * as adminConfig from './views/adminConfig.js';
import * as adminReports from './views/adminReports.js';
import * as agentView from './views/agent.js';

const ROUTES = {
  CUSTOMER: [
    { path: 'dashboard', label: 'Dashboard', icon: 'home', view: dashboard },
    { path: 'pay', label: 'Pay a bill', icon: 'send', view: pay },
    { path: 'transactions', label: 'Transactions', icon: 'list', view: transactions },
    { path: 'refunds', label: 'Refunds', icon: 'undo', view: refunds },
  ],
  SUPPORT: [
    { path: 'payments', label: 'Payment lookup', icon: 'search', view: supportViews.lookup },
    { path: 'refund-requests', label: 'Refund requests', icon: 'undo', view: supportViews.refunds },
    { path: 'notifications', label: 'Notifications', icon: 'bell', view: supportViews.notifications },
    { path: 'accounts', label: 'Accounts', icon: 'users', view: supportViews.accounts },
    { path: 'reconciliation', label: 'Reconciliation', icon: 'scale', view: supportViews.reconciliation },
  ],
  ADMIN: [
    { path: 'stats', label: 'Daily statistics', icon: 'home', view: { render: adminReports.stats } },
    { path: 'billers', label: 'Billers & services', icon: 'building', view: adminViews },
    { path: 'config', label: 'Fees & limits', icon: 'scale', view: adminConfig },
    { path: 'staff', label: 'Staff', icon: 'users', view: { render: adminPeople.staff } },
    { path: 'customers', label: 'Customers', icon: 'users', view: { render: adminPeople.customers } },
    { path: 'audit', label: 'Audit logs', icon: 'shield', view: { render: adminReports.auditLogs } },
  ],
  AGENT: [
    { path: 'agent', label: 'Agent desk', icon: 'send', view: agentView },
  ],
};
const ROLE_LABEL = { CUSTOMER: 'Customer', SUPPORT: 'Support agent', ADMIN: 'Administrator', AGENT: 'Agent' };

const root = document.getElementById('app');
const app = {
  config: {},
  wallet: null,
  walletListeners: new Set(),
  navigate: (path) => { location.hash = '#/' + path; },
  async refreshWallet() {
    const s = session.get();
    if (s?.role !== 'CUSTOMER') return null;
    try { app.wallet = await wallets.get(s.walletId); } catch { /* keep the last known balance */ }
    app.walletListeners.forEach(fn => fn(app.wallet));
    return app.wallet;
  },
  signIn(s) { session.set(s); app.wallet = null; location.hash = ''; render(); },
  async signOut() { try { await auth.logout(); } catch { /* the token may already be invalid */ } session.clear(); app.wallet = null; location.hash = ''; render(); },
};

function render() {
  const s = session.get();
  clear(root);
  if (!s) return renderLogin(root, app);
  renderShell(s);
}

function renderShell(s) {
  const routes = ROUTES[s.role] || [];
  const current = routes.find(r => location.hash === '#/' + r.path) || routes[0];
  if (location.hash !== '#/' + current.path) { history.replaceState(null, '', '#/' + current.path); }

  const title = h('h1'), sub = h('div', { class: 'sub' });
  const content = h('main', { class: 'content' });
  const health = h('span', { class: 'pill' }, h('span', { class: 'dot' }), h('span', null, 'API'));
  const balanceChip = h('span', { class: `pill ${s.role === 'CUSTOMER' ? '' : 'hidden'}` });
  const updateBalance = (w) => balanceChip.replaceChildren(h('span', null, 'Available'), h('b', null, w ? money(w.availableBalance) : '…'));
  app.walletListeners.clear(); app.walletListeners.add(updateBalance); updateBalance(app.wallet);

  const initials = (s.name || ROLE_LABEL[s.role]).split(/\s+/).map(p => p[0]).slice(0, 2).join('').toUpperCase();
  root.append(h('div', { class: 'shell' },
    h('aside', { class: 'sidebar' },
      h('div', { class: 'brand' }, logoMark(), 'PayLink'),
      h('nav', { class: 'nav' }, h('div', { class: 'nav-label' }, ROLE_LABEL[s.role]),
        routes.map(r => h('a', { href: '#/' + r.path, class: r === current ? 'active' : '' }, icon(r.icon), r.label))),
      h('div', { class: 'sidebar-foot' },
        h('div', { class: 'who' }, h('div', { class: 'avatar' }, initials),
          h('div', null, h('b', null, s.name || ROLE_LABEL[s.role]), h('small', { class: 'mono' }, s.email || ''))),
        h('button', { class: 'btn-ghost-dark', onclick: () => app.signOut() }, 'Sign out'))),
    h('div', { class: 'main' },
      h('header', { class: 'topbar' }, h('div', null, title, sub), h('div', { class: 'top-right' }, balanceChip, health)),
      content)));

  host.health().then(r => {
    health.firstChild.className = 'dot ' + (r.online ? 'on' : 'off');
    health.lastChild.textContent = r.online ? 'API online' : 'API offline';
  });

  // Inherits from app (not a copy) so ctx.wallet always reflects the latest balance.
  const ctx = Object.assign(Object.create(app), {
    session: s, content,
    setHeader: (t, st) => { title.textContent = t; sub.textContent = st || ''; document.title = `${t} · PayLink`; },
  });
  ctx.setHeader(current.label);
  content.append(skeleton(3));
  if (s.role === 'CUSTOMER') app.refreshWallet();
  Promise.resolve(current.view.render(ctx)).catch(err => {
    clear(content).append(alertBox('error', 'This page could not be loaded: ', err.message));
  });
}

window.addEventListener('hashchange', () => { if (session.get()) render(); });

(async function boot() {
  try { app.config = await host.config(); } catch { /* optional */ }
  render();
})();
