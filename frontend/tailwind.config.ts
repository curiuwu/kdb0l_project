import type { Config } from 'tailwindcss';
export default { content: ['./index.html','./src/**/*.{ts,tsx}'], theme: { extend: { colors: { forest:'#2D6A4F', cream:'#F7F8F3', ink:'#1B2922', orange:'#F4A261' } } }, plugins: [] } satisfies Config;
