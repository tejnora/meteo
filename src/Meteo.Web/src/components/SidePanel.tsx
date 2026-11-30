import { Fragment } from 'react';
import {
  Box, Button, Chip, FormControlLabel, IconButton, List, ListItemButton, ListItemText, ListSubheader, Slider, Stack,
  Switch, Tooltip, Typography,
} from '@mui/material';
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import DownloadIcon from '@mui/icons-material/Download';
import type { ForecastInfo, LayerInfo } from '../api/types';
import type { Selection } from '../useSelection';
import ForecastAge from './ForecastAge';

export interface DisplayOptions {
  showRelief: boolean;
  showBorders: boolean;
  showArrows: boolean;
  showAerodromes: boolean;
}

interface Props {
  info: ForecastInfo | null | undefined;
  selection: Selection;
  display: DisplayOptions;
  onDisplayChange: (d: DisplayOptions) => void;
  onExport: (() => void) | null;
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

function groupLayers(layers: LayerInfo[]) {
  const groups = new Map<string, LayerInfo[]>();
  for (const l of layers) groups.set(l.group, [...(groups.get(l.group) ?? []), l]);
  return [...groups.entries()];
}

export default function SidePanel({ info, selection, display, onDisplayChange, onExport }: Props) {
  const { day, hour, hourIndex, layer } = selection;
  const hours = day?.hours ?? [];
  const daily = layer?.daily ?? false;

  return (
    <Box sx={{ px: 2, py: 1.5 }}>
      <Typography variant="h5" component="h1" sx={{ fontWeight: 600 }}>
        Meteo ČR
      </Typography>
      <Typography variant="caption" color="text.secondary">
        Plachtařská předpověď · ICON-D2 / ICON-EU
      </Typography>
      <ForecastAge info={info} />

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
        {groupLayers(info?.layers ?? []).map(([group, layers]) => (
          <Fragment key={group}>
            <ListSubheader disableSticky sx={{ lineHeight: '28px', fontWeight: 600, color: 'text.primary', bgcolor: 'transparent' }}>
              {group}
            </ListSubheader>
            {layers.map((l) => (
              <ListItemButton key={l.id} selected={l.id === layer?.id} onClick={() => selection.setLayer(l.id)} sx={{ borderRadius: 1, py: 0.25 }}>
                <ListItemText primary={l.name} />
              </ListItemButton>
            ))}
          </Fragment>
        ))}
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
      </Stack>

      <Button variant="outlined" size="small" startIcon={<DownloadIcon />} sx={{ mt: 2 }} disabled={!onExport} onClick={() => onExport?.()}>
        Stáhnout vrstvu (GeoJSON)
      </Button>

      <Typography variant="caption" color="text.secondary" component="p" sx={{ mt: 2 }}>
        Kolečko myši = zoom, tažení = posun, ←/→ = hodina.
      </Typography>
      <Typography variant="caption" color="text.secondary" component="p" sx={{ mt: 1, fontSize: 11 }}>
        Data: Deutscher Wetterdienst (ICON). Letiště: AIP ČR, ŘLP ČR. Reliéf: Copernicus GLO-90 DEM. Hranice: Natural Earth.
      </Typography>
    </Box>
  );
}
