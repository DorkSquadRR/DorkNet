import { useState } from 'react';
import { useSearchParams } from 'react-router';
import { post } from '../lib/api';
import { PageHeader } from '../components/PageHeader';

const MAX = 900;

// Server error code -> friendly copy.
const ERRORS: Record<string, string> = {
  missing_code: 'Enter the code from the game.',
  invalid_code: "That code isn't valid. Press Ban Appeal in the game to get a new one.",
  missing_message: 'Write why the ban should end.',
  message_too_long: `Keep it under ${MAX} characters.`,
  not_banned: 'This account is not banned any more. Restart the game to play.',
  already_sent: 'Your last appeal is still waiting for an answer.',
};

// The game's "Ban Appeal" button opens /ban-appeal?code=….
export function BanAppeal() {
  const [params] = useSearchParams();
  const [code, setCode] = useState(params.get('code') ?? '');
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [sent, setSent] = useState(false);

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setErr(null);
    try {
      await post('/ban-appeal', { Code: code, Message: message });
      setSent(true);
    } catch (e) {
      const key = (e as Error).message;
      setErr(ERRORS[key] ?? key);
    } finally {
      setBusy(false);
    }
  };

  if (sent) {
    return (
      <div className="card max-w-lg p-6">
        <h1>Appeal sent</h1>
        <p className="mt-2 text-ink-300">
          The people who run this server will read it. If they lift the ban, you can play again right away.
        </p>
      </div>
    );
  }

  return (
    <div className="max-w-lg">
      <PageHeader title="Appeal a ban" blurb="Tell the people who run this server why your ban should end." />

      <form onSubmit={submit} className="card space-y-4 p-5">
        <label className="block">
          <span className="label">Code from the game</span>
          <input
            className="input mt-1 font-mono tracking-wider"
            value={code}
            onChange={(e) => { setCode(e.target.value.toUpperCase()); setErr(null); }}
            autoComplete="off"
          />
        </label>

        <label className="block">
          <span className="label">Your message</span>
          <textarea
            className="input mt-1"
            rows={7}
            maxLength={MAX}
            value={message}
            onChange={(e) => { setMessage(e.target.value); setErr(null); }}
          />
        </label>

        {err && (
          <div role="alert" className="problem">{err}</div>
        )}

        <button type="submit" disabled={busy} className="btn-primary w-full">
          {busy ? 'Sending…' : 'Send appeal'}
        </button>
      </form>
    </div>
  );
}
