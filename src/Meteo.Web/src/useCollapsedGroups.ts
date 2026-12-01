import { useCallback, useState } from 'react';

const COOKIE = 'meteo_groups';
const ONE_YEAR = 365 * 24 * 3600;

function read(): Set<string> {
  try {
    const raw = document.cookie.split('; ').find((c) => c.startsWith(`${COOKIE}=`))?.slice(COOKIE.length + 1);
    const list = raw ? (JSON.parse(decodeURIComponent(raw)) as unknown) : [];
    return new Set(Array.isArray(list) ? list.filter((x): x is string => typeof x === 'string') : []);
  } catch {
    return new Set(); // damaged cookie – start with everything expanded
  }
}

function write(collapsed: Set<string>) {
  document.cookie = `${COOKIE}=${encodeURIComponent(JSON.stringify([...collapsed]))}; max-age=${ONE_YEAR}; path=/; SameSite=Lax`;
}

/** Layer groups the user collapsed in the panel; remembered in a cookie for a year. */
export function useCollapsedGroups() {
  const [collapsed, setCollapsed] = useState(read);
  const toggle = useCallback((group: string) => {
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (!next.delete(group)) next.add(group);
      write(next);
      return next;
    });
  }, []);
  return { collapsed, toggle };
}
