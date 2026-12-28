import { useState } from 'react';
import { api, ApiError, demoSession, setToken } from '../lib/api';
import { linkHandler } from '../lib/router';

/** Agents sign in. In the demo, every sample account is one click away. */
export function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const demo = demoSession();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const signIn = async (address: string, secret: string) => {
    setBusy(address);
    setError(null);
    try {
      const result = await api<{ accessToken: string }>('/v1/auth/login', { method: 'POST', json: { email: address, password: secret } });
      setToken(result.accessToken);
      onSignedIn();
    } catch (e) {
      const apiError = e as ApiError;
      setError(apiError.status === 401 ? 'That email and password do not match.' : apiError.message);
      setBusy(null);
    }
  };

  return (
    <main id="main" className="signin">
      <div className="signin-card card">
        <h1>Sign in to the desk</h1>
        <p className="muted">Answer customers, assign tickets and run your team.</p>
        {demo && (
          <div className="stack">
            <p className="small">Pick a sample account. Each one sees only the desks it belongs to.</p>
            <ul className="account-list">
              {demo.accounts.map((account) => (
                <li key={account.email}>
                  <button type="button" className="account" disabled={busy !== null} onClick={() => signIn(account.email, demo.password)}>
                    <span className="avatar">{account.name.charAt(0)}</span>
                    <span className="grow"><strong>{account.name}</strong><span className="faint small block">{account.description}</span></span>
                    {busy === account.email && <span className="spinner" />}
                  </button>
                </li>
              ))}
            </ul>
            <p className="faint small">Password for all of them: {demo.password}</p>
          </div>
        )}
        <form className="stack" onSubmit={(e) => { e.preventDefault(); void signIn(email, password); }}>
          <label className="field"><span>Email</span><input className="input" type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required /></label>
          <label className="field"><span>Password</span><input className="input" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} required /></label>
          {error && <div className="notice error" role="alert">{error}</div>}
          <button type="submit" className={demo ? 'btn block' : 'btn primary block'} disabled={busy !== null || !email || !password}>Sign in</button>
        </form>
        <a href="/" onClick={linkHandler('/')} className="small">← Back</a>
      </div>
    </main>
  );
}
