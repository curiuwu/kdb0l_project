import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
export default defineConfig({
  plugins: [react()],
  server: { proxy: { '/api': process.env.VITE_API_PROXY_TARGET || 'http://localhost:5080' } },
  test: { environment: 'jsdom', setupFiles: './tests/setup.ts', globals: true, exclude: ['tests/e2e/**', 'node_modules/**', 'dist/**'] },
});
