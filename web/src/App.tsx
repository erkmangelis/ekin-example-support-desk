import { useEffect, useState } from 'react';
import { AgentApp } from './agent/AgentApp';
import { CustomerTicket } from './customer/CustomerTicket';
import { HelpPage } from './customer/HelpPage';
import { PayPage } from './customer/PayPage';
import { EkinBar } from './demo/EkinBar';
import { Home } from './Home';
import { onDemoExpired, startDemo } from './lib/api';
import { usePath } from './lib/router';
import { ToastProvider } from './ui/Toast';

export function App() {
  const path = usePath();
  const [ready, setReady] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  useEffect(() => {
    // The demo hands this tab its own copy of the data; a real deployment answers 404 and runs as is.
    startDemo().then(() => setReady(true), (e: Error) => setProblem(e.message));
    onDemoExpired(() => {
      sessionStorage.clear();
      void startDemo(true).then(() => location.reload());
    });
  }, []);

  if (problem) {
    return <div className="center-page"><div className="card pad stack" style={{ maxWidth: 420, textAlign: 'center' }}><h2>The demo is not available</h2><p className="muted">{problem}</p><button type="button" className="btn primary" onClick={() => location.reload()}>Try again</button></div></div>;
  }
  if (!ready) return null;

  const help = /^\/help\/([a-z0-9-]+)\/?$/.exec(path);
  const ticket = /^\/t\/([A-Za-z0-9_-]+)$/.exec(path);
  const pay = /^\/pay\/([A-Za-z0-9_]+)$/.exec(path);
  return (
    <ToastProvider>
      <a href="#main" className="sr-only">Skip to content</a>
      <EkinBar />
      {path.startsWith('/app') ? <AgentApp path={path.replace(/\/$/, '') || '/app'} /> :
        help ? <HelpPage slug={help[1]!} /> :
        ticket ? <CustomerTicket token={ticket[1]!} /> :
        pay ? <PayPage id={pay[1]!} /> :
        <Home />}
    </ToastProvider>
  );
}
