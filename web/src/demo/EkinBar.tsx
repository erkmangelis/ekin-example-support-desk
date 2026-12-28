import { useEffect, useState } from 'react';
import { api, demoSession } from '../lib/api';
import { navigate } from '../lib/router';
import type { DemoEmail } from '../lib/types';
import { Dialog } from '../ui/Dialog';
import { Copy, External, Inbox, Info, Refresh } from '../ui/Icons';
import { useToast } from '../ui/Toast';
import './ekin.css';

// Everything in this file is about the demo, not about the desk. It is the only part of the page
// in Ekin's colours; the app itself has its own look.

const REPO = 'https://github.com/erkmangelis/ekin-example-support-desk';
const COMMAND = 'ek new SupportDesk --auth identity --db postgres --email smtp --jobs hangfire --storage s3 --realtime --tenancy shared --billing plans --agents claude';
const CONFIGURATOR = 'https://getekin.dev/new/?name=SupportDesk&auth=identity&db=postgres&email=smtp&jobs=hangfire&storage=s3&realtime=true&tenancy=shared&billing=plans&agents=claude';

const OPTIONS: [string, string][] = [
  ['--tenancy shared', 'Every company is an organization in one shared database. Ekin keeps their tickets apart with a query filter, and one person can work in several.'],
  ['--billing plans', 'Free, Team and Business plans with seat, ticket and storage limits. Payments go through a simulated provider written for this demo.'],
  ['--auth identity', 'Agents sign in with email and password. Customers never get an account: a secret link opens their request.'],
  ['--db postgres', 'Many companies writing at once, case-insensitive search, and a database per visitor for this demo.'],
  ['--storage s3', 'Screenshots and logs on tickets go to S3-compatible storage (RustFS here), checked by their bytes, never trusted by name.'],
  ['--realtime', 'New tickets and replies reach every agent of the desk the moment they happen.'],
  ['--jobs hangfire', 'Emails go out after the request in a job that sends each message once, and solved tickets close themselves after 7 days.'],
  ['--email smtp', 'Customers get their link and every reply by email; agents hear about tickets given to them.'],
  ['--agents claude', 'Guidance for AI coding agents, kept up to date by Ekin.'],
];

export function EkinBar() {
  const [hidden, setHidden] = useState(() => sessionStorage.getItem('desk.bar') === 'hidden');
  const [panel, setPanel] = useState<'about' | 'inbox' | null>(null);
  const [count, setCount] = useState(0);
  const session = demoSession();

  useEffect(() => {
    if (!session) return;
    let live = true;
    const poll = () => api<DemoEmail[]>('/v1/demo/inbox').then((mail) => live && setCount(mail.length), () => {});
    poll();
    const timer = window.setInterval(poll, 4000);
    return () => { live = false; window.clearInterval(timer); };
  }, [session]);

  const hide = (value: boolean) => {
    setHidden(value);
    sessionStorage.setItem('desk.bar', value ? 'hidden' : 'shown');
  };

  if (!session) return null;

  return (
    <>
      {hidden ? (
        <button type="button" className="ekin-pill" onClick={() => hide(false)} aria-label="Show the Ekin example bar">
          <img src="/ekin-mark.svg" alt="" width="18" height="18" /> Ekin example
        </button>
      ) : (
        <div className="ekin-bar" role="region" aria-label="About this example">
          <div className="ekin-bar-inner">
            <img src="/ekin-mark.svg" alt="" width="22" height="22" />
            <p className="ekin-bar-text">
              <strong>Example app made with Ekin.</strong>{' '}
              <span className="ekin-bar-sub">Your own copy of the sample data: change anything, close the tab and it starts fresh.</span>
            </p>
            <div className="ekin-bar-actions">
              <button type="button" className="ekin-btn" onClick={() => setPanel('inbox')}>
                <Inbox /> <span>Emails</span>{count > 0 && <span className="ekin-count">{count}</span>}
              </button>
              <button type="button" className="ekin-btn strong" onClick={() => setPanel('about')}>
                <Info /> <span>How it's built</span>
              </button>
              <button type="button" className="ekin-btn icon" onClick={() => hide(true)} aria-label="Hide this bar">×</button>
            </div>
          </div>
        </div>
      )}
      {panel === 'about' && <About onClose={() => setPanel(null)} />}
      {panel === 'inbox' && <InboxPanel onClose={() => setPanel(null)} />}
    </>
  );
}

function About({ onClose }: { onClose: () => void }) {
  const toast = useToast();
  return (
    <Dialog title="How this app is built" onClose={onClose} drawer>
      <div className="stack ekin-about" style={{ '--gap': '22px' } as React.CSSProperties}>
        <p>
          A help desk for companies that support their customers. It was generated with <strong>Ekin 1.5.0</strong>, then the desk
          features and this web page were written on top. <em>Northwind Cloud</em>, <em>Brightlane Hardware</em> and their customers are made up.
        </p>

        <section className="stack">
          <h3>The command</h3>
          <div className="ekin-code">
            <code>{COMMAND}</code>
            <button type="button" className="btn ghost icon-btn" aria-label="Copy the command" onClick={() => navigator.clipboard.writeText(COMMAND).then(() => toast('Command copied'))}>
              <Copy />
            </button>
          </div>
        </section>

        <section className="stack">
          <h3>Why these options</h3>
          <dl className="ekin-options">
            {OPTIONS.map(([option, why]) => (
              <div key={option}>
                <dt><code>{option}</code></dt>
                <dd>{why}</dd>
              </div>
            ))}
          </dl>
        </section>

        <section className="stack">
          <h3>Try it yourself</h3>
          <div className="stack" style={{ '--gap': '8px' } as React.CSSProperties}>
            <a className="btn primary" href={CONFIGURATOR} target="_blank" rel="noopener noreferrer">Open this setup in the configurator <External /></a>
            <a className="btn" href={REPO} target="_blank" rel="noopener noreferrer">Source code <External /></a>
            <a className="btn" href={`${REPO}/blob/main/docs/findings.md`} target="_blank" rel="noopener noreferrer">What fit, and what didn't <External /></a>
          </div>
        </section>

        <section className="stack small muted">
          <h3>Demo only</h3>
          <p>Each tab gets a private copy of the sample data, deleted after {demoSession()?.idleMinutes ?? 45} idle minutes. Emails are caught and shown here instead of being sent. None of this is part of the desk itself.</p>
          <button type="button" className="btn small" onClick={() => { sessionStorage.clear(); location.assign('/'); }}>
            <Refresh /> Start again with fresh data
          </button>
        </section>
      </div>
    </Dialog>
  );
}

const LINK = /\/(t\/[A-Za-z0-9_-]{43}|app\/tickets\/\d+\?org=[0-9a-f-]+)/;

function InboxPanel({ onClose }: { onClose: () => void }) {
  const [mail, setMail] = useState<DemoEmail[] | null>(null);
  const [open, setOpen] = useState<DemoEmail | null>(null);

  useEffect(() => {
    api<DemoEmail[]>('/v1/demo/inbox').then(setMail, () => setMail([]));
  }, []);

  return (
    <Dialog title={open ? open.subject : 'Emails sent'} onClose={onClose} drawer>
      {open ? (
        <div className="stack">
          <button type="button" className="btn small ghost" style={{ alignSelf: 'flex-start' }} onClick={() => setOpen(null)}>← All emails</button>
          <p className="small muted">To {open.to} · {new Date(open.sentAt).toLocaleString('en-GB')}</p>
          <div className="ekin-mail">{open.textBody.replace(/https?:\/\/\S+/g, '').trim()}</div>
          {LINK.exec(open.textBody) && (
            <button
              type="button"
              className="btn primary"
              onClick={() => { const link = LINK.exec(open.textBody)?.[0]; if (link) { onClose(); navigate(link); } }}
            >
              Open the link in this email
            </button>
          )}
        </div>
      ) : mail === null ? (
        <div className="stack">{[0, 1, 2].map((i) => <div key={i} className="skeleton" style={{ height: 58 }} />)}</div>
      ) : mail.length === 0 ? (
        <div className="empty">
          <strong>No emails yet</strong>
          Open a request on a help page or reply to one, and the email shows up here.
        </div>
      ) : (
        <ul className="ekin-inbox">
          {mail.map((message) => (
            <li key={message.id}>
              <button type="button" onClick={() => setOpen(message)}>
                <span className="row spread"><strong>{message.to}</strong><span className="faint small">{new Date(message.sentAt).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}</span></span>
                <span className="small">{message.subject}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </Dialog>
  );
}
