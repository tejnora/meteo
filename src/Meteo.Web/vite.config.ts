/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';

/**
 * Emits sw.js (the service worker of the installed app) from sw/sw.js with the list of the built files to store at
 * installation and a build id – a new build is a new service worker, which takes over at the next start of the app.
 */
function serviceWorker(): Plugin {
  return {
    name: 'service-worker',
    apply: 'build',
    generateBundle(_options, bundle) {
      const files = Object.keys(bundle).filter((f) => !f.endsWith('.map')).map((f) => `/${f}`);
      const publicFiles = ['/manifest.webmanifest', '/favicon.svg', '/icons/icon-192.png', '/icons/icon-512.png', '/icons/apple-touch-icon.png'];
      const precache = [...files, ...publicFiles].sort();
      const template = readFileSync(new URL('./sw/sw.js', import.meta.url), 'utf8');
      // build id from the names of the built files (their content is in the name), the content of the public files
      // (same names, may change) and the service worker itself: any change is a new version of the installed app
      const hash = createHash('sha256').update(precache.join('\n')).update(template);
      for (const f of publicFiles) hash.update(readFileSync(new URL(`./public${f}`, import.meta.url)));
      const build = hash.digest('hex').slice(0, 12);
      const source = template
        .replace("'__BUILD__'", JSON.stringify(build))
        .replace('__PRECACHE__', JSON.stringify(precache, null, 2));
      this.emitFile({ type: 'asset', fileName: 'sw.js', source });
    },
  };
}

// dev: `npm run dev` (port 5173) proxies /api to Meteo.Api (dotnet run --project src/Meteo.Api, port 5180); no
// service worker in dev
// build: the bundle goes to Meteo.Api/wwwroot, which serves it in production
export default defineConfig({
  plugins: [react(), serviceWorker()],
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
