// Turns raw ledger rows (two rows per hold/release: AVAILABLE and HELD) into one customer-friendly row each.
export function friendly(entry) {
  const { type, bucket, amount } = entry;
  if (type === 'TOP_UP') return { title: 'Wallet top-up', detail: entry.reason, amount, tone: 'in' };
  if (type === 'HOLD' && bucket === 'AVAILABLE') return { title: 'Funds held for payment', detail: 'Reserved until the biller answers', amount, tone: 'out' };
  if (type === 'CAPTURE' && bucket === 'HELD') return { title: 'Payment completed', detail: 'Held funds paid to the biller', amount, tone: 'out', settled: true };
  if (type === 'RELEASE' && bucket === 'AVAILABLE') return { title: 'Held funds returned', detail: entry.reason, amount, tone: 'in' };
  if (type === 'REFUND' && bucket === 'AVAILABLE') return { title: 'Refund', detail: entry.reason, amount, tone: 'in' };
  if (type === 'COMMISSION') return { title: 'Commission', detail: entry.reason, amount, tone: amount >= 0 ? 'in' : 'out' };
  return null; // the matching HELD-bucket row of a hold/release: bookkeeping only
}
export const visibleEntries = (entries) => entries.map(e => ({ entry: e, view: friendly(e) })).filter(x => x.view);

export function stats(entries) {
  const sum = (pred) => entries.filter(pred).reduce((a, e) => a + Math.abs(e.amount), 0);
  return {
    added: sum(e => e.type === 'TOP_UP' && e.bucket === 'AVAILABLE'),
    paid: sum(e => e.type === 'CAPTURE' && e.bucket === 'HELD'),
    returned: sum(e => (e.type === 'RELEASE' || e.type === 'REFUND') && e.bucket === 'AVAILABLE'),
    paymentCount: entries.filter(e => e.type === 'CAPTURE' && e.bucket === 'HELD').length,
  };
}
