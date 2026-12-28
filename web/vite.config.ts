import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The build goes straight into the API's wwwroot, so one process serves the app and the API
// from one origin: no CORS, and the strict same-origin Content-Security-Policy holds.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../src/SupportDesk.Api/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: { '/v1': 'http://localhost:5080' },
  },
});
