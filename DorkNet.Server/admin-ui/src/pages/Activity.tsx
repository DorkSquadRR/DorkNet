import { Audit } from './Audit';
import { PlayerLogs } from './PlayerLogs';
import { TestCases } from './TestCases';
import { PageHeader } from '../components/PageHeader';
import { useTabParam } from '../components/Tabs';

// Internal operations views in one place: the admin audit trail, the
// per-player HTTP request ring buffer, and QA test cases with the GitHub
// issues filed against them. Old /audit and /logs routes redirect here.
export function Activity() {
  const [tab] = useTabParam<'audit' | 'logs' | 'testcases'>(
    'audit', ['audit', 'logs', 'testcases']);
  return (
    <div>
      {/* Test cases brings its own header, with its filter and sync buttons. */}
      {tab !== 'testcases' && <PageHeader title={({ audit: 'Audit log', logs: 'Player requests' })[tab]} />}
      {tab === 'audit' && <Audit embedded />}
      {tab === 'logs' && <PlayerLogs embedded />}
      {tab === 'testcases' && <TestCases />}
    </div>
  );
}
