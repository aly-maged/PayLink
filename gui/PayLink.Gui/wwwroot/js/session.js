// Who is signed in: the bearer token issued by POST /api/auth/login plus the profile the API returned. It lives in
// sessionStorage, so it disappears when the tab is closed, and it is never written to localStorage.
const KEY = 'paylink.session';
const safe = (fn, fallback) => { try { return fn(); } catch { return fallback; } };

export const session = {
  get: () => safe(() => JSON.parse(sessionStorage.getItem(KEY) || 'null'), null),
  set: (value) => safe(() => sessionStorage.setItem(KEY, JSON.stringify(value))),
  clear: () => safe(() => sessionStorage.removeItem(KEY)),
};

// The API cannot list a customer's payments, so this device remembers the payments it created.
export const trackedPayments = {
  key: (actorId) => `paylink.payments.${actorId}`,
  list(actorId) { return safe(() => JSON.parse(localStorage.getItem(this.key(actorId)) || '[]'), []); },
  add(actorId, entry) {
    const all = this.list(actorId).filter(p => p.id !== entry.id);
    all.unshift(entry);
    safe(() => localStorage.setItem(this.key(actorId), JSON.stringify(all.slice(0, 100))));
  },
};

export const recentRuns = {
  list: () => safe(() => JSON.parse(localStorage.getItem('paylink.recon') || '[]'), []),
  add(entry) {
    const all = this.list().filter(r => r.id !== entry.id);
    all.unshift(entry);
    safe(() => localStorage.setItem('paylink.recon', JSON.stringify(all.slice(0, 20))));
  },
};
