import { useEffect, useState } from 'react';
import { LinearProgress, Tooltip, Typography } from '@mui/material';
import UpdateIcon from '@mui/icons-material/Update';
import type { ForecastInfo } from '../api/types';
import StatusBox from './StatusBox';
import { useBrowserOnline, usePersistentStorage } from '../pwa';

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
  const online = useBrowserOnline();
  const persistent = usePersistentStorage();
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
  // offline: yellow; data too old: stays red(-orange) as before, with the offline line below
  const offline = !online || !!info.offline;

  return (
    <StatusBox
      sx={{ mt: 1.5 }}
      tone={stale ? 'warning' : offline ? 'offline' : 'normal'}
      icon={<UpdateIcon fontSize="small" sx={{ color: stale ? 'warning.main' : offline ? '#9A7D00' : 'text.secondary' }} />}
      title={created ? `Aktualizováno ${dateTime.format(created)}` : 'Data zatím nejsou'}
      // a running update and the offline state stay visible also when collapsed
      always={
        <>
          {offline && (
            <Typography variant="caption" component="div" sx={{ ml: 3.5, color: '#7A6300', fontWeight: 600 }}>
              offline – data nemusí být aktuální
            </Typography>
          )}
          {persistent === false && (
            <Typography variant="caption" component="div" color="text.secondary" sx={{ ml: 3.5 }}>
              systém nepovolil trvalé úložiště – stažená data se mohou smazat
            </Typography>
          )}
          {u.running && !offline && <LinearProgress variant="determinate" value={u.progress * 100} sx={{ ml: 3.5, mt: 0.5 }} />}
        </>
      }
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
          {u.running && !offline && (
            <Typography variant="caption" color="text.secondary" component="div">
              Probíhá aktualizace…
            </Typography>
          )}
        </>
      ) : null}
    </StatusBox>
  );
}
