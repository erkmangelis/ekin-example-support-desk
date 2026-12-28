import { useEffect, useState } from 'react';
import { api, ApiError } from '../lib/api';
import { bytes, money, when } from '../lib/format';
import { navigate } from '../lib/router';
import type { Billing, Checkout, Desk, Plan } from '../lib/types';
import { useToast } from '../ui/Toast';

const METERS: Record<string, string> = { tickets: 'Tickets this month', members: 'Seats', storage: 'File storage' };

/** The plan, what the desk used, and checkout for owners. Paying happens on the provider's page. */
export function BillingPage({ desk }: { desk: Desk }) {
  const toast = useToast();
  const [billing, setBilling] = useState<Billing | null>(null);
  const [plans, setPlans] = useState<Plan[]>([]);
  const [busy, setBusy] = useState<string | null>(null);
  const owner = desk.role === 'owner';
  const justPaid = new URLSearchParams(location.search).has('paid');

  const load = () => api<Billing>(`/v1/organizations/${desk.organizationId}/billing`).then(setBilling, () => {});
  useEffect(() => {
    void load();
    api<Plan[]>('/v1/billing/plans').then((all) => setPlans([...all].sort((a, b) => a.pricePerSeat - b.pricePerSeat)), () => {});
    // The provider's event arrives a moment after the payment page returns here.
    if (justPaid) {
      const timer = window.setTimeout(() => void load(), 1500);
      return () => window.clearTimeout(timer);
    }
  }, []);

  if (!billing) return <div className="skeleton" style={{ height: 300 }} />;

  const choose = async (plan: Plan) => {
    setBusy(plan.id);
    try {
      const checkout = await api<Checkout>(`/v1/organizations/${desk.organizationId}/billing/checkout`, { method: 'POST', json: { planId: plan.id } });
      navigate(checkout.url);
    } catch (e) {
      toast((e as ApiError).message);
      setBusy(null);
    }
  };
  const cancel = async () => {
    try {
      await api(`/v1/organizations/${desk.organizationId}/billing/cancel`, { method: 'POST' });
      await load();
      toast('The plan stops at the end of the period');
    } catch (e) {
      toast((e as ApiError).message);
    }
  };

  return (
    <div className="stack">
      <h1>Billing</h1>
      {justPaid && billing.plan.purchasable && <div className="notice ok">Payment received. You are on the {billing.plan.name} plan.</div>}
      <div className="card pad stack">
        <div className="row spread wrap">
          <div>
            <p className="muted small">Current plan</p>
            <h2>{billing.plan.name}</h2>
            {billing.currentPeriodEnd && <p className="small muted">{billing.cancelAtPeriodEnd ? 'Ends' : 'Renews'} {when(billing.currentPeriodEnd)}</p>}
          </div>
          {owner && billing.plan.purchasable && !billing.cancelAtPeriodEnd && <button type="button" className="btn small" onClick={cancel}>Cancel plan</button>}
        </div>
        <div className="meters">
          {billing.usage.map((usage) => {
            const format = usage.meter === 'storage' ? bytes : String;
            const share = usage.limit ? Math.min(100, (usage.used / usage.limit) * 100) : 0;
            return (
              <div key={usage.meter} className="meter">
                <div className="row spread small"><span>{METERS[usage.meter] ?? usage.meter}</span><span className="tabular">{format(usage.used)}{usage.limit != null ? ` of ${format(usage.limit)}` : ' · no limit'}</span></div>
                <div className="bar"><span style={{ width: `${share}%` }} className={share > 90 ? 'full' : ''} /></div>
              </div>
            );
          })}
        </div>
      </div>
      <div className="plans">
        {plans.map((plan) => (
          <div key={plan.id} className={`card pad stack plan${plan.id === billing.plan.id ? ' current' : ''}`}>
            <h3>{plan.name}</h3>
            <p className="price">{plan.purchasable ? <>{money(plan.pricePerSeat, plan.currency)}<span className="small muted"> / seat / month</span></> : 'Free'}</p>
            <ul className="small muted plan-list">
              <li>{plan.limits.members ? `${plan.limits.members} agents` : 'Unlimited agents'}</li>
              <li>{plan.limits.tickets ? `${plan.limits.tickets} tickets a month` : 'Unlimited tickets'}</li>
              <li>{plan.limits.storage ? `${bytes(plan.limits.storage)} of files` : 'Unlimited files'}</li>
              <li>{plan.features.includes('ticket-export') ? 'CSV export' : 'No export'}</li>
            </ul>
            {plan.id === billing.plan.id ? <span className="badge ok" style={{ alignSelf: 'flex-start' }}>Your plan</span> :
              owner && plan.purchasable ? <button type="button" className="btn primary" disabled={busy !== null} onClick={() => void choose(plan)}>{busy === plan.id && <span className="spinner" />} Choose {plan.name}</button> :
              !owner && plan.purchasable ? <span className="faint small">Only an owner can change the plan.</span> : null}
          </div>
        ))}
      </div>
    </div>
  );
}
