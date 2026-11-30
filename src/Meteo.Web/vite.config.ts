import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// dev: `npm run dev` (port 5173) proxies /api to Meteo.Api (dotnet run --project src/Meteo.Api, port 5180)
// build: the bundle goes to Meteo.Api/wwwroot, which serves it in production
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: { '/api': 'http://localhost:5180' },
  },
  build: {
    outDir: '../Meteo.Api/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 1500,
  },
});
