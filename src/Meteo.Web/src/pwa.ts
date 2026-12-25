import { useEffect, useState } from 'react';

/** Running as the installed app (from the home screen), not in a browser tab. */
export const installed =
  window.matchMedia('(display-mode: standalone)').matches || (navigator as Navigator & { standalone?: boolean }).standalone === true;

/**
 * Registers the service worker (production build only: it stores the app and the viewed forecast for offline use)
 * and asks for persistent storage, so that the system does not delete the stored data when it runs out of space.
 */
export function startPwa() {
  if (!import.meta.env.PROD || !('serviceWorker' in navigator)) return;
  window.addEventListener('load', () => {
    navigator.serviceWorker.register('/sw.js').catch(() => {});
  });
  persisted = navigator.storage?.persist?.().catch(() => false) ?? Promise.resolve(false);
}

let persisted: Promise<boolean> | null = null;

/** False when the installed app did not get persistent storage (its data may be deleted); null = unknown or a browser tab. */
export function usePersistentStorage() {
  const [granted, setGranted] = useState<boolean | null>(null);
  useEffect(() => {
    if (!installed || !persisted) return;
    let alive = true;
    void persisted.then((g) => alive && setGranted(g));
    return () => {
      alive = false;
    };
  }, []);
  return granted;
}

/** The browser reports no network connection (the forecast answer may say so too: ForecastInfo.offline). */
export function useBrowserOnline() {
  const [online, setOnline] = useState(() => navigator.onLine);
  useEffect(() => {
    const update = () => setOnline(navigator.onLine);
    window.addEventListener('online', update);
    window.addEventListener('offline', update);
    return () => {
      window.removeEventListener('online', update);
      window.removeEventListener('offline', update);
    };
  }, []);
  return online;
}
