import type { SignInSettings } from '../../lib/settings';
import { num } from '../../lib/format';
import { Status } from '../Status';
import { useToast } from '../Toast';

// The sign-in provider as the server is set up now. Changing it means
// changing the server's environment, so nothing here can be edited.
export function SignInInfo({ value: v }: { value: SignInSettings }) {
  const missing = [!v.authority && 'Authority', !v.clientId && 'ClientId', !v.hasClientSecret && 'ClientSecret'].filter(Boolean) as string[];
  const facts: Array<[string, React.ReactNode]> = v.configured ? [
    ['Button says', `Sign in with ${v.displayName}`],
    ['Issuer', <span className="break-all font-mono text-[12.5px]">{v.authority}</span>],
    ['Client ID', <span className="break-all font-mono text-[12.5px]">{v.clientId}</span>],
    ['Client secret', 'Set, never shown'],
    ['Asks the provider for', v.scopes.join(', ')],
    ['Reads the userinfo page too', v.useUserInfoEndpoint ? 'Yes' : 'No'],
    ['Players linked', num(v.linkedPlayers)],
    ['Downloads', v.downloadsNeedSignIn ? 'Only after signing in' : 'Open to everyone'],
  ] : [];
  return (
    <div>
      {v.configured
        ? v.problem
          ? <p role="alert"><Status kind="bad">Not working</Status> <span className="ml-1.5 text-ink-300">The server couldn't use the provider. {v.problem}</span></p>
          : <p><Status kind="ok">Working</Status> <span className="ml-1.5 text-ink-300">The provider answers.</span></p>
        : (
          <p>
            <Status kind="off">Off</Status>{' '}
            <span className="ml-1.5 text-ink-300">
              Everyone signs in with their username and password. To turn it on, set{' '}
              {missing.map((name, i) => <span key={name}>{i > 0 && (i === missing.length - 1 ? ' and ' : ', ')}<code className="font-mono text-[12.5px]">DorkNet__SignIn__{name}</code></span>)}{' '}
              on the server and restart it.
            </span>
          </p>
        )}
      {facts.length > 0 && (
        <dl className="mt-2.5 divide-y divide-ink-800">
          {facts.map(([label, value]) => (
            <div key={label} className="flex justify-between gap-4 py-[7px]">
              <dt className="shrink-0 text-ink-400">{label}</dt>
              <dd className="min-w-0 text-right font-medium">{value}</dd>
            </div>
          ))}
        </dl>
      )}
      <h3 className="mt-4">Callback addresses</h3>
      <p className="mb-2 text-[13px] text-ink-400">Add both at the provider, or it refuses the sign-in.</p>
      <Address label="Website" url={v.websiteCallback} />
      <Address label="Admin panel" url={v.adminCallback} />
    </div>
  );
}

function Address({ label, url }: { label: string; url: string }) {
  const toast = useToast();
  const copy = async () => {
    try { await navigator.clipboard.writeText(url); toast.push('Address copied.', 'success'); }
    catch { toast.push("Couldn't copy it. Select the address and copy it yourself.", 'error'); }
  };
  return (
    <div className="flex items-center gap-3 py-1.5">
      <div className="min-w-0 flex-1">
        <div className="text-[13px] text-ink-400">{label}</div>
        <div className="break-all font-mono text-[12.5px]">{url}</div>
      </div>
      <button type="button" className="btn-secondary btn-sm" onClick={copy} aria-label={`Copy the ${label.toLowerCase()} address`}>Copy</button>
    </div>
  );
}
