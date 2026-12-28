import { useEffect, useState } from 'react';
import { api, ApiError, form } from '../lib/api';
import { bytes } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { HelpPage as Help } from '../lib/types';
import { FilePicker } from '../ui/Conversation';

/** A company's public help page: anyone can write in, no account needed. */
export function HelpPage({ slug }: { slug: string }) {
  const [page, setPage] = useState<Help | null>(null);
  const [missing, setMissing] = useState(false);
  const [fields, setFields] = useState({ name: '', email: '', subject: '', message: '' });
  const [files, setFiles] = useState<File[]>([]);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState<{ number: number; link: string } | null>(null);

  useEffect(() => {
    api<Help>(`/v1/help/${slug}`).then(setPage, () => setMissing(true));
  }, [slug]);

  if (missing) return <main id="main" className="narrow"><div className="card pad empty"><strong>No help desk here</strong>Check the address and try again.</div></main>;
  if (!page) return <main id="main" className="narrow"><div className="skeleton" style={{ height: 320 }} /></main>;

  const set = (key: keyof typeof fields) => (event: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) => setFields({ ...fields, [key]: event.target.value });
  const fieldError = (key: string) => error?.errors?.[key]?.[0];

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      setSent(await api(`/v1/help/${slug}/tickets`, { method: 'POST', body: form(fields, files) }));
    } catch (e) {
      setError(e as ApiError);
    } finally {
      setBusy(false);
    }
  };

  return (
    <main id="main" className="narrow stack">
      <header className="help-head">
        <div className="logo-tile">{page.name.charAt(0)}</div>
        <div>
          <h1>{page.name} support</h1>
          <p className="muted">{page.greeting ?? 'Tell us what is going on and we will get back to you by email.'}</p>
        </div>
      </header>
      {sent ? (
        <div className="card pad stack">
          <h2>Thanks, we got it</h2>
          <p>Your request is number <strong>#{sent.number}</strong>. We sent the link to your email too; it is the only way back in, so keep it.</p>
          <a className="btn primary" href={sent.link} onClick={linkHandler(sent.link)}>Follow your request</a>
        </div>
      ) : (
        <form className="card pad stack" onSubmit={submit} noValidate>
          <div className="grid-2">
            <label className="field"><span>Your name</span><input className="input" value={fields.name} onChange={set('name')} autoComplete="name" required />{fieldError('name') && <span className="field-error">{fieldError('name')}</span>}</label>
            <label className="field"><span>Email</span><input className="input" type="email" value={fields.email} onChange={set('email')} autoComplete="email" required />{fieldError('email') && <span className="field-error">{fieldError('email')}</span>}</label>
          </div>
          <label className="field"><span>Subject</span><input className="input" value={fields.subject} onChange={set('subject')} required />{fieldError('subject') && <span className="field-error">{fieldError('subject')}</span>}</label>
          <label className="field"><span>How can we help?</span><textarea className="textarea" rows={6} value={fields.message} onChange={set('message')} required />{fieldError('message') && <span className="field-error">{fieldError('message')}</span>}</label>
          <FilePicker files={files} onChange={setFiles} max={page.maxFiles} />
          <p className="faint small">Images, PDFs and text files up to {bytes(page.maxFileBytes)} each.</p>
          {error && !error.errors && <div className="notice error" role="alert">{error.message}</div>}
          <button type="submit" className="btn primary" disabled={busy}>{busy && <span className="spinner" />} Send</button>
        </form>
      )}
    </main>
  );
}
