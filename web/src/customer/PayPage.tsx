import { useEffect, useState } from 'react';
import { api, ApiError } from '../lib/api';
import { money } from '../lib/format';
import { navigate } from '../lib/router';
import type { ProviderCheckout } from '../lib/types';

/**
 * The simulated payment provider's hosted checkout page. A real deployment sends the owner to Stripe
 * or iyzico instead; this one takes only the test cards and never sees a real card number.
 */
export function PayPage({ id }: { id: string }) {
  const [checkout, setCheckout] = useState<ProviderCheckout | null>(null);
  const [missing, setMissing] = useState(false);
  const [card, setCard] = useState('4242 4242 4242 4242');
  const [expiry, setExpiry] = useState('12/30');
  const [cvc, setCvc] = useState('123');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api<ProviderCheckout>(`/v1/billing/simulated/checkouts/${id}`).then(setCheckout, () => setMissing(true));
  }, [id]);

  if (missing) return <main id="main" className="narrow"><div className="card pad empty"><strong>Checkout not found</strong>It may have expired. Start again from billing.</div></main>;
  if (!checkout) return <main id="main" className="narrow"><div className="skeleton" style={{ height: 320 }} /></main>;

  const pay = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const paid = await api<{ returnUrl: string }>(`/v1/billing/simulated/checkouts/${id}/pay`, { method: 'POST', json: { cardNumber: card, expiry, cvc } });
      navigate(paid.returnUrl);
    } catch (e) {
      setError((e as ApiError).message);
      setBusy(false);
    }
  };

  return (
    <main id="main" className="narrow stack pay">
      <div className="notice warn">Simulated payment provider. No money moves and no real card is accepted.</div>
      <div className="card pad stack">
        <p className="muted small">Pay {checkout.organization}</p>
        <h1>{checkout.planName} plan</h1>
        <p>{checkout.seats} seat{checkout.seats === 1 ? '' : 's'} × {money(checkout.pricePerSeat, checkout.currency)} = <strong>{money(checkout.amount, checkout.currency)}</strong> a month</p>
        {checkout.completed ? (
          <div className="notice ok">This checkout is already paid.</div>
        ) : (
          <form className="stack" onSubmit={pay}>
            <label className="field"><span>Card number</span><input className="input tabular" value={card} onChange={(e) => setCard(e.target.value)} inputMode="numeric" /></label>
            <div className="grid-2">
              <label className="field"><span>Expiry (MM/YY)</span><input className="input tabular" value={expiry} onChange={(e) => setExpiry(e.target.value)} /></label>
              <label className="field"><span>CVC</span><input className="input tabular" value={cvc} onChange={(e) => setCvc(e.target.value)} inputMode="numeric" /></label>
            </div>
            <p className="faint small">4242 4242 4242 4242 pays. 4000 0000 0000 0002 is declined.</p>
            {error && <div className="notice error" role="alert">{error}</div>}
            <button type="submit" className="btn primary" disabled={busy}>{busy && <span className="spinner" />} Pay {money(checkout.amount, checkout.currency)}</button>
          </form>
        )}
      </div>
    </main>
  );
}
