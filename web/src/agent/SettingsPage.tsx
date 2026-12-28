import { useState } from 'react';
import { api, ApiError } from '../lib/api';
import type { Desk } from '../lib/types';
import { useToast } from '../ui/Toast';

/** The desk's name, help page address and greeting (owners and admins). */
export function SettingsPage({ desk, onSaved }: { desk: Desk; onSaved: () => void }) {
  const toast = useToast();
  const [name, setName] = useState(desk.name);
  const [slug, setSlug] = useState(desk.slug);
  const [greeting, setGreeting] = useState(desk.greeting ?? '');
  const [error, setError] = useState<string | null>(null);

  const save = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    try {
      await api('/v1/desk', { method: 'PUT', json: { name, slug, greeting: greeting || null } });
      toast('Saved');
      onSaved();
    } catch (e) {
      setError((e as ApiError).message);
    }
  };

  return (
    <form className="card pad stack narrow-card" onSubmit={save}>
      <h1>Desk settings</h1>
      <label className="field"><span>Company name</span><input className="input" value={name} onChange={(e) => setName(e.target.value)} required /></label>
      <label className="field"><span>Help page address</span><div className="row"><span className="faint">/help/</span><input className="input grow" value={slug} onChange={(e) => setSlug(e.target.value)} required /></div></label>
      <label className="field"><span>Greeting on the help page</span><textarea className="textarea" rows={3} value={greeting} onChange={(e) => setGreeting(e.target.value)} /></label>
      {error && <div className="notice error" role="alert">{error}</div>}
      <button type="submit" className="btn primary" style={{ alignSelf: 'flex-start' }}>Save</button>
    </form>
  );
}
