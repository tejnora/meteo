import type { FeatureCollection, Geometry } from 'geojson';

/** Background forecast update on the server (GET /api/forecast). */
export interface UpdateState {
  running: boolean;
  message: string;
  progress: number; // 0..1
  lastSuccessUtc: string | null;
  lastError: string | null;
}

export interface DayInfo {
  date: string; // yyyy-MM-dd
  label: string; // "so 28. 11."
  hours: number[]; // local hours with data
}

export interface LayerInfo {
  id: string; // "FlightPlan", "Wind-1500"
  name: string;
  group: string;
  daily: boolean; // whole-day layer – the hour is ignored
}

export interface ForecastInfo {
  version: number;
  createdUtc: string | null;
  models: { model: string; runUtc: string }[];
  days: DayInfo[];
  layers: LayerInfo[];
  bounds: [number, number, number, number]; // west, south, east, north
  innerBounds: [number, number, number, number]; // largest lon/lat box inside the (skewed) UTM grid
  update: UpdateState;
  appVersion: string; // server version (release tag)
  /** Client only: the server could not be reached, this is the copy stored by the service worker. */
  offline?: boolean;
}

export interface LegendItem {
  color: string;
  label: string;
}

/** Properties written by Meteo.Core GeoJsonExporter. Colours are "#RRGGBB" or "#AARRGGBB". */
export interface FeatureProps {
  kind: 'polygon' | 'line' | 'wind' | 'symbol';
  // polygon / line
  fill?: string | null;
  stroke?: string | null;
  strokeWidth?: number;
  dashed?: boolean;
  value?: number | null;
  hatch?: string | null;
  hatchSpacing?: number;
  hatchBackslash?: boolean;
  // wind
  speedKmh?: number;
  fromDeg?: number;
  u?: number;
  v?: number;
  // symbol
  symbol?: 'blue' | 'Cu' | 'Sc' | 'Cg' | 'Cb';
  amount?: number;
  i?: number;
  j?: number;
}

export type MeteoFeatures = FeatureCollection<Geometry, FeatureProps>;

export interface LayerData {
  title: string;
  subtitle: string | null;
  opacity: number;
  symbolSpacing: number; // m
  /** [west, south, east, north] of a layer covering only a small area (the ridge forecast) – the map zooms there. */
  bbox?: [number, number, number, number];
  legend: LegendItem[];
  features: MeteoFeatures;
}

export interface BaseMap {
  relief: MeteoFeatures;
  borders: MeteoFeatures;
}

export interface PointInfo {
  lat: number;
  lon: number;
  text: string | null;
}

/** Vertical profile of one hour (GET /api/meteogram/{icao}); null = not available at that level. */
export interface MeteogramLevels {
  z: number[]; // m AMSL, from the ground upwards
  t: (number | null)[]; // °C
  rh: (number | null)[]; // %
  clc: (number | null)[]; // cloud cover %
  u: (number | null)[]; // m/s towards true east
  v: (number | null)[]; // m/s towards true north
}

export interface MeteogramHour {
  hour: number; // local hour
  model: string;
  runUtc: string;
  modelTerrain: number | null;
  levels: MeteogramLevels;
  t2m: number | null;
  td2m: number | null;
  precip: number | null; // mm/h, previous hour
  shower: number | null;
  thunder: number | null;
  cloudLow: number | null;
  cloudMid: number | null;
  cloudHigh: number | null;
  u10: number | null;
  v10: number | null;
  wStar: number | null;
  thermalTop: number | null;
  cloudBase: number | null;
  ceiling: number | null;
  cumulusCover: number | null;
  quality: number | null;
  climb: number | null;
  overdevelopment: number | null;
  storm: number | null;
  terrain: number | null;
}

export interface MeteogramData {
  icao: string;
  name: string;
  elevationM?: number;
  lat: number;
  lon: number;
  day: string;
  profiles: boolean;
  hours: MeteogramHour[];
}
