import { keepPreviousData, useQuery, type QueryClient, type QueryKey } from '@tanstack/react-query';
import type { FeatureCollection } from 'geojson';
import type { BaseMap, ForecastInfo, LayerData, LayerInfo, MeteogramData, PointInfo } from './types';

async function getJson<T>(url: string, signal?: AbortSignal, cache?: RequestCache): Promise<T | null> {
  const r = await fetch(url, { signal, cache });
  if (r.status === 404) return null;
  if (!r.ok) throw new Error(`${r.status} ${r.statusText}`);
  return (await r.json()) as T;
}

/**
 * Forecast overview (the version of the data): polled more often while the server is updating, and asked again when
 * the app comes back to the foreground. Offline the service worker answers with its stored copy (X-Meteo-Offline).
 */
export function useForecast() {
  return useQuery({
    queryKey: ['forecast'],
    queryFn: async ({ signal }) => {
      const r = await fetch('/api/forecast', { signal });
      if (!r.ok) throw new Error(`${r.status} ${r.statusText}`);
      const info = (await r.json()) as ForecastInfo;
      return r.headers.get('X-Meteo-Offline') ? { ...info, offline: true } : info;
    },
    refetchInterval: (q) => (q.state.data?.update.running ? 3000 : 60_000),
    refetchOnWindowFocus: true,
  });
}

export function useBaseMap() {
  return useQuery({
    queryKey: ['basemap'],
    queryFn: ({ signal }) => getJson<BaseMap>('/api/basemap', signal),
    staleTime: Infinity,
  });
}

export interface LayerRequest {
  version: number;
  layer: LayerInfo;
  day: string;
  hour: number;
}

/** URL of a layer; a whole-day layer always with hour 12 (one stored copy, also offline). */
export function layerUrl({ version, layer, day, hour }: LayerRequest) {
  return `/api/layers/${layer.id}?day=${day}&hour=${layer.daily ? 12 : hour}&v=${version}`;
}

/** URL of the meteogram of an aerodrome for a day. */
export function meteogramUrl(icao: string, day: string, version: number) {
  return `/api/meteogram/${encodeURIComponent(icao)}?day=${day}&v=${version}`;
}

function layerOptions({ version, layer, day, hour }: LayerRequest) {
  const h = layer.daily ? -1 : hour; // one cached copy for whole-day layers
  return {
    queryKey: ['layer', version, layer.id, day, h],
    queryFn: ({ signal }: { signal: AbortSignal }) =>
      getJson<LayerData>(layerUrl({ version, layer, day, hour }), signal),
    staleTime: Infinity, // a layer of one forecast version never changes
    gcTime: 15 * 60_000,
  };
}

export function useLayer(req: LayerRequest | null) {
  return useQuery({
    ...(req ? layerOptions(req) : { queryKey: ['layer', 'none'], queryFn: () => null }),
    enabled: req != null,
    placeholderData: keepPreviousData, // keep showing the previous hour while the next one loads
  });
}

/** Background loads at a time: the browser allows only 6 connections, the shown layer must never wait behind them. */
const PREFETCH_PARALLEL = 2;

/**
 * Loads the other hours of the day in the background so moving the hour slider is instant. Returns a function that
 * stops it and aborts the loads still running – call it when the layer or day changes, otherwise the loads of a
 * layer no longer shown (e.g. every height passed while dragging the slope slider) block the one shown.
 */
export function prefetchHours(client: QueryClient, req: LayerRequest, hours: number[]): () => void {
  if (req.layer.daily) return () => {};
  // nearest hours first
  const order = hours.filter((h) => h !== req.hour).sort((a, b) => Math.abs(a - req.hour) - Math.abs(b - req.hour));
  let stopped = false;
  const started: QueryKey[] = [];
  const worker = async () => {
    for (let hour = order.shift(); hour !== undefined && !stopped; hour = order.shift()) {
      const options = layerOptions({ ...req, hour });
      if (client.getQueryData(options.queryKey) !== undefined) continue;
      started.push(options.queryKey);
      await client.prefetchQuery(options);
    }
  };
  for (let i = 0; i < PREFETCH_PARALLEL; i++) void worker();
  return () => {
    stopped = true;
    // aborts the fetch (and with it the server's work); a query being shown keeps its observer and is not touched
    for (const queryKey of started)
      if (client.getQueryCache().find({ queryKey, exact: true })?.getObserversCount() === 0)
        void client.cancelQueries({ queryKey, exact: true });
  };
}

export function fetchPoint(layer: string, day: string, hour: number, lat: number, lon: number, signal: AbortSignal) {
  const q = new URLSearchParams({ layer, day, hour: String(hour), lat: lat.toFixed(5), lon: lon.toFixed(5) });
  return getJson<PointInfo>(`/api/point?${q}`, signal);
}

/** Airspace outlines from the file uploaded in the administration (GeoJSON, already filtered by its height limit). */
export function useAirspaces() {
  return useQuery({
    queryKey: ['airspaces'],
    queryFn: ({ signal }) => getJson<FeatureCollection>('/api/airspaces', signal, 'no-cache'), // always revalidate (ETag → 304)
    staleTime: 60 * 60_000,
  });
}

/** Turn points entered in the administration (GeoJSON points). */
export function useTurnpoints() {
  return useQuery({
    queryKey: ['turnpoints'],
    queryFn: ({ signal }) => getJson<FeatureCollection>('/api/turnpoints', signal, 'no-cache'), // always revalidate (ETag → 304)
    staleTime: 10 * 60_000,
  });
}

/** General turn points of the map (second .cup file of the administration). */
export function useMapPoints() {
  return useQuery({
    queryKey: ['mappoints'],
    queryFn: ({ signal }) => getJson<FeatureCollection>('/api/mappoints', signal, 'no-cache'), // always revalidate (ETag → 304)
    staleTime: 10 * 60_000,
  });
}

/** Aerodromes of the Czech AIP (GeoJSON); refreshed by the server every AIRAC cycle. */
export function useAerodromes() {
  return useQuery({
    queryKey: ['aerodromes'],
    queryFn: ({ signal }) => getJson<FeatureCollection>('/api/aerodromes', signal, 'no-cache'), // always revalidate (ETag → 304)
    staleTime: 60 * 60_000,
    // right after the server starts the list may still be empty (import running) – ask again shortly
    refetchInterval: (q) => (q.state.data && q.state.data.features.length === 0 ? 30_000 : false),
  });
}

/** Meteogram of an aerodrome for a day (null = no forecast for it). */
export function useMeteogram(icao: string | null, day: string | null, version: number | undefined) {
  return useQuery({
    queryKey: ['meteogram', version, icao, day],
    queryFn: ({ signal }) => getJson<MeteogramData>(meteogramUrl(icao!, day!, version!), signal),
    enabled: icao != null && day != null && version != null,
    staleTime: Infinity, // one forecast version never changes
    gcTime: 15 * 60_000,
  });
}
