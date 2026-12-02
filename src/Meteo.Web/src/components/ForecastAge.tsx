import { useEffect, useState } from 'react';
import { LinearProgress, Tooltip, Typography } from '@mui/material';
import UpdateIcon from '@mui/icons-material/Update';
import type { ForecastInfo } from '../api/types';
import StatusBox from './StatusBox';

/** Forecasts older than this are marked as stale (ICON-D2 runs every 3 h). */
const STALE_HOURS = 6;

const dateTime = new Intl.DateTimeFormat('cs-CZ', {
  timeZone: 'Europe/Prague', weekday: 'short', day: 'numeric', month: 'numeric', hour: 'numeric', minute: '2-digit',
});

function age(ms: number) {
  const min = Math.max(0, Math.round(ms / 60_000));
  if (min < 1) return 'právě teď';
  if (min < 60) return `před ${min} min`;
  const h = Math.floor(min / 60);
  if (h < 48) return `před ${h} h${min % 60 && h < 6 ? ` ${min % 60} min` : ''}`;
  return `před ${Math.floor(h / 24)} dny`;
}

const runLabel = (m: { model: string; runUtc: string }) => {
  const d = new Date(m.runUtc);
  return `${m.model} ${d.getUTCDate()}. ${d.getUTCMonth() + 1}. ${String(d.getUTCHours()).padStart(2, '0')} UTC`;
};

/** When the shown data were last updated, how old they are and which model runs they come from. */
export default function ForecastAge({ info }: { info: ForecastInfo | null | undefined }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 60_000);
    return () => window.clearInterval(t);
  }, []);

  if (!info) return null;
  const u = info.update;
  const created = info.createdUtc ? new Date(info.createdUtc) : null;
  const ageMs = created ? now - created.getTime() : Infinity;
  const stale = ageMs > STALE_HOURS * 3_600_000;

  return (
    <StatusBox
      sx={{ mt: 1.5 }}
      tone={stale ? 'warning' : 'normal'}
      icon={<UpdateIcon fontSize="small" sx={{ color: stale ? 'warning.main' : 'text.secondary' }} />}
      title={created ? `Aktualizováno ${dateTime.format(created)}` : 'Data zatím nejsou'}
      // a running update stays visible also when collapsed
      always={u.running && <LinearProgress variant="determinate" value={u.progress * 100} sx={{ ml: 3.5, mt: 0.5 }} />}
    >
      {created || u.running ? (
        <>
          {created && (
            <Tooltip title={info.models.map(runLabel).join(' · ')} placement="right">
              <Typography variant="caption" component="div" sx={{ color: stale ? 'warning.dark' : 'text.secondary' }}>
                {age(ageMs)}
                {stale && ' – data jsou starší'}
                {' · '}
                {info.models.map((m) => m.model).join(', ')}
              </Typography>
            </Tooltip>
          )}
          {u.running && (
            <Typography variant="caption" color="text.secondary" component="div">
              Probíhá aktualizace…
            </Typography>
          )}
        </>
      ) : null}
    </StatusBox>
  );
}
