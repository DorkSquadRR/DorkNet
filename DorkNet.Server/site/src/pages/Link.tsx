import { useEffect, useState } from 'react';
import { Link as RouterLink, useNavigate, useSearchParams } from 'react-router';
import { PageHeader } from '../components/PageHeader';
import { errorCopy, getMe, link, LINK_ERRORS, localPath, signInUrl, type AccountMe } from '../lib/account';

// After a first sign-in with the provider: prove which DorkNet account this
// identity belongs to, once, with that account's password.
export function Link() {
  const [params] = useSearchParams();
  const returnUrl = localPath(params.get('returnUrl'));
  const navigate = useNavigate();
  const [me, setMe] = useState<AccountMe | null>(null);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  useEffect(() => {
    getMe(true).then((m) => {
      // Signed in with nothing waiting to be linked: nothing to do here. (A
      // signed-in visitor can still link a new identity, e.g. a second
      // account's.)
      if (m.signedIn && !m.pendingLink) navigate(returnUrl, { replace: true });
      else setMe(m);
    }).catch((e) => setErr((e as Error).message));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setErr(null);
    try {
      await link(username.trim(), password);
      await getMe(true);
      window.location.assign(returnUrl); // the header re-reads who is signed in
    } catch (e) {
      const key = (e as Error).message;
      setErr(errorCopy(LINK_ERRORS, key, key));
    } finally {
      setBusy(false);
    }
  };

  if (me && !me.pendingLink) {
    return (
      <div className="card max-w-lg space-y-3 p-5 text-ink-300">
        <h1 className="text-ink-50">Link your account</h1>
        <p>Your sign-in expired before it was linked.</p>
        {me.signInAvailable && <a className="btn-primary" href={signInUrl(returnUrl)}>Sign in again</a>}
      </div>
    );
  }

  return (
    <div className="max-w-lg">
      <PageHeader
        title="Link your DorkNet account"
        blurb={<>
          You signed in{me?.pendingLink?.email ? <> as <span className="text-ink-200">{me.pendingLink.email}</span></> : null}.
          Enter your DorkNet username and password once to connect them; after that, signing in is enough.
        </>}
      />
      <form onSubmit={submit} className="card space-y-4 p-5">
        <div className="space-y-1.5">
          <label className="label" htmlFor="username">DorkNet username</label>
          <input id="username" className="input" autoComplete="username" required
                 value={username} onChange={(e) => setUsername(e.target.value)} />
        </div>
        <div className="space-y-1.5">
          <label className="label" htmlFor="password">Password</label>
          <input id="password" type="password" className="input" autoComplete="current-password" required
                 value={password} onChange={(e) => setPassword(e.target.value)} />
        </div>
        {err && <div className="problem">{err}</div>}
        <button type="submit" disabled={busy} className="btn-primary w-full">{busy ? 'Linking…' : 'Link account'}</button>
        <p className="text-[13px] text-ink-400">
          No account yet? <RouterLink className="link" to="/join">Join with a signup code</RouterLink>, then come back here.
        </p>
      </form>
    </div>
  );
}
