import { configDefaults } from 'vitest/config';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// The server serves the built page from its own address, so the session cookie needs no exceptions.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  build: {
    outDir: '../src/IncidentRoom.Web/wwwroot',
    emptyOutDir: true,
    // Inlined files become data: addresses, which the content security policy would block.
    assetsInlineLimit: 0,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
    exclude: [...configDefaults.exclude, 'e2e/**'],
  },
});
