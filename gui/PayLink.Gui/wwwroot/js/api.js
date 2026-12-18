// Service layer: the only place that talks HTTP. Every function maps 1:1 to an endpoint of the PayLink API
// (see src/PayLink.Api/*Endpoints.cs). The GUI host forwards /api/* to the API unchanged.
import { session } from './session.js';

export class ApiError extends Error {
  constructor(status, message, body) { super(message); this.status = status; this.body = body; }
}

async function request(method, path, { body, headers = {}, rawBody, anonymous = false } = {}) {
  const h = { ...headers };
  const s = session.get();
  if (!anonymous && s?.token) h['Authorization'] = `Bearer ${s.token}`;
  let payload;
  if (rawBody !== undefined) payload = rawBody;
  else if (body !== undefined) { h['Content-Type'] = 'application/json'; payload = JSON.stringify(body); }

  let response;
  try {
    response = await fetch('/api' + path, { method, headers: h, body: payload });
  } catch {
    throw new ApiError(0, 'Cannot reach the PayLink GUI host. Is it still running?');
  }
  const text = await response.text();
  let data = null;
  if (text) { try { data = JSON.parse(text); } catch { data = text; } }
  if (response.status === 401 && !anonymous && session.get()) {
    // The token expired or was revoked (logout, disabled account): go back to the sign-in page.
    session.clear(); sessionStorage.setItem('paylink.notice', 'Your session has ended. Please sign in again.'); location.hash = ''; location.reload();
  }
  if (!response.ok) {
    const message = data?.error
      || (data?.errors && (Array.isArray(data.errors) ? data.errors.join(' ') : Object.values(data.errors).flat().join(' ')))
      || data?.title || `Request failed (${response.status}).`;
    throw new ApiError(response.status, message, data);
  }
  return data;
}

const enc = encodeURIComponent;

// ---- host ----
export const host = {
  config: () => fetch('/gui-config').then(r => r.json()),
  health: () => fetch('/gui-health').then(r => r.json()).catch(() => ({ online: false, status: 0 })),
};

// ---- authentication (FR-1) ----
export const auth = {
  register: (email, password, fullName, phoneNumber) => request('POST', '/auth/register', { body: { email, password, fullName, phoneNumber: phoneNumber || null }, anonymous: true }),
  login: (email, password) => request('POST', '/auth/login', { body: { email, password }, anonymous: true }),
  logout: () => request('POST', '/auth/logout'),
  me: (token) => request('GET', '/auth/me', token ? { headers: { Authorization: `Bearer ${token}` }, anonymous: true } : {}),
  changePassword: (currentPassword, newPassword, token) =>
    request('POST', '/auth/change-password', { body: { currentPassword, newPassword }, ...(token ? { headers: { Authorization: `Bearer ${token}` }, anonymous: true } : {}) }),
  requestVerification: (note) => request('POST', '/me/verification-requests', { body: { note } }),
  myVerificationRequests: () => request('GET', '/me/verification-requests'),
};

// ---- wallet ----
export const wallets = {
  mine: () => request('GET', '/me/wallet'),
  get: (id) => request('GET', `/wallets/${enc(id)}`),
  ledger: (id) => request('GET', `/wallets/${enc(id)}/ledger`),
  topUp: (id, amount, method = 'SIMULATED_CARD') => request('POST', `/wallets/${enc(id)}/top-ups`, { body: { amount, method } }),
};

// ---- catalog (customer view is public) ----
export const catalog = {
  billers: () => request('GET', '/billers', { anonymous: true }),
};

// ---- payments ----
export const payments = {
  inquiry: (serviceId, inputs, amount) => request('POST', '/bills/inquiry', { body: { serviceId, inputs, amount: amount ?? null } }),
  pay: (serviceId, inputs, amount, idempotencyKey) =>
    request('POST', '/payments', { body: { serviceId, inputs, amount }, headers: { 'Idempotency-Key': idempotencyKey } }),
  get: (id) => request('GET', `/payments/${enc(id)}`),
  requestRefund: (paymentId, reason) => request('POST', `/payments/${enc(paymentId)}/refund-requests`, { body: { reason } }),
  myRefundRequests: () => request('GET', '/me/refund-requests'),
};

// ---- agent ----
export const agent = {
  customers: (search) => request('GET', `/agent/customers${search ? `?search=${enc(search)}` : ''}`),
  pay: (customerId, serviceId, inputs, amount, idempotencyKey) =>
    request('POST', '/agent/payments', { body: { customerId, serviceId, inputs, amount }, headers: { 'Idempotency-Key': idempotencyKey } }),
  payments: () => request('GET', '/agent/payments'),
};

// ---- support ----
export const support = {
  payment: (reference) => request('GET', `/support/payments/${enc(reference)}`),
  block: (userId) => request('POST', `/support/accounts/${enc(userId)}/block`),
  unblock: (userId) => request('POST', `/support/accounts/${enc(userId)}/unblock`),
  submitReconciliation: (billerCode, businessDate, csvText) =>
    request('POST', `/support/reconciliation/runs?billerCode=${enc(billerCode)}&businessDate=${enc(businessDate)}`,
      { rawBody: csvText, headers: { 'Content-Type': 'text/csv' } }),
  reconciliation: (runId) => request('GET', `/support/reconciliation/runs/${enc(runId)}`),
  refundRequests: (status = 'PENDING') => request('GET', `/support/refund-requests${status ? `?status=${enc(status)}` : ''}`),
  approveRefund: (id, reason) => request('POST', `/support/refund-requests/${enc(id)}/approve`, { body: { reason } }),
  rejectRefund: (id, reason) => request('POST', `/support/refund-requests/${enc(id)}/reject`, { body: { reason } }),
};

// ---- admin ----
export const admin = {
  billers: () => request('GET', '/admin/billers'),
  createBiller: (b) => request('POST', '/admin/billers', { body: b }),
  updateBiller: (id, b) => request('PUT', `/admin/billers/${enc(id)}`, { body: b }),
  setBillerStatus: (id, active) => request('POST', `/admin/billers/${enc(id)}/${active ? 'enable' : 'disable'}`),
  createService: (billerId, s) => request('POST', `/admin/billers/${enc(billerId)}/services`, { body: s }),
  updateService: (id, s) => request('PUT', `/admin/services/${enc(id)}`, { body: s }),
  setServiceStatus: (id, active) => request('POST', `/admin/services/${enc(id)}/${active ? 'enable' : 'disable'}`),
  config: () => request('GET', '/admin/config'),
  updateLimit: (b) => request('PUT', '/admin/config/limits', { body: b }),
  updateFeeRule: (serviceId, b) => request('PUT', `/admin/config/fees/${enc(serviceId)}`, { body: b }),
  createPromotion: (b) => request('POST', '/admin/config/promotions', { body: b }),
  updatePromotion: (id, b) => request('PUT', `/admin/config/promotions/${enc(id)}`, { body: b }),
  deletePromotion: (id, reason) => request('DELETE', `/admin/config/promotions/${enc(id)}?reason=${enc(reason)}`),
  dailyStats: (date) => request('GET', `/admin/stats/daily${date ? `?date=${enc(date)}` : ''}`),
  auditLogs: (params = {}) => {
    const qs = new URLSearchParams();
    for (const [k, v] of Object.entries(params)) {
      if (v !== null && v !== undefined && String(v).trim() !== '') qs.set(k, String(v).trim());
    }
    const q = qs.toString();
    return request('GET', `/admin/audit-logs${q ? `?${q}` : ''}`);
  },
};

export const adminPeople = {
  staff: () => request('GET', '/admin/staff'),
  createStaff: (b) => request('POST', '/admin/staff', { body: b }),
  updateStaff: (id, b) => request('PUT', `/admin/staff/${enc(id)}`, { body: b }),
  customers: (search) => request('GET', `/admin/customers${search ? `?search=${enc(search)}` : ''}`),
  setVerification: (id, level, reason) => request('PUT', `/admin/customers/${enc(id)}/verification`, { body: { level, reason } }),
  verificationRequests: (status = 'PENDING') => request('GET', `/admin/verification-requests?status=${enc(status)}`),
  decide: (id, approve, reason) => request('POST', `/admin/verification-requests/${enc(id)}/${approve ? 'approve' : 'reject'}`, { body: { reason } }),
};
