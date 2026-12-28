import { useState } from 'react';
import { api, ApiError, setCurrentDesk } from '../lib/api';
import type { Desk } from '../lib/types';

/** Starts a desk: Ekin makes a new organization and the caller becomes its owner. */
export function NewDesk({ onCreated, first = false }: { onCreated: (organizationId: string) => void; first?: boolean }) {
  const [name, setName] = useState('');
  const [slug, setSlug] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const desk = await api<Desk>('/v1/desks', { method: 'POST', json: { name, slug }, headers: { 'Idempotency-Key': crypto.randomUUID() } });
      setCurrentDesk(desk.organizationId);
      onCreated(desk.organizationId);
    } catch (e) {
      setError((e as ApiError).message);
      setBusy(false);
    }
  };

  return (
    <div className="narrow">
      <form className="card pad stack" onSubmit={submit}>
        <h1>{first ? 'Start your help desk' : 'Start a new desk'}</h1>
        <p className="muted">Each desk is a company of its own, with its own team, tickets and plan.</p>
        <label className="field"><span>Company name</span><input className="input" value={name} onChange={(e) => { setName(e.target.value); setSlug(e.target.value.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '')); }} required /></label>
        <label className="field"><span>Help page address</span><div className="row"><span className="faint">/help/</span><input className="input grow" value={slug} onChange={(e) => setSlug(e.target.value)} required /></div></label>
        {error && <div className="notice error" role="alert">{error}</div>}
        <button type="submit" className="btn primary" disabled={busy}>Create desk</button>
      </form>
    </div>
  );
}
