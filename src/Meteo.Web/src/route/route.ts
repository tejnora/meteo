import type { Feature, FeatureCollection, LineString, Point, Polygon } from 'geojson';

/** A point of a planned route: an aerodrome or a turn point of the map. */
export interface RoutePoint {
  name: string;
  kind: 'ad' | 'tp';
  lon: number;
  lat: number;
}

/** The same aerodrome or turn point (the cookie keeps coordinates to 5 decimals – about 1 m – so not exact equality). */
export const samePoint = (a: RoutePoint | undefined, b: RoutePoint | undefined) =>
  !!a && !!b && a.kind === b.kind && a.name === b.name && Math.abs(a.lon - b.lon) < 1e-4 && Math.abs(a.lat - b.lat) < 1e-4;

/** FAI sphere radius (km). */
const R = 6371;
const rad = (d: number) => (d * Math.PI) / 180;

/** Great-circle distance in km. */
export function distanceKm(a: { lon: number; lat: number }, b: { lon: number; lat: number }) {
  const dLat = rad(b.lat - a.lat);
  const dLon = rad(b.lon - a.lon);
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(rad(a.lat)) * Math.cos(rad(b.lat)) * Math.sin(dLon / 2) ** 2;
  return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
}

export const formatKm = (km: number) => `${km.toLocaleString('cs-CZ', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} km`;

/** Share of the perimeter the shortest leg of an FAI triangle needs (the 28 % rule). */
export const FAI_MIN = 0.28;

export interface TriangleInfo {
  /** The three turn points. */
  points: [RoutePoint, RoutePoint, RoutePoint];
  legs: [number, number, number];
  perimeter: number;
  /** Shortest leg / perimeter. */
  shortestShare: number;
  fai: boolean;
  /** The route is closed (it returns to its first point); otherwise the closing leg is implied. */
  closed: boolean;
}

/** The route as a triangle: three distinct turn points, either open (A–B–C) or closed (A–B–C–A). */
export function triangleOf(route: RoutePoint[]): TriangleInfo | null {
  const closed = route.length === 4 && samePoint(route[0], route[3]);
  if (route.length !== 3 && !closed) return null;
  const [a, b, c] = route;
  if (samePoint(a, b) || samePoint(b, c) || samePoint(a, c)) return null;
  const legs: [number, number, number] = [distanceKm(a, b), distanceKm(b, c), distanceKm(c, a)];
  const perimeter = legs[0] + legs[1] + legs[2];
  const shortestShare = perimeter > 0 ? Math.min(...legs) / perimeter : 0;
  return { points: [a, b, c], legs, perimeter, shortestShare, fai: shortestShare >= FAI_MIN, closed };
}

// ---- FAI areas ----

/** Local plane in km around a reference latitude (enough for triangles of a few hundred km). */
function plane(lat0: number, lon0: number) {
  const kx = (Math.PI / 180) * R * Math.cos(rad(lat0));
  const ky = (Math.PI / 180) * R;
  return {
    to: (p: { lon: number; lat: number }) => [(p.lon - lon0) * kx, (p.lat - lat0) * ky] as [number, number],
    from: ([x, y]: [number, number]) => [lon0 + x / kx, lat0 + y / ky] as [number, number],
  };
}

/**
 * Area where the third turn point may lie so that the triangle with the leg A–B is FAI (every leg ≥ 28 % of the
 * perimeter), on one side of the leg (side = +1 left of A→B, −1 right). In terms of the distances a = |BC|, b = |AC|
 * it is a triangle: a ≥ 0.28 P, b ≥ 0.28 P, P ≤ c / 0.28; its edges are traced and mapped to the plane.
 */
function faiSector(A: RoutePoint, B: RoutePoint, side: number, steps = 48): [number, number][] {
  const pl = plane((A.lat + B.lat) / 2, (A.lon + B.lon) / 2);
  const pa = pl.to(A);
  const pb = pl.to(B);
  const c = Math.hypot(pb[0] - pa[0], pb[1] - pa[1]);
  if (c < 0.01) return [];
  const u = [(pb[0] - pa[0]) / c, (pb[1] - pa[1]) / c];
  const n = [-u[1] * side, u[0] * side];
  const point = (a: number, b: number): [number, number] => {
    const x = (b * b - a * a + c * c) / (2 * c);
    const y = Math.sqrt(Math.max(0, b * b - x * x));
    return pl.from([pa[0] + x * u[0] + y * n[0], pa[1] + x * u[1] + y * n[1]]);
  };
  const pMin = c / (1 - 2 * FAI_MIN);
  const pMax = c / FAI_MIN;
  const ring: [number, number][] = [];
  // a = 0.28 P from the smallest to the largest perimeter …
  for (let i = 0; i <= steps; i++) {
    const P = pMin + ((pMax - pMin) * i) / steps;
    ring.push(point(FAI_MIN * P, P - c - FAI_MIN * P));
  }
  // … along the largest perimeter …
  for (let i = 1; i <= steps; i++) {
    const a = FAI_MIN * pMax + ((pMax - c - 2 * FAI_MIN * pMax) * i) / steps;
    ring.push(point(a, pMax - c - a));
  }
  // … and back with b = 0.28 P
  for (let i = steps - 1; i >= 0; i--) {
    const P = pMin + ((pMax - pMin) * i) / steps;
    ring.push(point(P - c - FAI_MIN * P, FAI_MIN * P));
  }
  ring.push(ring[0]);
  return ring;
}

/** Which side of A→B the point C lies on (+1 left, −1 right). */
function sideOf(A: RoutePoint, B: RoutePoint, C: RoutePoint) {
  const pl = plane((A.lat + B.lat + C.lat) / 3, (A.lon + B.lon + C.lon) / 3);
  const [ax, ay] = pl.to(A);
  const [bx, by] = pl.to(B);
  const [cx, cy] = pl.to(C);
  return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax) >= 0 ? 1 : -1;
}

/**
 * FAI areas of the route: for a triangle one area per leg, on the side of its third point (where that point may be
 * moved and the triangle stays FAI); for a single leg both sides (where to put the third point).
 */
export function faiAreas(route: RoutePoint[]): FeatureCollection<Polygon> {
  const rings: [number, number][][] = [];
  const tri = triangleOf(route);
  if (tri) {
    const [a, b, c] = tri.points;
    for (const [p, q, r] of [[a, b, c], [b, c, a], [c, a, b]] as const) rings.push(faiSector(p, q, sideOf(p, q, r)));
  } else if (route.length === 2 && !samePoint(route[0], route[1])) {
    rings.push(faiSector(route[0], route[1], 1), faiSector(route[0], route[1], -1));
  }
  return {
    type: 'FeatureCollection',
    features: rings.filter((r) => r.length > 3).map((r) => ({ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [r] } })),
  };
}

// ---- start / finish lines and turn point cylinders (FAI Sporting Code, Section 3) ----

/** Length of the start and finish lines (km), perpendicular to the first / last leg and centred on the point. */
export const GATE_KM = 1;
/** Radius of the observation zone of a turn point (km). */
export const CYLINDER_KM = 0.5;

/** Turn points of the route: all points but the start and the finish. */
export const turnpointCount = (route: RoutePoint[]) => Math.max(0, route.length - 2);

/**
 * Distance for a claim: each leg is shortened by 0.5 km wherever it crosses a turn point cylinder, i.e. 1 km per turn
 * point (the start and finish lines count from their centres).
 */
export const claimedKm = (route: RoutePoint[], total: number) => Math.max(0, total - 2 * CYLINDER_KM * turnpointCount(route));

/** Line of the given length through the point, perpendicular to the direction from → to. */
function gate(at: RoutePoint, from: RoutePoint, to: RoutePoint, lengthKm: number): [number, number][] {
  const pl = plane(at.lat, at.lon);
  const [ax, ay] = pl.to(from);
  const [bx, by] = pl.to(to);
  const d = Math.hypot(bx - ax, by - ay);
  if (d < 1e-6) return [];
  const [nx, ny] = [-(by - ay) / d, (bx - ax) / d];
  const h = lengthKm / 2;
  return [pl.from([nx * h, ny * h]), pl.from([-nx * h, -ny * h])];
}

function circle(at: RoutePoint, radiusKm: number, steps = 48): [number, number][] {
  const pl = plane(at.lat, at.lon);
  const ring: [number, number][] = [];
  for (let i = 0; i <= steps; i++) {
    const a = (2 * Math.PI * i) / steps;
    ring.push(pl.from([radiusKm * Math.cos(a), radiusKm * Math.sin(a)]));
  }
  return ring;
}

/** Start line (first point), finish line (last point) and cylinders of the turn points in between. */
export function routeMarks(route: RoutePoint[]): FeatureCollection {
  if (route.length < 2) return { type: 'FeatureCollection', features: [] };
  const n = route.length;
  const line = (kind: string, coords: [number, number][]): Feature => ({ type: 'Feature', properties: { kind }, geometry: { type: 'LineString', coordinates: coords } });
  const features: Feature[] = [
    ...route.slice(1, -1).map((p): Feature => ({ type: 'Feature', properties: { kind: 'cylinder' }, geometry: { type: 'Polygon', coordinates: [circle(p, CYLINDER_KM)] } })),
    line('start', gate(route[0], route[0], route[1], GATE_KM)),
    line('finish', gate(route[n - 1], route[n - 2], route[n - 1], GATE_KM)),
  ];
  return { type: 'FeatureCollection', features: features.filter((f) => f.geometry.type !== 'LineString' || f.geometry.coordinates.length === 2) };
}

// ---- map data ----

/** The route with its point at the index replaced; null when the point would lie on its neighbour (a leg of zero length). */
export function movePoint(route: RoutePoint[], index: number, p: RoutePoint): RoutePoint[] | null {
  const next = route.map((q, i) => (i === index ? p : q));
  return next.some((q, i) => i > 0 && samePoint(q, next[i - 1])) ? null : next;
}

/**
 * The route with a point inserted before the index (into the leg index − 1 → index); null when it would lie on one of
 * its neighbours.
 */
export function insertPoint(route: RoutePoint[], index: number, p: RoutePoint): RoutePoint[] | null {
  if (samePoint(p, route[index - 1]) || samePoint(p, route[index])) return null;
  return [...route.slice(0, index), p, ...route.slice(index)];
}

/** Label image id of a leg length (made on demand by the map). */
export const routeLabelId = (text: string) => `rl|${text}`;

/** The route line, its points and the leg lengths at the middles of the legs. */
export function routeFeatures(route: RoutePoint[]) {
  const line: FeatureCollection<LineString> = {
    type: 'FeatureCollection',
    features: route.length > 1
      ? [{ type: 'Feature', properties: {}, geometry: { type: 'LineString', coordinates: route.map((p) => [p.lon, p.lat]) } }]
      : [],
  };
  const points: FeatureCollection<Point> = {
    type: 'FeatureCollection',
    features: route.map((p, i): Feature<Point> => ({ type: 'Feature', properties: { first: i === 0, i }, geometry: { type: 'Point', coordinates: [p.lon, p.lat] } })),
  };
  const labels: FeatureCollection<Point> = {
    type: 'FeatureCollection',
    features: route.slice(1).map((p, i) => {
      const f = legLabel(route[i], p);
      f.properties = { ...f.properties, leg: i }; // leg i runs from point i to point i + 1
      return f;
    }),
  };
  return { line, points, labels };
}

export function legLabel(a: { lon: number; lat: number }, b: { lon: number; lat: number }): Feature<Point> {
  return {
    type: 'Feature',
    properties: { icon: routeLabelId(formatKm(distanceKm(a, b))) },
    geometry: { type: 'Point', coordinates: [(a.lon + b.lon) / 2, (a.lat + b.lat) / 2] },
  };
}

// ---- cookie ----

const COOKIE = 'meteo_route';
const ONE_YEAR = 365 * 24 * 3600;

export function readRoute(): RoutePoint[] {
  try {
    const raw = document.cookie.split('; ').find((c) => c.startsWith(`${COOKIE}=`))?.slice(COOKIE.length + 1);
    const list = raw ? (JSON.parse(decodeURIComponent(raw)) as unknown) : [];
    if (!Array.isArray(list)) return [];
    return list
      .filter((p): p is { n: string; k: string; x: number; y: number } =>
        !!p && typeof p.n === 'string' && typeof p.x === 'number' && typeof p.y === 'number')
      .map((p) => ({ name: p.n, kind: p.k === 'ad' ? 'ad' : 'tp', lon: p.x, lat: p.y }));
  } catch {
    return []; // damaged cookie – no route
  }
}

export function writeRoute(route: RoutePoint[]) {
  if (route.length === 0) {
    document.cookie = `${COOKIE}=; max-age=0; path=/; SameSite=Lax`;
    return;
  }
  const list = route.map((p) => ({ n: p.name, k: p.kind, x: +p.lon.toFixed(5), y: +p.lat.toFixed(5) }));
  document.cookie = `${COOKIE}=${encodeURIComponent(JSON.stringify(list))}; max-age=${ONE_YEAR}; path=/; SameSite=Lax`;
}
