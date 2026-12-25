// Service worker of the installed app (PWA). Built by the "service-worker" plugin of vite.config.ts, which fills in
// BUILD (changes with every build) and PRECACHE (the files of the build: scripts, styles, icons).
//
// - The app itself (index.html and the files of the build) is stored at installation, so it also starts offline.
// - Forecast data are stored only when the app asks for them (nothing is downloaded in advance):
//   layers and meteograms carry the forecast version in their URL (v=…) and never change – from the cache;
//   when /api/forecast reports a new version, those of the older versions are deleted.
// - Aerodromes, airspaces, turn points and the base map are revalidated with their ETag (304 = nothing downloaded).
// - Offline, /api/forecast answers with the stored copy and the header X-Meteo-Offline: 1 (the app shows "offline").
// - The administration (/admin, /api/admin) and the values under the cursor (/api/point) are never stored.

const BUILD = '__BUILD__';
const PRECACHE = __PRECACHE__;
const SHELL = `meteo-shell-${BUILD}`;
const DATA = 'meteo-data';

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches.open(SHELL).then((c) => c.addAll(['/', ...PRECACHE])),
    // no skipWaiting: the new version takes over when the app is started next time
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      for (const name of await caches.keys())
        if (name.startsWith('meteo-shell-') && name !== SHELL) await caches.delete(name);
      await self.clients.claim();
    })(),
  );
});

self.addEventListener('fetch', (event) => {
  const req = event.request;
  if (req.method !== 'GET') return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return; // e.g. the AUP of ŘLP
  const path = url.pathname;
  if (path.startsWith('/admin') || path.startsWith('/api/admin') || path === '/api/point') return;

  if (req.mode === 'navigate') event.respondWith(page(req));
  else if (path === '/api/forecast') event.respondWith(forecast(req));
  else if (path.startsWith('/api/layers/') || path.startsWith('/api/meteogram/')) event.respondWith(versioned(req));
  else if (['/api/basemap', '/api/aerodromes', '/api/airspaces', '/api/turnpoints', '/api/mappoints'].includes(path))
    event.respondWith(revalidated(req));
  else if (!path.startsWith('/api/')) event.respondWith(shellFile(req));
});

/** index.html: from the network (a new release shows at once), offline the stored copy. */
async function page(req) {
  try {
    const res = await fetch(req);
    if (res.ok) await (await caches.open(SHELL)).put('/', res.clone());
    return res;
  } catch {
    return (await caches.match('/', { cacheName: SHELL })) ?? Response.error();
  }
}

/** Files of the build: from the cache (their names change with their content), anything else from the network. */
async function shellFile(req) {
  const hit = await caches.match(req, { ignoreSearch: true });
  if (hit) return hit;
  const res = await fetch(req);
  if (res.ok && new URL(req.url).pathname.startsWith('/assets/')) await (await caches.open(SHELL)).put(req, res.clone());
  return res;
}

/** Version of the forecast data: from the network; offline the last stored answer, marked as offline. */
async function forecast(req) {
  const cache = await caches.open(DATA);
  try {
    const res = await fetch(req, { cache: 'no-store' });
    if (res.ok) {
      await cache.put('/api/forecast', res.clone());
      const info = await res.clone().json().catch(() => null);
      if (info && typeof info.version === 'number') await dropOldVersions(cache, info.version);
    }
    return res;
  } catch {
    const hit = await cache.match('/api/forecast');
    if (!hit) return Response.error();
    const headers = new Headers(hit.headers);
    headers.set('X-Meteo-Offline', '1');
    return new Response(hit.body, { status: hit.status, statusText: hit.statusText, headers });
  }
}

/** Layers and meteograms of the other forecast versions are not needed any more. */
async function dropOldVersions(cache, version) {
  for (const key of await cache.keys()) {
    const v = new URL(key.url).searchParams.get('v');
    if (v != null && Number(v) !== version) await cache.delete(key);
  }
}

/**
 * A layer or meteogram of one forecast version never changes: from the cache, otherwise downloaded and stored.
 * Not stored when the server marks it "no-cache": the URL names an older version than the server has, so the answer
 * holds the data of the current version – stored under the old URL it would be wrong.
 */
async function versioned(req) {
  const cache = await caches.open(DATA);
  const hit = await cache.match(req);
  if (hit) return hit;
  const res = await fetch(req);
  if (res.ok && !/no-cache|no-store/.test(res.headers.get('Cache-Control') ?? '')) await cache.put(req, res.clone());
  return res;
}

/** Data with an ETag: the stored copy when the server answers 304 (or cannot be reached), otherwise the new data. */
async function revalidated(req) {
  const cache = await caches.open(DATA);
  const hit = await cache.match(req);
  const headers = new Headers();
  const etag = hit?.headers.get('ETag');
  if (etag) headers.set('If-None-Match', etag);
  try {
    const res = await fetch(req.url, { headers, cache: 'no-store', signal: req.signal });
    if (res.status === 304 && hit) return hit;
    if (res.ok) await cache.put(req, res.clone());
    return res;
  } catch (e) {
    if (hit && !req.signal?.aborted) return hit;
    throw e;
  }
}
