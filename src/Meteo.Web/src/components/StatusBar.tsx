import { Box, LinearProgress, Typography } from '@mui/material';
import type { ForecastInfo } from '../api/types';

const time = new Intl.DateTimeFormat('cs-CZ', { day: 'numeric', month: 'numeric', hour: '2-digit', minute: '2-digit' });
const run = (iso: string) => {
  const d = new Date(iso);
  return `${d.getUTCDate()}. ${d.getUTCMonth() + 1}. ${String(d.getUTCHours()).padStart(2, '0')} UTC`;
};

/** Forecast source and the progress of a running server update. */
export default function StatusBar({ info, error }: { info: ForecastInfo | null | undefined; error: string | null }) {
  const u = info?.update;
  let text: string;
  if (error) text = `Chyba: ${error}`;
  else if (!info) text = 'Načítám…';
  else if (u?.running) text = `Aktualizace předpovědi: ${u.message}`;
  else if (!info.createdUtc) text = 'Předpověď zatím není k dispozici – server ji právě stahuje.';
  else
    text = `Předpověď z ${time.format(new Date(info.createdUtc))} · ${info.models.map((m) => `${m.model} ${run(m.runUtc)}`).join(', ')}` +
      (u?.lastError ? ` · poslední aktualizace selhala: ${u.lastError}` : '');

  return (
    <Box
      sx={{
        display: 'flex', alignItems: 'center', gap: 2, px: 1.5, height: 28, flex: 'none',
        borderTop: 1, borderColor: 'divider', bgcolor: 'grey.100',
      }}
    >
      <Typography variant="caption" color={error ? 'error' : 'text.secondary'} noWrap sx={{ flex: 1 }}>
        {text}
      </Typography>
      {u?.running && <LinearProgress variant="determinate" value={u.progress * 100} sx={{ width: 200 }} />}
    </Box>
  );
}
