import { demoSession } from './lib/api';
import { linkHandler } from './lib/router';

/** The front door: the two sides of the desk, and in the demo the sample companies to try them with. */
export function Home() {
  const demo = demoSession();
  return (
    <main id="main" className="narrow stack home">
      <header className="stack" style={{ '--gap': '6px' } as React.CSSProperties}>
        <h1>Desk</h1>
        <p className="muted">A help desk for small software and hardware companies. Customers write in from a help page; the team answers from one shared queue.</p>
      </header>
      <div className="grid-2">
        <section className="card pad stack">
          <h2>I am a customer</h2>
          <p className="muted small">No account needed. You get a private link to follow your request.</p>
          {demo ? (
            <>
              <a className="btn primary" href="/help/northwind" onClick={linkHandler('/help/northwind')}>Northwind Cloud help</a>
              <a className="btn" href="/help/brightlane" onClick={linkHandler('/help/brightlane')}>Brightlane Hardware help</a>
            </>
          ) : <p className="small">Use the help page address your supplier gave you.</p>}
        </section>
        <section className="card pad stack">
          <h2>I work on a desk</h2>
          <p className="muted small">Agents, admins and owners sign in here. One account can work in several companies.</p>
          <a className="btn primary" href="/app" onClick={linkHandler('/app')}>Agent sign in</a>
        </section>
      </div>
      {demo && (
        <p className="small muted">
          Try it both ways: open a request on a help page, then sign in as Maya and watch it arrive live. Emails the app sends land in the Emails panel above.
        </p>
      )}
    </main>
  );
}
