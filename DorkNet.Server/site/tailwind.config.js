/** @type {import('tailwindcss').Config} */

// The same palette and names as the admin panel (admin-ui/tailwind.config.js).
// Every colour is an RGB-channel CSS variable (see src/index.css), so one
// class name works in both themes. The `ink` scale is ordered by contrast,
// not lightness: ink-950 is a panel's background and ink-50 the strongest
// text in either theme. `page` is what the panels sit on.
const v = (name) => `rgb(var(--${name}) / <alpha-value>)`;
const scale = (prefix, steps) => Object.fromEntries(steps.map((s) => [s, v(`${prefix}-${s}`)]));

export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  darkMode: ['selector', '[data-theme="dark"]'],
  theme: {
    extend: {
      colors: {
        ink: scale('ink', [50, 100, 200, 300, 400, 500, 600, 700, 800, 850, 900, 950]),
        brand: { DEFAULT: v('brand-500'), ...scale('brand', [200, 300, 400, 500]) },
        success: v('success'),
        warn: v('warn'),
        danger: v('danger'),
        page: v('page'),
        tint: { DEFAULT: v('tint'), text: v('tint-text') },
        // The dark menu: same in both themes, apart from its shade.
        side: { DEFAULT: v('side'), on: v('side-on'), text: '#e4e0f5', mute: '#a9a2cb' },
      },
      fontFamily: {
        sans: ['"Public Sans"', 'ui-sans-serif', 'system-ui', '-apple-system', 'Arial', 'Roboto', 'sans-serif'],
        mono: ['"IBM Plex Mono"', 'SFMono-Regular', 'Menlo', 'monospace'],
      },
      boxShadow: {
        // Only for things that float above the page (menus, the drawer).
        float: '0 8px 30px rgb(0 0 0 / 0.18)',
      },
    },
  },
  plugins: [],
};
