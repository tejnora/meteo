import { useCallback, useEffect, useMemo, useState } from 'react';
import type { DayInfo, ForecastInfo, LayerInfo } from './api/types';

/** Selected day, hour and layer; mirrored in the URL (?layer=FlightPlan&day=2026-11-28&hour=13) so a view can be shared. */
export interface Selection {
  day: DayInfo | null;
  hour: number | null;
  hourIndex: number;
  layer: LayerInfo | null;
  setDay: (date: string) => void;
  setHourIndex: (index: number) => void;
  setLayer: (id: string) => void;
  /** Next/previous hour within the selected day (stops at the first/last hour). */
  step: (delta: 1 | -1) => void;
}

interface Raw {
  layer: string | null;
  day: string | null;
  hour: number | null;
}

function readUrl(): Raw {
  const p = new URLSearchParams(window.location.search);
  const hour = p.get('hour');
  return { layer: p.get('layer'), day: p.get('day'), hour: hour != null && /^\d+$/.test(hour) ? Number(hour) : null };
}

/** Index of the hour closest to the wanted one (13:00 by default – the middle of a soaring day). */
function nearestIndex(hours: number[], wanted: number | null) {
  if (hours.length === 0) return 0;
  const w = wanted ?? 13;
  let best = 0;
  hours.forEach((h, i) => {
    if (Math.abs(h - w) < Math.abs(hours[best] - w)) best = i;
  });
  return best;
}

export function useSelection(info: ForecastInfo | null | undefined): Selection {
  const [raw, setRaw] = useState<Raw>(readUrl);

  const days = info?.days ?? [];
  const day = days.find((d) => d.date === raw.day) ?? days[0] ?? null;
  const layer = info?.layers.find((l) => l.id === raw.layer) ?? info?.layers[0] ?? null;
  const hours = day?.hours ?? [];
  const hourIndex = nearestIndex(hours, raw.hour);
  const hour = hours.length ? hours[hourIndex] : null;

  useEffect(() => {
    if (!day || !layer) return;
    const p = new URLSearchParams({ layer: layer.id, day: day.date });
    if (hour != null) p.set('hour', String(hour));
    const url = `${window.location.pathname}?${p}`;
    if (url !== window.location.pathname + window.location.search) window.history.replaceState(null, '', url);
  }, [day, layer, hour]);

  const setDay = useCallback((date: string) => setRaw((r) => ({ ...r, day: date })), []);
  const setLayer = useCallback((id: string) => setRaw((r) => ({ ...r, layer: id })), []);
  const setHourIndex = useCallback((index: number) => setRaw((r) => ({ ...r, hour: hours[index] ?? r.hour })), [hours]);

  const step = useCallback(
    (delta: 1 | -1) => {
      // stays within the selected day (the day is changed only explicitly)
      const next = hourIndex + delta;
      if (next >= 0 && next < hours.length) setRaw((r) => ({ ...r, hour: hours[next] }));
    },
    [hourIndex, hours],
  );

  return useMemo(
    () => ({ day, hour, hourIndex, layer, setDay, setHourIndex, setLayer, step }),
    [day, hour, hourIndex, layer, setDay, setHourIndex, setLayer, step],
  );
}

/** Layers grouped as in the panel (groups in the order of their first layer). */
export function groupLayers(layers: LayerInfo[]): [string, LayerInfo[]][] {
  const groups = new Map<string, LayerInfo[]>();
  for (const l of layers) groups.set(l.group, [...(groups.get(l.group) ?? []), l]);
  return [...groups.entries()];
}

/** Layers of one group that are slices at different heights (ridge forecast): shown as one item with a height slider. */
export function isSliceGroup(layers: LayerInfo[]) {
  return layers.length > 1 && layers.every((l) => /^Slope-\d+$/.test(l.id));
}

export const sliceHeight = (l: LayerInfo) => Number(l.id.split('-')[1]);

/** The slice that stands for the group: the selected one, otherwise 600 m (just above the crest) or the middle one. */
export function sliceRepresentative(layers: LayerInfo[], selectedId: string | undefined) {
  return layers.find((l) => l.id === selectedId) ?? layers.find((l) => sliceHeight(l) === 600) ?? layers[Math.floor(layers.length / 2)];
}
