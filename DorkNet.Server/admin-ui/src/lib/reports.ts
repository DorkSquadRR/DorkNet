import type { QueuedReport } from './ops';

export interface ReportGroup { key: string; reports: QueuedReport[] }

// Reports about the same player, room or creation belong together: the most
// reported first, then the newest.
export function groupReports(reports: QueuedReport[]): ReportGroup[] {
  const groups = new Map<string, QueuedReport[]>();
  for (const r of reports) {
    const key = `${r.targetType}-${r.targetId}`;
    groups.set(key, [...(groups.get(key) ?? []), r]);
  }
  return [...groups].map(([key, list]) => ({ key, reports: list }))
    .sort((a, b) => b.reports.length - a.reports.length || b.reports[0].createdAt.localeCompare(a.reports[0].createdAt));
}
