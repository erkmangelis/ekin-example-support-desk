import { useCallback, useEffect, useState } from 'react';
import { api, ApiError, form } from '../lib/api';
import { ago, capital } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { TeamMember, Ticket } from '../lib/types';
import { Conversation, FilePicker } from '../ui/Conversation';
import { useToast } from '../ui/Toast';

/** One ticket: the conversation, a reply box with internal notes, and status, priority and assignee. */
export function TicketView({ number, tick }: { number: number; tick: number }) {
  const toast = useToast();
  const [ticket, setTicket] = useState<Ticket | null>(null);
  const [missing, setMissing] = useState(false);
  const [team, setTeam] = useState<TeamMember[]>([]);
  const [body, setBody] = useState('');
  const [internal, setInternal] = useState(false);
  const [after, setAfter] = useState('pending');
  const [files, setFiles] = useState<File[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => api<Ticket>(`/v1/tickets/${number}`).then(setTicket, () => setMissing(true)), [number]);
  useEffect(() => { void load(); }, [load, tick]);
  useEffect(() => { api<TeamMember[]>('/v1/desk/team').then(setTeam, () => {}); }, []);

  if (missing) return <div className="card pad empty"><strong>Ticket not found</strong><a href="/app" onClick={linkHandler('/app')}>Back to the queue</a></div>;
  if (!ticket) return <div className="skeleton" style={{ height: 400 }} />;

  const change = async (patch: Record<string, string>) => {
    try {
      setTicket(await api<Ticket>(`/v1/tickets/${number}`, { method: 'PATCH', json: patch }));
    } catch (e) {
      toast((e as ApiError).message);
    }
  };

  const reply = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/v1/tickets/${number}/messages`, { method: 'POST', body: form({ body, internal, status: internal ? undefined : after }, files) });
      setBody('');
      setFiles([]);
      await load();
      toast(internal ? 'Note added' : 'Reply sent to the customer');
    } catch (e) {
      setError((e as ApiError).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="ticket-layout">
      <section className="stack">
        <a href="/app" onClick={linkHandler('/app')} className="small">← Queue</a>
        <div className="stack" style={{ '--gap': '4px' } as React.CSSProperties}>
          <p className="muted small">#{ticket.number} · {ticket.customerName} &lt;{ticket.customerEmail}&gt; · opened {ago(ticket.openedAt)}</p>
          <h1>{ticket.subject}</h1>
        </div>
        <Conversation messages={ticket.messages} filePath={(id) => `/v1/tickets/${number}/files/${id}`} />
        <form className={`card pad stack reply${internal ? ' internal' : ''}`} onSubmit={reply}>
          <div className="row" role="tablist">
            <button type="button" role="tab" aria-selected={!internal} className={`chip${!internal ? ' on' : ''}`} onClick={() => setInternal(false)}>Reply to customer</button>
            <button type="button" role="tab" aria-selected={internal} className={`chip${internal ? ' on' : ''}`} onClick={() => setInternal(true)}>Internal note</button>
          </div>
          <textarea className="textarea" rows={5} value={body} onChange={(e) => setBody(e.target.value)} placeholder={internal ? 'Only your team sees this.' : `Write to ${ticket.customerName}…`} aria-label="Message" required />
          <FilePicker files={files} onChange={setFiles} max={5} />
          {error && <div className="notice error" role="alert">{error}</div>}
          <div className="row wrap">
            <button type="submit" className="btn primary" disabled={busy || !body.trim()}>{busy && <span className="spinner" />} {internal ? 'Add note' : 'Send'}</button>
            {!internal && (
              <label className="row small">then set to
                <select className="input" value={after} onChange={(e) => setAfter(e.target.value)}>
                  <option value="pending">Pending</option><option value="open">Open</option><option value="solved">Solved</option>
                </select>
              </label>
            )}
          </div>
        </form>
      </section>
      <aside className="stack ticket-side">
        <div className="card pad stack">
          <label className="field"><span>Status</span>
            <select className="input" value={ticket.status} onChange={(e) => void change({ status: e.target.value })}>
              {['open', 'pending', 'solved', 'closed'].map((value) => <option key={value} value={value}>{capital(value)}</option>)}
            </select>
          </label>
          <label className="field"><span>Priority</span>
            <select className="input" value={ticket.priority} onChange={(e) => void change({ priority: e.target.value })}>
              {['low', 'normal', 'high', 'urgent'].map((value) => <option key={value} value={value}>{capital(value)}</option>)}
            </select>
          </label>
          <label className="field"><span>Assignee</span>
            <select className="input" value={ticket.assignee?.userId ?? ''} onChange={(e) => void change({ assigneeId: e.target.value })}>
              <option value="">Unassigned</option>
              {team.map((member) => <option key={member.userId} value={member.userId}>{member.name}</option>)}
            </select>
          </label>
        </div>
        <div className="card pad stack">
          <h3>History</h3>
          {ticket.history.length === 0 ? <p className="faint small">No changes yet.</p> : (
            <ol className="history">
              {[...ticket.history].reverse().map((entry, index) => (
                <li key={index} className="small">
                  <strong>{entry.actorName ?? 'System'}</strong> set {entry.field} {entry.from ? <>from <em>{entry.from}</em> </> : null}to <em>{entry.to ?? 'nobody'}</em>
                  <span className="faint block">{ago(entry.at)}</span>
                </li>
              ))}
            </ol>
          )}
        </div>
      </aside>
    </div>
  );
}
