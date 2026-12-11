import { Fragment, useEffect, useRef, type ReactNode } from 'react';
import {
  Box, Button, Chip, Collapse, FormControlLabel, IconButton, List, ListItemButton, ListItemText, Slider, Stack,
  Switch, Tooltip, Typography,
} from '@mui/material';
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import DownloadIcon from '@mui/icons-material/Download';
import type { ForecastInfo } from '../api/types';
import { groupLayers, isSliceGroup, sliceHeight, sliceRepresentative, type Selection } from '../useSelection';
import type { useLayerTree } from '../useLayerTree';
import ForecastAge from './ForecastAge';
import AirspaceStatus from './AirspaceStatus';
import type { UseQueryResult } from '@tanstack/react-query';
import type { AupDay, AupNotice } from '../api/aup';

export interface DisplayOptions {
  showRelief: boolean;
  showBorders: boolean;
  showArrows: boolean;
  showAerodromes: boolean;
  showAirspaces: boolean;
  showTurnpoints: boolean;
  showMapPoints: boolean;
}

interface Props {
  info: ForecastInfo | null | undefined;
  selection: Selection;
  display: DisplayOptions;
  onDisplayChange: (d: DisplayOptions) => void;
  onExport: (() => void) | null;
  /** Collapsed layer groups and the keyboard/mouse handling of the layer tree. */
  collapsed: ReadonlySet<string>;
  tree: ReturnType<typeof useLayerTree>;
  /** Note under the airspace switch (AUP not published / not loaded). */
  airspaceNote?: string | null;
  /** Airspace use plan of ŘLP; its state is shown below the forecast update (null = no airspaces uploaded). */
  airspaceUse?: UseQueryResult<AupDay[]> | null;
  /** Temporary areas and warnings from NOTAMs (section F of the AUP) valid at the selected hour. */
  notices?: AupNotice[];
  /** Turn points exist (entered in the administration): their switch is shown. */
  hasTurnpoints?: boolean;
  /** General turn points of the map are uploaded (switch shown). */
  hasMapPoints?: boolean;
  /** The planned route (a collapsible box under the state boxes). */
  routePanel?: ReactNode;
}

const localTime = new Intl.DateTimeFormat('cs-CZ', { timeZone: 'Europe/Prague', hour: '2-digit', minute: '2-digit' });

const ACTIVITIES: Record<string, string> = {
  PJE: 'výsadky', OAT: 'vojenské lety', FRNG: 'střelby', WRNG: 'výstraha', GLD: 'plachtaři', UAS: 'drony',
};

/** "A1899 · NADLESI · vojenské lety (OAT) · GND – F075 · 17:00–00:00" */
function describeNotice(n: AupNotice) {
  const activity = ACTIVITIES[n.activity.toUpperCase()];
  return [
    n.notam, n.place, activity ? `${activity} (${n.activity})` : n.activity,
    `${n.lower} – ${n.upper}`, `${localTime.format(n.fromUtc)}–${localTime.format(n.toUtc)}`,
  ].filter(Boolean).join(' · ');
}

function Section({ title }: { title: string }) {
  return (
    <Typography variant="overline" component="div" sx={{ mt: 2, mb: 0.5, color: 'text.secondary', fontWeight: 600, lineHeight: 2 }}>
      {title}
    </Typography>
  );
}

/** Same wording as the WPF viewer (HourInfo). */
function hourInfo(hours: number[]) {
  if (hours.length === 0) return 'Pro tento den nejsou data.';
  if (hours.length === 1) return `V datech je jen ${String(hours[0]).padStart(2, '0')}:00.`;
  const gaps = hours.slice(1).some((h, i) => h - hours[i] > 1);
  return gaps
    ? `${hours.length} termíny po 3 h: ${hours.map((h) => `${h}:00`).join(', ')} (ICON-EU, dál než 3 dny)`
    : `${hours.length} hodin: ${String(hours[0]).padStart(2, '0')}:00–${String(hours[hours.length - 1]).padStart(2, '0')}:00`;
}

export default function SidePanel({ info, selection, display, onDisplayChange, onExport, collapsed, tree, airspaceNote, airspaceUse, notices, hasTurnpoints, hasMapPoints, routePanel }: Props) {
  const { day, hour, hourIndex, layer } = selection;
  const hours = day?.hours ?? [];
  const daily = layer?.daily ?? false;

  // keep the tree cursor (selected layer or highlighted group header) visible when moved with ↑/↓
  const cursorRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    // braces: newer browsers return a Promise from scrollIntoView, which React would take for a cleanup function
    cursorRef.current?.scrollIntoView({ block: 'nearest' });
  }, [layer?.id, tree.cursorGroup]);

  return (
    <Box sx={{ px: 2, py: 1.5 }}>
      <Typography variant="h5" component="h1" sx={{ fontWeight: 600 }}>
        Meteo ČR
      </Typography>
      <Typography variant="caption" color="text.secondary">
        Plachtařská předpověď · ICON-D2 / ICON-EU
      </Typography>
      <ForecastAge info={info} />
      {airspaceUse && <AirspaceStatus use={airspaceUse} />}
      {routePanel}

      <Section title="Den" />
      <Stack direction="row" useFlexGap sx={{ flexWrap: 'wrap', gap: 0.75 }}>
        {(info?.days ?? []).map((d) => (
          <Chip
            key={d.date}
            label={d.label}
            clickable
            color={d.date === day?.date ? 'primary' : 'default'}
            variant={d.date === day?.date ? 'filled' : 'outlined'}
            onClick={() => selection.setDay(d.date)}
          />
        ))}
      </Stack>

      <Section title="Hodina (místní čas)" />
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', opacity: daily ? 0.5 : 1 }}>
        <Tooltip title="Předchozí hodina (←)">
          <span>
          <IconButton size="small" disabled={daily || hourIndex <= 0} onClick={() => selection.step(-1)} aria-label="Předchozí hodina">
            <ChevronLeftIcon />
          </IconButton>
          </span>
        </Tooltip>
        <Typography variant="h5" component="div" sx={{ fontWeight: 600, fontVariantNumeric: 'tabular-nums' }}>
          {daily ? 'celý den' : hour != null ? `${String(hour).padStart(2, '0')}:00` : '–'}
        </Typography>
        <Tooltip title="Další hodina (→)">
          <span>
          <IconButton size="small" disabled={daily || hourIndex >= hours.length - 1} onClick={() => selection.step(1)} aria-label="Další hodina">
            <ChevronRightIcon />
          </IconButton>
          </span>
        </Tooltip>
      </Stack>
      <Box sx={{ px: 1 }}>
        <Slider
          size="small"
          min={0}
          max={Math.max(0, hours.length - 1)}
          step={1}
          value={hourIndex}
          disabled={hours.length < 2 || daily}
          marks={hours.map((h, i) => ({ value: i, label: hours.length <= 6 || i % 2 === 0 ? String(h) : undefined }))}
          onChange={(_, v) => selection.setHourIndex(v as number)}
          aria-label="Hodina"
          valueLabelDisplay="off"
        />
      </Box>
      <Typography variant="caption" color="text.secondary" component="div">
        {hourInfo(hours)}
      </Typography>

      <Section title="Vrstva" />
      <List dense disablePadding sx={{ mx: -1 }}>
        {groupLayers(info?.layers ?? []).map(([group, layers]) => {
          const open = !collapsed.has(group);
          const selectedHere = layers.find((l) => l.id === layer?.id);
          return (
            <Fragment key={group}>
              <ListItemButton
                onClick={() => tree.clickGroup(group)}
                ref={tree.cursorGroup === group ? cursorRef : undefined}
                // the keyboard cursor on a header is an outline – the filled highlight stays on the selected layer
                sx={{ borderRadius: 1, py: 0.25, outline: tree.cursorGroup === group ? 2 : 0, outlineColor: 'primary.main', outlineOffset: -2 }}
                aria-expanded={open}
              >
                {open ? <ExpandMoreIcon fontSize="small" sx={{ mr: 0.5 }} /> : <ChevronRightIcon fontSize="small" sx={{ mr: 0.5 }} />}
                <ListItemText
                  primary={group}
                  secondary={!open && selectedHere ? selectedHere.name : undefined}
                  slotProps={{ primary: { sx: { fontWeight: 600 } }, secondary: { sx: { color: 'primary.main' } } }}
                  sx={{ my: 0, display: 'flex', alignItems: 'baseline', gap: 1 }}
                />
              </ListItemButton>
              <Collapse in={open} timeout="auto" unmountOnExit>
                {isSliceGroup(layers) && (() => {
                  // slices at different heights: one item + a height slider
                  const rep = sliceRepresentative(layers, layer?.id);
                  const heights = layers.map(sliceHeight);
                  const active = rep.id === layer?.id;
                  return (
                    <Box sx={{ pl: 4.5, pr: 1 }}>
                      <ListItemButton
                        selected={active}
                        ref={active && !tree.cursorGroup ? cursorRef : undefined}
                        onClick={() => tree.clickLayer(rep.id)}
                        sx={{ borderRadius: 1, py: 0.25, ml: -4.5, pl: 4.5 }}
                      >
                        <ListItemText primary={`Řez ve výšce ${sliceHeight(rep)} m n. m.`} />
                      </ListItemButton>
                      {/* the slider keeps ↑/↓ for the height; ←/→ change the hour as everywhere else */}
                      <Box
                        onKeyDownCapture={(e) => {
                          if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
                          e.preventDefault();
                          e.stopPropagation();
                          selection.step(e.key === 'ArrowRight' ? 1 : -1);
                        }}
                      >
                      <Slider
                        size="small"
                        value={sliceHeight(rep)}
                        min={Math.min(...heights)}
                        max={Math.max(...heights)}
                        step={null}
                        marks={heights.map((h) => ({ value: h, label: h % 100 === 0 && (h - heights[0]) % 200 === 0 ? `${h}` : undefined }))}
                        valueLabelDisplay="auto"
                        valueLabelFormat={(v) => `${v} m`}
                        onChange={(_, v) => tree.clickLayer(`Slope-${v as number}`)}
                        aria-label="Výška řezu"
                        sx={{ mt: 0.5, mb: 1.5 }}
                      />
                      </Box>
                    </Box>
                  );
                })()}
                {!isSliceGroup(layers) && layers.map((l) => (
                  <ListItemButton
                    key={l.id}
                    selected={l.id === layer?.id}
                    ref={l.id === layer?.id && !tree.cursorGroup ? cursorRef : undefined}
                    onClick={() => tree.clickLayer(l.id)}
                    sx={{ borderRadius: 1, py: 0.25, pl: 4.5 }}
                  >
                    <ListItemText primary={l.name} />
                  </ListItemButton>
                ))}
              </Collapse>
            </Fragment>
          );
        })}
      </List>

      <Section title="Zobrazení" />
      <Stack>
        <FormControlLabel
          control={<Switch size="small" checked={display.showRelief} onChange={(e) => onDisplayChange({ ...display, showRelief: e.target.checked })} />}
          label="Reliéf"
        />
        <FormControlLabel
          control={<Switch size="small" checked={display.showBorders} onChange={(e) => onDisplayChange({ ...display, showBorders: e.target.checked })} />}
          label="Hranice"
        />
        <FormControlLabel
          control={<Switch size="small" checked={display.showArrows} onChange={(e) => onDisplayChange({ ...display, showArrows: e.target.checked })} />}
          label="Šipky větru"
        />
        <FormControlLabel
          control={<Switch size="small" checked={display.showAerodromes} onChange={(e) => onDisplayChange({ ...display, showAerodromes: e.target.checked })} />}
          label="Letiště (AIP)"
        />
        {hasTurnpoints && (
          <FormControlLabel
            control={<Switch size="small" checked={display.showTurnpoints} onChange={(e) => onDisplayChange({ ...display, showTurnpoints: e.target.checked })} />}
            label="Otočné body pro svah"
          />
        )}
        {hasMapPoints && (
          <FormControlLabel
            control={<Switch size="small" checked={display.showMapPoints} onChange={(e) => onDisplayChange({ ...display, showMapPoints: e.target.checked })} />}
            label="Otočné body (od přiblížení na kraj)"
          />
        )}
        <FormControlLabel
          control={<Switch size="small" checked={display.showAirspaces} onChange={(e) => onDisplayChange({ ...display, showAirspaces: e.target.checked })} />}
          label="Vzdušné prostory"
        />
        {airspaceNote && (
          <Typography variant="caption" color="text.secondary" sx={{ pl: 1, lineHeight: 1.3 }}>
            {airspaceNote}
          </Typography>
        )}
        {notices && notices.length > 0 && (
          <Box sx={{ pl: 1 }}>
            <Typography variant="caption" component="div" color="text.secondary" sx={{ lineHeight: 1.3, fontWeight: 600 }}>
              Dočasně vyhlášeno NOTAMem (poloha není na mapě):
            </Typography>
            {notices.map((n) => (
              <Typography key={n.notam} variant="caption" component="div" color="text.secondary" sx={{ lineHeight: 1.3 }}>
                {describeNotice(n)}
              </Typography>
            ))}
          </Box>
        )}
      </Stack>

      <Button variant="outlined" size="small" startIcon={<DownloadIcon />} sx={{ mt: 2 }} disabled={!onExport} onClick={() => onExport?.()}>
        Stáhnout vrstvu (GeoJSON)
      </Button>

      <Typography variant="caption" color="text.secondary" component="p" sx={{ mt: 2 }}>
        Kolečko myši = zoom, tažení = posun, ←/→ = hodina, ↑/↓ = vrstva (u svahu výška řezu); na skupině ←/→ = sbalit/rozbalit.
      </Typography>
      <Typography variant="caption" color="text.secondary" component="p" sx={{ mt: 1, fontSize: 11 }}>
        Data: Deutscher Wetterdienst (ICON). Letiště: AIP ČR, ŘLP ČR. Reliéf: Copernicus GLO-90 DEM. Hranice: Natural Earth.
      </Typography>
      {info?.appVersion && (
        <Typography variant="caption" color="text.disabled" component="p" sx={{ mt: 0.5, fontSize: 10 }}>
          verze {info.appVersion}
        </Typography>
      )}
    </Box>
  );
}
