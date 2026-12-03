import { useCallback, useState } from 'react';

const COOKIE = 'meteo_legend';
const ONE_YEAR = 365 * 24 * 3600;

function read(): boolean | null {
  const raw = document.cookie.split('; ').find((c) => c.startsWith(`${COOKIE}=`))?.slice(COOKIE.length + 1);
  return raw === '1' ? true : raw === '0' ? false : null;
}

/**
 * Whether the map legend is shown (the "i" button on the map); remembered in a cookie for a year. Without a cookie it is
 * open on a wide screen and closed on a phone, where it would cover much of the map.
 */
export function useLegendOpen(wide: boolean) {
  const [stored, setStored] = useState(read);
  const open = stored ?? wide;
  const toggle = useCallback(() => {
    const next = !open;
    document.cookie = `${COOKIE}=${next ? 1 : 0}; max-age=${ONE_YEAR}; path=/; SameSite=Lax`;
    setStored(next);
  }, [open]);
  return { open, toggle };
}
