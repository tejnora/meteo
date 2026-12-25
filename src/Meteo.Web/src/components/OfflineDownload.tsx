import { useEffect, useRef, useState } from 'react';
import { Box, Button, LinearProgress, Typography } from '@mui/material';
import CloudDownloadIcon from '@mui/icons-material/CloudDownloadOutlined';
import CheckCircleIcon from '@mui/icons-material/CheckCircleOutlineOutlined';
import type { FeatureCollection } from 'geojson';
import type { DayInfo, ForecastInfo } from '../api/types';
import { layerUrl, meteogramUrl } from '../api/client';

/** Downloads running at a time: enough to be quick, few enough not to keep the server busy for others. */
const PARALLEL = 3;
const STORE_KEY = 'meteo_offline_days';

/** Days (date → forecast version) downloaded completely in this app. */
function readDone(): Record<string, number> {
  try {
    return JSON.parse(localStorage.getItem(STORE_KEY) ?? '{}') as Record<string, number>;
  } catch {
    return {};
  }
}

/** Every layer (every hour) and the meteograms of all aerodromes for one day. */
function dayUrls(info: ForecastInfo, day: DayInfo, aerodromes: FeatureCollection | null) {
  const urls: string[] = [];
  for (const layer of info.layers) {
    const hours = layer.daily ? [12] : day.hours;
    for (const hour of hours) urls.push(layerUrl({ version: info.version, layer, day: day.date, hour }));
  }
  for (const f of aerodromes?.features ?? []) {
    const icao = (f.properties as { icao?: string } | null)?.icao;
    if (icao) urls.push(meteogramUrl(icao, day.date, info.version));
  }
  return urls;
}

const mb = (bytes: number) => `${(bytes / 1_048_576).toFixed(bytes < 10 * 1_048_576 ? 1 : 0)} MB`;
const dayLabel = (d: DayInfo) => d.label;

/**
 * Installed app: stores the whole selected day (all layers and hours, meteograms) for offline use. The service worker
 * keeps what was downloaded – also over a new forecast version, until the same layer of the new version replaces it.
 */
export default function OfflineDownload({ info, day, aerodromes, offline }: {
  info: ForecastInfo;
  day: DayInfo | null;
  aerodromes: FeatureCollection | null;
  offline: boolean;
}) {
  const [done, setDone] = useState(readDone);
  const [run, setRun] = useState<{ date: string; done: number; total: number; bytes: number; failed: number } | null>(null);
  const abort = useRef<AbortController | null>(null);
  useEffect(() => () => abort.current?.abort(), []);

  if (!day) return null;
  const downloaded = done[day.date];
  const current = downloaded === info.version;
  const running = run != null && run.date === day.date ? run : null;

  const start = async () => {
    const urls = dayUrls(info, day, aerodromes);
    const ctrl = new AbortController();
    abort.current = ctrl;
    const state = { date: day.date, done: 0, total: urls.length, bytes: 0, failed: 0 };
    setRun({ ...state });
    let next = 0;
    const worker = async () => {
      while (next < urls.length && !ctrl.signal.aborted) {
        const url = urls[next++];
        try {
          // through the service worker: stored there (already stored ones come straight from its cache)
          const r = await fetch(url, { signal: ctrl.signal });
          if (r.ok || r.status === 404) state.bytes += (await r.arrayBuffer()).byteLength; // 404 = nothing for that day
          else state.failed++;
        } catch {
          if (ctrl.signal.aborted) return;
          state.failed++;
        }
        state.done++;
        setRun({ ...state });
      }
    };
    await Promise.all(Array.from({ length: PARALLEL }, worker));
    if (!ctrl.signal.aborted && state.failed === 0) {
      const all = { ...readDone(), [day.date]: info.version };
      // only days still in the forecast
      for (const d of Object.keys(all)) if (!info.days.some((x) => x.date === d)) delete all[d];
      localStorage.setItem(STORE_KEY, JSON.stringify(all));
      setDone(all);
      setRun(null);
    } else if (ctrl.signal.aborted) setRun(null);
    else setRun({ ...state });
  };

  return (
    <Box sx={{ mt: 2 }}>
      {running ? (
        <>
          <Typography variant="caption" component="div" color="text.secondary">
            Stahuji {dayLabel(day)}: {running.done} / {running.total} · {mb(running.bytes)}
            {running.failed > 0 && ` · ${running.failed} se nepodařilo`}
          </Typography>
          <LinearProgress variant="determinate" value={(running.done / Math.max(1, running.total)) * 100} sx={{ my: 0.5 }} />
          {running.done < running.total ? (
            <Button size="small" onClick={() => abort.current?.abort()}>Zastavit</Button>
          ) : (
            <Button size="small" disabled={offline} onClick={() => void start()}>Zkusit znovu</Button>
          )}
        </>
      ) : (
        <>
          <Button
            variant="outlined" size="small" startIcon={current ? <CheckCircleIcon /> : <CloudDownloadIcon />}
            disabled={offline} onClick={() => void start()}
          >
            {current ? `${dayLabel(day)} je stažený – stáhnout znovu` : `Stáhnout ${dayLabel(day)} pro offline`}
          </Button>
          <Typography variant="caption" component="div" color="text.secondary" sx={{ mt: 0.5 }}>
            {current
              ? 'Všechny vrstvy a hodiny dne jsou v telefonu.'
              : downloaded != null
                ? 'Staženo ze starší předpovědi – offline se ukáže ta.'
                : 'Všechny vrstvy a hodiny dne, řádově 20–30 MB – raději přes Wi-Fi.'}
          </Typography>
        </>
      )}
    </Box>
  );
}
