import { Settings } from './Settings';
import { SignupCodes } from './SignupCodes';
import { PageHeader } from '../components/PageHeader';
import { useTabParam } from '../components/Tabs';

// Server-wide configuration: runtime toggles plus the single-use signup
// invite codes (an access-control setting in its own right). Old
// /signup-codes route redirects here with ?tab=signup.
export function SettingsHome() {
  const [tab] = useTabParam<'server' | 'signup'>('server', ['server', 'signup']);
  return (
    <div>
      <PageHeader title={({ server: 'Settings', signup: 'Signup codes' })[tab]} />
      {tab === 'server' && <Settings embedded />}
      {tab === 'signup' && <SignupCodes embedded />}
    </div>
  );
}
