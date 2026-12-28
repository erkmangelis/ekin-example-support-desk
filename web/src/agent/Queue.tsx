import { useEffect, useState } from 'react';
import { api } from '../lib/api';
import { ago, capital } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { Counts, Desk, Page, TicketSummary } from '../lib/types';

const VIEWS = [
  ['active', 'Active'], ['open', 'Open'], ['pending', 'Pending'], ['solved', 'Solved'], ['closed', 'Closed'], ['all', 'All'],
] as const;

/** The ticket queue: newest activity first, filtered by status, assignee and text. Refreshes on live events. */
export function Queue({ desk, tick }: { desk: Desk; tick: number }) {
  const [status, setStatus] = useState<string>('active');
  const [assignee, setAssignee] = useState('');
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<Page<TicketSummary> | null>(null);
  const [counts, setCounts] = useState<Counts | null>(null);

  useEffect(() => {
    const params = new URLSearchParams({ status, page: String(page) });
    if (assignee) params.set('assignee', assignee);
    if (query) params.set('q', query);
    api<Page<TicketSummary>>(`/v1/tickets?${params}`).then(setResult, () => setResult({ items: [], page: 1, pageSize: 25, totalCount: 0 }));
    api<Counts>('/v1/tickets/counts').then(setCounts, () => {});
  }, [status, assignee, query, page, tick]);

  const count = (view: string) => counts && (view === 'active' ? counts.open + counts.pending : (counts as unknown as Record<string, number>)[view]);
  const pages = result ? Math.max(1, Math.ceil(result.totalCount / result.pageSize)) : 1;

  return (
    <div className="stack">
      <div className="row spread wrap">
        <h1>{desk.name}</h1>
        <a className="btn small" href={`/help/${desk.slug}`} target="_blank" rel="noreferrer">Open the help page</a>
      </div>
      <div className="row wrap" role="tablist" aria-label="Status">
        {VIEWS.map(([view, label]) => (
          <button key={view} type="button" role="tab" aria-selected={status === view} className={`chip${status === view ? ' on' : ''}`} onClick={() => { setStatus(view); setPage(1); }}>
            {label}{count(view) != null && view !== 'all' && <span className="chip-count">{count(view)}</span>}
          </button>
        ))}
      </div>
      <form className="row wrap" onSubmit={(e) => { e.preventDefault(); setQuery(search.trim()); setPage(1); }}>
        <input className="input grow" type="search" placeholder="Search subject, customer or #number" value={search} onChange={(e) => setSearch(e.target.value)} aria-label="Search" />
        <select className="input" value={assignee} onChange={(e) => { setAssignee(e.target.value); setPage(1); }} aria-label="Assignee">
          <option value="">Anyone</option>
          <option value="me">Mine{counts ? ` (${counts.mine})` : ''}</option>
          <option value="unassigned">Unassigned{counts ? ` (${counts.unassigned})` : ''}</option>
        </select>
        <button type="submit" className="btn">Search</button>
      </form>
      {result === null ? (
        <div className="stack">{[0, 1, 2, 3].map((i) => <div key={i} className="skeleton" style={{ height: 56 }} />)}</div>
      ) : result.items.length === 0 ? (
        <div className="card pad empty"><strong>No tickets here</strong>New requests from the help page show up the moment they arrive.</div>
      ) : (
        <ul className="queue card">
          {result.items.map((ticket) => (
            <li key={ticket.id}>
              <a href={`/app/tickets/${ticket.number}`} onClick={linkHandler(`/app/tickets/${ticket.number}`)} className="queue-row">
                <span className="faint tabular">#{ticket.number}</span>
                <span className="grow queue-main">
                  <strong>{ticket.subject}</strong>
                  <span className="faint small">{ticket.customerName} · {ticket.messages} message{ticket.messages === 1 ? '' : 's'} · {ago(ticket.lastActivityAt)}</span>
                </span>
                {ticket.priority !== 'normal' && <span className={`prio ${ticket.priority}`}>{capital(ticket.priority)}</span>}
                <span className={`status ${ticket.status}`}>{capital(ticket.status)}</span>
                <span className="assignee small">{ticket.assignee?.name ?? <span className="faint">Unassigned</span>}</span>
              </a>
            </li>
          ))}
        </ul>
      )}
      {pages > 1 && (
        <div className="row">
          <button type="button" className="btn small" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</button>
          <span className="small muted">Page {page} of {pages}</span>
          <button type="button" className="btn small" disabled={page >= pages} onClick={() => setPage(page + 1)}>Next</button>
        </div>
      )}
    </div>
  );
}
