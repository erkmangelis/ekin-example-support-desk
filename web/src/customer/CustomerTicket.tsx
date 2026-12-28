import { useCallback, useEffect, useState } from 'react';
import { api, ApiError, form } from '../lib/api';
import { capital, when } from '../lib/format';
import type { CustomerTicket as Ticket } from '../lib/types';
import { Conversation, FilePicker } from '../ui/Conversation';

/**
 * A customer's request, reached only through the secret link they were sent. Customers have no account,
 * so they get no live events: the page reloads the ticket every 20 seconds instead.
 */
export function CustomerTicket({ token }: { token: string }) {
  const [ticket, setTicket] = useState<Ticket | null>(null);
  const [missing, setMissing] = useState(false);
  const [body, setBody] = useState('');
  const [files, setFiles] = useState<File[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => api<Ticket>(`/v1/portal/${token}`).then(setTicket, () => setMissing(true)), [token]);
  useEffect(() => {
    void load();
    const timer = window.setInterval(() => void load(), 20000);
    return () => window.clearInterval(timer);
  }, [load]);

  if (missing) return <main id="main" className="narrow"><div className="card pad empty"><strong>This link does not open a request</strong>It may be mistyped. Use the link from your email.</div></main>;
  if (!ticket) return <main id="main" className="narrow"><div className="skeleton" style={{ height: 320 }} /></main>;

  const reply = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/v1/portal/${token}/messages`, { method: 'POST', body: form({ body }, files) });
      setBody('');
      setFiles([]);
      await load();
    } catch (e) {
      setError((e as ApiError).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <main id="main" className="narrow stack">
      <header className="stack" style={{ '--gap': '4px' } as React.CSSProperties}>
        <p className="muted small">{ticket.desk} · request #{ticket.number} · opened {when(ticket.openedAt)}</p>
        <div className="row spread wrap"><h1>{ticket.subject}</h1><span className={`status ${ticket.status}`}>{capital(ticket.status)}</span></div>
      </header>
      <Conversation messages={ticket.messages} filePath={(id) => `/v1/portal/${token}/files/${id}`} />
      {ticket.status === 'closed' ? (
        <div className="notice">This request is closed. To ask something new, use the help page again.</div>
      ) : (
        <form className="card pad stack" onSubmit={reply}>
          <label className="field"><span>Reply</span><textarea className="textarea" rows={4} value={body} onChange={(e) => setBody(e.target.value)} required /></label>
          <FilePicker files={files} onChange={setFiles} max={5} />
          {error && <div className="notice error" role="alert">{error}</div>}
          <div className="row"><button type="submit" className="btn primary" disabled={busy || !body.trim()}>{busy && <span className="spinner" />} Send reply</button>
            {ticket.status === 'solved' && <span className="faint small">Replying opens the request again.</span>}</div>
        </form>
      )}
    </main>
  );
}
