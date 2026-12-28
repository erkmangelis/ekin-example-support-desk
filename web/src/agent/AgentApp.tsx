import { useCallback, useEffect, useState } from 'react';
import { api, currentDesk, liveEvents, onSignOut, setCurrentDesk, setToken, token } from '../lib/api';
import { linkHandler, navigate } from '../lib/router';
import type { Desk } from '../lib/types';
import { BillingPage } from './BillingPage';
import { NewDesk } from './NewDesk';
import { Queue } from './Queue';
import { SettingsPage } from './SettingsPage';
import { SignIn } from './SignIn';
import { TeamPage } from './TeamPage';
import { TicketView } from './TicketView';
import './agent.css';

/** The agents' side: one desk at a time, switched from the header, with live updates from Ekin's real-time stream. */
export function AgentApp({ path }: { path: string }) {
  const [signedIn, setSignedIn] = useState(() => token() !== null);
  const [desks, setDesks] = useState<Desk[] | null>(null);
  const [deskId, setDeskId] = useState<string | null>(null);
  const [tick, setTick] = useState(0);

  useEffect(() => onSignOut(() => setSignedIn(false)), []);

  const loadDesks = useCallback(async (prefer?: string) => {
    const mine = await api<Desk[]>('/v1/desks');
    setDesks(mine);
    const wanted = prefer ?? new URLSearchParams(location.search).get('org') ?? currentDesk();
    const chosen = mine.find((desk) => desk.organizationId === wanted) ?? mine[0];
    if (chosen) {
      setCurrentDesk(chosen.organizationId);
      setDeskId(chosen.organizationId);
    }
  }, []);

  useEffect(() => {
    if (signedIn) void loadDesks();
  }, [signedIn, loadDesks]);

  // One stream for every desk the agent is in; only events for the open desk refresh the page.
  useEffect(() => {
    if (!signedIn) return;
    return liveEvents((_, data) => {
      const organizationId = data.organizationId ?? data.ticket?.organizationId;
      if (organizationId === currentDesk()) setTick((value) => value + 1);
    });
  }, [signedIn]);

  if (!signedIn) return <SignIn onSignedIn={() => setSignedIn(true)} />;
  if (desks === null) return <div className="center-page"><span className="spinner" /></div>;
  const desk = desks.find((item) => item.organizationId === deskId);
  if (!desk) return <NewDesk onCreated={(id) => loadDesks(id)} first />;

  const switchTo = (id: string) => {
    setCurrentDesk(id);
    setDeskId(id);
    navigate('/app');
  };
  const signOut = () => {
    setToken(null);
    setSignedIn(false);
    navigate('/app');
  };
  const ticket = /^\/app\/tickets\/(\d+)$/.exec(path);
  const tab = (to: string, label: string) => (
    <a href={to} onClick={linkHandler(to)} className={`nav-link${path === to || (to === '/app' && ticket) ? ' active' : ''}`}>{label}</a>
  );
  const manages = desk.role === 'owner' || desk.role === 'admin';

  return (
    <div className="agent-shell" key={desk.organizationId}>
      <header className="agent-top">
        <div className="agent-top-inner">
          <select className="input desk-switch" aria-label="Desk" value={desk.organizationId} onChange={(e) => (e.target.value === 'new' ? navigate('/app/new') : switchTo(e.target.value))}>
            {desks.map((item) => <option key={item.organizationId} value={item.organizationId}>{item.name}</option>)}
            <option value="new">+ Start a new desk</option>
          </select>
          <nav className="row">
            {tab('/app', 'Tickets')}
            {tab('/app/team', 'Team')}
            {manages && tab('/app/settings', 'Settings')}
            {tab('/app/billing', 'Billing')}
          </nav>
          <div className="row grow" style={{ justifyContent: 'flex-end' }}>
            <span className="faint small">{desk.role}</span>
            <button type="button" className="btn small ghost" onClick={signOut}>Sign out</button>
          </div>
        </div>
      </header>
      <main id="main" className="agent-main">
        {ticket ? <TicketView number={Number(ticket[1])} tick={tick} /> :
          path === '/app/team' ? <TeamPage desk={desk} /> :
          path === '/app/settings' ? <SettingsPage desk={desk} onSaved={() => loadDesks(desk.organizationId)} /> :
          path === '/app/billing' ? <BillingPage desk={desk} /> :
          path === '/app/new' ? <NewDesk onCreated={(id) => { void loadDesks(id); navigate('/app'); }} /> :
          <Queue desk={desk} tick={tick} />}
      </main>
    </div>
  );
}
