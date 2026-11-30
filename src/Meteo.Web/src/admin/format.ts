// Times are shown in the forecast's time zone (Europe/Prague), whatever the browser's zone is.
const dateTime = new Intl.DateTimeFormat('cs-CZ', {
  timeZone: 'Europe/Prague', day: 'numeric', month: 'numeric', year: 'numeric', hour: '2-digit', minute: '2-digit',
});

export const formatDateTime = (iso: string | null | undefined) => (iso ? dateTime.format(new Date(iso)) : '–');

export function formatDuration(seconds: number) {
  if (!Number.isFinite(seconds) || seconds < 0) return '–';
  const s = Math.round(seconds);
  if (s < 60) return `${s} s`;
  const m = Math.floor(s / 60);
  if (m < 60) return `${m} min ${s % 60} s`;
  return `${Math.floor(m / 60)} h ${m % 60} min`;
}

/** "za 2 h 10 min" / "před 5 min" relative to now. */
export function formatRelative(iso: string | null | undefined) {
  if (!iso) return '';
  const diff = (new Date(iso).getTime() - Date.now()) / 1000;
  const d = formatDuration(Math.abs(diff)).replace(/ \d+ s$/, '');
  return diff >= 0 ? `za ${d}` : `před ${d}`;
}
