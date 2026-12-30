import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Development: the Burl host runs with `--port 5180` (launch profile) and opens this dev server.
// changeOrigin makes the proxied Host header 127.0.0.1:<port>, which the host's DNS-rebinding check requires.
const hostTarget = process.env['BURL_HOST_URL'] ?? 'http://127.0.0.1:5180';

export default defineConfig({
  plugins: [react(), tailwindcss()],
  build: {
    target: 'es2022',
    chunkSizeWarningLimit: 3500,
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            {
              name: 'monaco',
              test: /node_modules[\\/]monaco-editor[\\/]esm[\\/]vs[\\/](?!languages[\\/]definitions[\\/])/,
            },
          ],
        },
      },
    },
  },
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target: hostTarget, changeOrigin: true },
      '/auth': { target: hostTarget, changeOrigin: true },
      '/openapi': { target: hostTarget, changeOrigin: true },
      '/scalar': { target: hostTarget, changeOrigin: true },
    },
  },
  test: {
    environment: 'jsdom',
    pool: 'vmThreads',
    // The token stylesheets are read as text (?raw) by the token parser; other stylesheets stay empty in tests.
    css: { include: [/theme\/(tokens|slate|accents|contrast)\.css/] },
    include: ['src/**/*.test.{ts,tsx}'],
    setupFiles: ['src/test/setup.ts'],
    testTimeout: 20_000,
  },
});
