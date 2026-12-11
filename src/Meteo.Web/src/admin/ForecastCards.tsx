import { useEffect, useState } from 'react';
import {
  Alert, Box, Button, Card, CardContent, CardHeader, Chip, LinearProgress, Stack, Table, TableBody, TableCell,
  TableContainer, TableHead, TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import RefreshIcon from '@mui/icons-material/Refresh';
import AddIcon from '@mui/icons-material/Add';
import UploadFileIcon from '@mui/icons-material/UploadFile';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import {
  useDeleteAirspaces, useDeleteTurnpoints, useSaveAirspaceHeight, useUploadAirspaces, useUploadTurnpoints,
  useImportAerodromes, useSaveSchedule, useStartUpdate, type AdminStatus, type TurnpointSet, type UpdateRecord } from './adminApi';
import { formatDateTime, formatDuration, formatRelative } from './format';

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <Box sx={{ minWidth: 0 }}>
      <Typography variant="caption" color="text.secondary" component="div">
        {label}
      </Typography>
      <Typography variant="body1" component="div">
        {children}
      </Typography>
    </Box>
  );
}

function Result({ r }: { r: UpdateRecord }) {
  return r.ok ? (
    <Chip size="small" color="success" variant="outlined" label="OK" />
  ) : (
    <Tooltip title={r.error ?? ''}>
      <Chip size="small" color="error" variant="outlined" label={r.error === 'zrušeno' ? 'zrušeno' : 'chyba'} />
    </Tooltip>
  );
}

/** Last update, running update with progress, next scheduled run and the manual update button. */
export function ForecastCard({ status }: { status: AdminStatus }) {
  const start = useStartUpdate();
  const u = status.update;
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!u.running) return;
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [u.running]);
  const last = status.lastUpdate;

  return (
    <Card>
      <CardHeader
        title="Aktualizace předpovědi"
        action={
          <Button variant="contained" startIcon={<RefreshIcon />} disabled={u.running || start.isPending} onClick={() => start.mutate()}>
            Aktualizovat nyní
          </Button>
        }
      />
      <CardContent sx={{ pt: 0 }}>
        {u.running && (
          <Alert severity="info" icon={false} sx={{ mb: 2 }}>
            <Typography variant="body2" sx={{ fontWeight: 600 }}>
              Probíhá aktualizace ({u.trigger}) · běží {u.startedUtc ? formatDuration((now - new Date(u.startedUtc).getTime()) / 1000) : ''}
            </Typography>
            <LinearProgress variant="determinate" value={u.progress * 100} sx={{ my: 1 }} />
            <Typography variant="body2">{u.message}</Typography>
          </Alert>
        )}
        {start.error && <Alert severity="error" sx={{ mb: 2 }}>{start.error.message}</Alert>}
        {!u.running && last && !last.ok && (
          <Alert severity="warning" sx={{ mb: 2 }}>
            Poslední aktualizace ({formatDateTime(last.startUtc)}) selhala: {last.error}
          </Alert>
        )}
        <Box sx={{ display: 'grid', gap: 2, gridTemplateColumns: { xs: '1fr', sm: '1fr 1fr', lg: 'repeat(4, 1fr)' } }}>
          <Field label="Aktuální předpověď vytvořena">
            {formatDateTime(status.forecastCreatedUtc)}
            <Typography variant="caption" color="text.secondary" component="div">
              {status.modelRuns ?? 'žádná data'}
            </Typography>
          </Field>
          <Field label="Poslední aktualizace">
            {last ? (
              <>
                {formatDateTime(last.startUtc)} <Result r={last} />
                <Typography variant="caption" color="text.secondary" component="div">
                  trvala {formatDuration(last.durationSeconds)} · {last.trigger}
                </Typography>
              </>
            ) : (
              '–'
            )}
          </Field>
          <Field label="Poslední úspěšná">
            {status.lastSuccessfulUpdate ? (
              <>
                {formatDateTime(status.lastSuccessfulUpdate.startUtc)}
                <Typography variant="caption" color="text.secondary" component="div">
                  trvala {formatDuration(status.lastSuccessfulUpdate.durationSeconds)}
                </Typography>
              </>
            ) : (
              '–'
            )}
          </Field>
          <Field label="Další plánovaná">
            {!status.autoUpdateEnabled ? (
              <Typography variant="body2" color="warning.main">
                automatické aktualizace jsou vypnuté v konfiguraci (Forecast:AutoUpdate)
              </Typography>
            ) : status.nextUpdateUtc ? (
              <>
                {formatDateTime(status.nextUpdateUtc)}
                <Typography variant="caption" color="text.secondary" component="div">
                  {formatRelative(status.nextUpdateUtc)}
                </Typography>
              </>
            ) : (
              'žádná (plán je prázdný)'
            )}
          </Field>
        </Box>
      </CardContent>
    </Card>
  );
}

/** Daily update times (local time) – edited locally, saved with one button. */
export function ScheduleCard({ status }: { status: AdminStatus }) {
  const save = useSaveSchedule();
  const [times, setTimes] = useState<string[]>(status.schedule);
  const [newTime, setNewTime] = useState('06:00');
  const serverKey = status.schedule.join(',');
  useEffect(() => setTimes(status.schedule), [serverKey]); // eslint-disable-line react-hooks/exhaustive-deps
  const dirty = times.join(',') !== serverKey;

  const add = () => {
    if (/^\d{2}:\d{2}$/.test(newTime) && !times.includes(newTime)) setTimes([...times, newTime].sort());
  };

  return (
    <Card>
      <CardHeader
        title="Plán aktualizací"
        subheader={`Každý den v těchto časech (místní čas, ${status.timeZone}). ICON-D2 počítá každé 3 h, data jsou kompletní asi 1,5 h po běhu.`}
      />
      <CardContent sx={{ pt: 0 }}>
        <Stack direction="row" useFlexGap sx={{ flexWrap: 'wrap', gap: 1, mb: 2, minHeight: 32 }}>
          {times.length === 0 && (
            <Typography variant="body2" color="text.secondary">
              Žádné časy – předpověď se bude aktualizovat jen ručně.
            </Typography>
          )}
          {times.map((t) => (
            <Chip key={t} label={t} onDelete={() => setTimes(times.filter((x) => x !== t))} sx={{ fontVariantNumeric: 'tabular-nums' }} />
          ))}
        </Stack>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap', rowGap: 1 }}>
          <TextField
            type="time" size="small" label="Nový čas" value={newTime} onChange={(e) => setNewTime(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && add()} slotProps={{ inputLabel: { shrink: true }, htmlInput: { step: 300 } }}
          />
          <Button startIcon={<AddIcon />} onClick={add} disabled={times.includes(newTime)}>
            Přidat
          </Button>
          <Box sx={{ flex: 1 }} />
          <Button disabled={!dirty || save.isPending} onClick={() => setTimes(status.schedule)}>
            Vrátit
          </Button>
          <Button variant="contained" disabled={!dirty || save.isPending} onClick={() => save.mutate(times)}>
            Uložit plán
          </Button>
        </Stack>
        {save.error && <Alert severity="error" sx={{ mt: 2 }}>{save.error.message}</Alert>}
      </CardContent>
    </Card>
  );
}

export function HistoryCard({ status }: { status: AdminStatus }) {
  return (
    <Card>
      <CardHeader title="Historie aktualizací" subheader="Posledních 30 běhů" />
      <TableContainer>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Začátek</TableCell>
              <TableCell>Trvání</TableCell>
              <TableCell>Výsledek</TableCell>
              <TableCell>Spuštěno</TableCell>
              <TableCell sx={{ display: { xs: 'none', md: 'table-cell' } }}>Běhy modelů / chyba</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {status.history.length === 0 && (
              <TableRow>
                <TableCell colSpan={5} sx={{ color: 'text.secondary' }}>
                  Zatím žádná aktualizace.
                </TableCell>
              </TableRow>
            )}
            {status.history.map((r) => (
              <TableRow key={r.startUtc}>
                <TableCell sx={{ whiteSpace: 'nowrap' }}>{formatDateTime(r.startUtc)}</TableCell>
                <TableCell sx={{ whiteSpace: 'nowrap' }}>{formatDuration(r.durationSeconds)}</TableCell>
                <TableCell>
                  <Result r={r} />
                </TableCell>
                <TableCell>{r.trigger}</TableCell>
                <TableCell sx={{ display: { xs: 'none', md: 'table-cell' }, color: r.ok ? 'text.secondary' : 'error.main' }}>
                  {r.ok ? r.models : r.error}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>
    </Card>
  );
}

/** Aerodromes of the AIP: how many, which AIRAC issue, when imported; manual re-import. */
export function AerodromesCard({ status }: { status: AdminStatus }) {
  const run = useImportAerodromes();
  const a = status.aerodromes;
  return (
    <Card>
      <CardHeader
        title="Letiště z AIP"
        subheader="Index AD 1.3 a stránky letišť z Letecké informační příručky VFR (ŘLP ČR). Načítá se samo každý cyklus AIRAC (28 dní)."
        action={
          <Button variant="outlined" startIcon={<RefreshIcon />} disabled={a.running || run.isPending} onClick={() => run.mutate()}>
            Načíst z AIP
          </Button>
        }
      />
      <CardContent sx={{ pt: 0 }}>
        {a.running && <LinearProgress sx={{ mb: 2 }} />}
        {(run.error || a.lastError) && <Alert severity="error" sx={{ mb: 2 }}>{run.error?.message ?? `Poslední import selhal: ${a.lastError}`}</Alert>}
        <Box sx={{ display: 'grid', gap: 2, gridTemplateColumns: { xs: '1fr', sm: 'repeat(3, 1fr)' } }}>
          <Field label="Letišť">{a.count}</Field>
          <Field label="Platnost AIP (WEF)">{a.wef || '–'}</Field>
          <Field label="Načteno">{a.running ? `právě probíhá (${a.trigger})` : formatDateTime(a.importedUtc)}</Field>
        </Box>
      </CardContent>
    </Card>
  );
}

const FEET = 0.3048;

/** Airspaces from an OpenAir text file: upload, height limit (higher airspaces are not drawn), overview. */
export function AirspacesCard({ status }: { status: AdminStatus }) {
  const upload = useUploadAirspaces();
  const save = useSaveAirspaceHeight();
  const del = useDeleteAirspaces();
  const a = status.airspaces;
  const [height, setHeight] = useState(a.maxHeightM != null ? String(Math.round(a.maxHeightM)) : '');
  useEffect(() => setHeight(a.maxHeightM != null ? String(Math.round(a.maxHeightM)) : ''), [a.maxHeightM]);
  const value = height.trim() === '' ? null : Number(height.replace(',', '.'));
  const valid = value === null || (Number.isFinite(value) && value > 0 && value <= 20000);
  const changed = (value ?? null) !== (a.maxHeightM != null ? Math.round(a.maxHeightM) : null);
  const error = upload.error ?? save.error ?? del.error;

  return (
    <Card>
      <CardHeader
        title="Vzdušné prostory"
        subheader="Textový soubor ve formátu OpenAir (např. CZ_low z airspace.aeroklub.cz). Na mapě se kreslí obrysy prostorů, jejichž spodní hranice je pod nastavenou výškou."
        action={
          <Button component="label" variant="outlined" startIcon={<UploadFileIcon />} disabled={upload.isPending}>
            Nahrát soubor
            <input
              hidden
              type="file"
              accept=".txt,.air,.openair,text/plain"
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) upload.mutate(f);
                e.target.value = ''; // the same file again → a new upload
              }}
            />
          </Button>
        }
      />
      <CardContent sx={{ pt: 0 }}>
        {upload.isPending && <LinearProgress sx={{ mb: 2 }} />}
        {error && <Alert severity="error" sx={{ mb: 2 }}>{error.message}</Alert>}
        <Box sx={{ display: 'grid', gap: 2, gridTemplateColumns: { xs: '1fr', sm: 'repeat(3, 1fr)' }, mb: 2 }}>
          <Field label="Soubor">{a.fileName ?? 'žádný'}{a.effective && ` (platnost ${a.effective})`}</Field>
          <Field label="Prostorů">{a.fileName ? `${a.shown} na mapě z ${a.count}` : '–'}</Field>
          <Field label="Nahráno">{a.uploadedUtc ? `${formatDateTime(a.uploadedUtc)} (${a.uploadedBy})` : '–'}</Field>
        </Box>
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ alignItems: { sm: 'flex-start' } }}>
          <TextField
            size="small"
            label="Maximální výška (m n. m.)"
            value={height}
            onChange={(e) => setHeight(e.target.value)}
            error={!valid}
            helperText={
              !valid ? 'Zadejte 1–20 000 m, nebo nechte prázdné.'
                : value != null ? `≈ ${Math.round(value / FEET).toLocaleString('cs-CZ')} ft · prostory se spodní hranicí od této výšky se nekreslí`
                : 'Prázdné = kreslit všechny prostory.'
            }
            sx={{ maxWidth: 360 }}
            slotProps={{ htmlInput: { inputMode: 'decimal' } }}
          />
          <Button variant="contained" disabled={!valid || !changed || save.isPending} onClick={() => save.mutate(value)}>
            Uložit
          </Button>
          <Box sx={{ flex: 1 }} />
          {a.fileName && (
            <Button color="error" startIcon={<DeleteOutlineIcon />} disabled={del.isPending} onClick={() => del.mutate()}>
              Odstranit soubor
            </Button>
          )}
        </Stack>
        {a.warnings.length > 0 && (
          <Alert severity="warning" sx={{ mt: 2 }}>
            Některé řádky se nepodařilo přečíst:
            <Box component="ul" sx={{ m: 0, pl: 2 }}>
              {a.warnings.map((w) => <li key={w}>{w}</li>)}
            </Box>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}

const TURNPOINT_CARDS = {
  turnpoints: { title: 'Otočné body pro svah', subheader: 'Soubor SeeYou .cup; body se kreslí na mapě svahu.' },
  mappoints: {
    title: 'Otočné body na mapě',
    subheader: 'Soubor SeeYou .cup; body se kreslí na všech vrstvách od přiblížení na kraj, při oddálení se zředí, názvy až při větším přiblížení.',
  },
};

/** Turn points from a SeeYou .cup file (ridge forecast or general map points): just the file (choose, remove). */
export function TurnpointsCard({ status, set = 'turnpoints' }: { status: AdminStatus; set?: TurnpointSet }) {
  const upload = useUploadTurnpoints(set);
  const del = useDeleteTurnpoints(set);
  const t = set === 'mappoints' ? status.mapPoints : status.turnpoints;
  const error = upload.error ?? del.error;

  return (
    <Card>
      <CardHeader
        title={TURNPOINT_CARDS[set].title}
        subheader={TURNPOINT_CARDS[set].subheader}
        action={
          <Button component="label" variant="outlined" startIcon={<UploadFileIcon />} disabled={upload.isPending}>
            Zvolit soubor
            <input
              hidden
              type="file"
              accept=".cup"
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) upload.mutate(f);
                e.target.value = ''; // the same file again → a new upload
              }}
            />
          </Button>
        }
      />
      <CardContent sx={{ pt: 0 }}>
        {upload.isPending && <LinearProgress sx={{ mb: 2 }} />}
        {error && <Alert severity="error" sx={{ mb: 2 }}>{error.message}</Alert>}
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
          <Typography variant="body1" sx={{ flex: 1 }}>
            {t.fileName ? `${t.fileName} – ${t.points.length} bodů` : 'Žádný soubor'}
          </Typography>
          {t.fileName && (
            <Button color="error" startIcon={<DeleteOutlineIcon />} disabled={del.isPending} onClick={() => del.mutate()}>
              Odstranit
            </Button>
          )}
        </Stack>
        {t.warnings.length > 0 && (
          <Alert severity="warning" sx={{ mt: 2 }}>
            Některé řádky se nepodařilo přečíst:
            <Box component="ul" sx={{ m: 0, pl: 2 }}>
              {t.warnings.map((w) => <li key={w}>{w}</li>)}
            </Box>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
