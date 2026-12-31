// The Rec Room client build this server branch speaks. Each DorkNet branch
// targets exactly one, so it is fixed per branch (as in admin-ui/src/lib/build.ts).
export const CLIENT_BUILD = '2023.03.21';

// "2023.03.21" as "March 2023": how players know it.
const [year, month] = CLIENT_BUILD.split('.').map(Number);
export const GAME_NAME = new Date(year, month - 1).toLocaleDateString('en', { month: 'long', year: 'numeric' });
