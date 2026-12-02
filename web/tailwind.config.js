/** @type {import('tailwindcss').Config} */
// Brand colours live in src/index.css (--brand-*) so DDD branding can be changed in one place.
export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  darkMode: 'class',
  theme: {
    extend: {
      colors: {
        brand: {
          50: 'rgb(var(--brand-50) / <alpha-value>)',
          100: 'rgb(var(--brand-100) / <alpha-value>)',
          500: 'rgb(var(--brand-500) / <alpha-value>)',
          600: 'rgb(var(--brand-600) / <alpha-value>)',
          700: 'rgb(var(--brand-700) / <alpha-value>)',
        },
        accent: 'rgb(var(--accent) / <alpha-value>)',
        steel: { DEFAULT: 'rgb(var(--steel) / <alpha-value>)', 2: 'rgb(var(--steel-2) / <alpha-value>)' },
        ddd: { slate: 'rgb(var(--slate-ddd) / <alpha-value>)', slate2: 'rgb(var(--slate-ddd-2) / <alpha-value>)', footer: 'rgb(var(--footer) / <alpha-value>)' },
      },
      fontFamily: { sans: ['Inter', '"Segoe UI"', 'ui-sans-serif', 'system-ui', 'Roboto', 'Arial', 'sans-serif'] },
    },
  },
  plugins: [],
}
