import { createContext, useContext } from 'react';
import { useChanges } from './changes';
import { useLive } from './useLive';
import type { Summary } from './ops';

interface Value { data: Summary | null; error: string | null; refresh: () => Promise<void> }

const Ctx = createContext<Value>({ data: null, error: null, refresh: async () => {} });

// The counts in the menu and the problem indicator, read once for the whole
// panel.
export function SummaryProvider({ children }: { children: React.ReactNode }) {
  const { data, error, refresh } = useLive<Summary>('/summary', 15_000);
  useChanges(refresh);
  return <Ctx.Provider value={{ data, error, refresh }}>{children}</Ctx.Provider>;
}

export const useSummary = () => useContext(Ctx);
