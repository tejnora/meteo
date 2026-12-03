import { keepPreviousData, useQuery, type QueryClient } from '@tanstack/react-query';
import type { FeatureCollection } from 'geojson';
import type { BaseMap, ForecastInfo, LayerData, LayerInfo, PointInfo } from './types';

async function getJson<T>(url: string, signal?: AbortSignal, cache?: RequestCache): Promise<T | null> {
  const r = await fetch(url, { signal, cache });
  if (r.status === 404) return null;
  if (!r.ok) throw new Error(`${r.status} ${r.statusText}`);
  return (await r.json()) as T;
}

/** Forecast overview; polled more often while the server is updating. */
export function useForecast() {
  return useQuery({
    queryKey: ['forecast'],
    queryFn: ({ signal }) => getJson<ForecastInfo>('/api/forecast', signal),
    refetchInterval: (q) => (q.state.data?.update.running ? 3000 : 60_000),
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

function layerOptions({ version, layer, day, hour }: LayerRequest) {
  const h = layer.daily ? -1 : hour; // one cached copy for whole-day layers
  return {
    queryKey: ['layer', version, layer.id, day, h],
    queryFn: ({ signal }: { signal: AbortSignal }) =>
      getJson<LayerData>(`/api/layers/${layer.id}?day=${day}&hour=${hour}&v=${version}`, signal),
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

/** Loads the other hours of the day in the background so moving the hour slider is instant. */
export function prefetchHours(client: QueryClient, req: LayerRequest, hours: number[]) {
  if (req.layer.daily) return;
  // nearest hours first
  const order = [...hours].sort((a, b) => Math.abs(a - req.hour) - Math.abs(b - req.hour));
  for (const hour of order) void client.prefetchQuery(layerOptions({ ...req, hour }));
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
