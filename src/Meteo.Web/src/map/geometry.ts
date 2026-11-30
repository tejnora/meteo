// Screen-size dependent vector geometry: wind arrows of constant on-screen length and thinning of cloud symbols.
// Both are recomputed when the zoom changes (ports of RenderArrows / RenderSymbols of the WPF MapView).
import type { Feature, FeatureCollection, MultiLineString, Point } from 'geojson';
import type { Map as MlMap } from 'maplibre-gl';
import type { FeatureProps, MeteoFeatures } from '../api/types';

type PointFeature = Feature<Point, FeatureProps>;

/** Ground metres per CSS pixel at the map centre (Web Mercator, 512 px tiles). */
export function metresPerPixel(map: MlMap) {
  const lat = map.getCenter().lat;
  return (40075016.686 * Math.cos((lat * Math.PI) / 180)) / (512 * 2 ** map.getZoom());
}

const empty = <G extends MultiLineString | Point>(): FeatureCollection<G, FeatureProps> => ({ type: 'FeatureCollection', features: [] });

function pointsOf(fc: MeteoFeatures | null, kind: FeatureProps['kind']): PointFeature[] {
  return (fc?.features.filter((f) => f.properties.kind === kind && f.geometry.type === 'Point') ?? []) as PointFeature[];
}

/** Distance (m) between neighbouring arrows of the regular arrow lattice. */
function latticeSpacing(points: PointFeature[]) {
  if (points.length < 2) return 15_000;
  const [lon0, lat0] = points[0].geometry.coordinates;
  const k = Math.cos((lat0 * Math.PI) / 180);
  let best = Infinity;
  for (const p of points.slice(1, 400)) {
    const [lon, lat] = p.geometry.coordinates;
    const d = Math.hypot((lon - lon0) * k, lat - lat0) * 111_320;
    if (d > 1 && d < best) best = d;
  }
  return Number.isFinite(best) ? best : 15_000;
}

/**
 * Wind arrows as real vector lines: length 9–42 px growing with speed, thinned to every other arrow when they would
 * be closer than 18 px. U/V are oriented to the UTM grid, so they are turned by the meridian convergence to true north.
 */
export function windArrows(map: MlMap, fc: MeteoFeatures | null): FeatureCollection<MultiLineString, FeatureProps> {
  const arrows = pointsOf(fc, 'wind');
  if (arrows.length === 0) return empty();
  const spacingPx = latticeSpacing(arrows) / metresPerPixel(map);
  const skip = spacingPx < 18 ? 2 : 1;
  const features: Feature<MultiLineString, FeatureProps>[] = [];
  arrows.forEach((a, idx) => {
    if (skip > 1 && idx % skip !== 0) return;
    const { u = 0, v = 0, speedKmh = 0 } = a.properties;
    if (speedKmh < 0.5) return;
    const [lon, lat] = a.geometry.coordinates;
    const gamma = (((lon - 15) * Math.PI) / 180) * Math.sin((lat * Math.PI) / 180); // UTM 33 convergence
    const east = u * Math.cos(gamma) + v * Math.sin(gamma);
    const north = -u * Math.sin(gamma) + v * Math.cos(gamma);
    const n = Math.hypot(east, north) || 1;
    const dx = east / n;
    const dy = -north / n; // screen y points down
    const len = Math.min(42, Math.max(9, 8 + speedKmh * 0.55));
    const hs = Math.min(6, len * 0.35);
    const p = map.project([lon, lat]);
    const pt = (x: number, y: number) => {
      const ll = map.unproject([x, y]);
      return [ll.lng, ll.lat];
    };
    const tail = pt(p.x - (dx * len) / 2, p.y - (dy * len) / 2);
    const hx = p.x + (dx * len) / 2;
    const hy = p.y + (dy * len) / 2;
    const head = pt(hx, hy);
    const nx = -dy;
    const ny = dx;
    features.push({
      type: 'Feature',
      properties: a.properties,
      geometry: {
        type: 'MultiLineString',
        coordinates: [
          [tail, head],
          [pt(hx - dx * hs + nx * hs * 0.6, hy - dy * hs + ny * hs * 0.6), head, pt(hx - dx * hs - nx * hs * 0.6, hy - dy * hs - ny * hs * 0.6)],
        ],
      },
    });
  });
  return { type: 'FeatureCollection', features };
}

/**
 * Cloud symbols thinned to a lattice step giving enough on-screen distance. Uniform areas get a sparse lattice;
 * where the cloud type changes (or clouds end) symbols are dense, where only the Cu amount changes half dense.
 */
export function thinSymbols(map: MlMap, fc: MeteoFeatures | null, symbolSpacing: number): FeatureCollection<Point, FeatureProps> {
  const symbols = pointsOf(fc, 'symbol');
  if (symbols.length === 0 || symbolSpacing <= 0) return empty();
  const spacingPx = symbolSpacing / metresPerPixel(map);
  const every = (minPx: number) => Math.min(256, Math.max(1, Math.ceil(minPx / Math.max(spacingPx, 1e-6))));
  const multiple = (dense: number, minPx: number) => dense * Math.max(1, Math.ceil(minPx / (spacingPx * dense)));
  const denseCloud = every(40);
  const denseStorm = every(52);
  const sparseCloud = multiple(denseCloud, 75);
  const sparseStorm = multiple(denseStorm, 95);

  const byCell = new Map<string, FeatureProps>();
  for (const s of symbols) byCell.set(`${s.properties.i},${s.properties.j}`, s.properties);
  const differs = (s: FeatureProps, step: number, amountToo: boolean) => {
    for (let dj = -step; dj <= step; dj += step)
      for (let di = -step; di <= step; di += step) {
        if (di === 0 && dj === 0) continue;
        const n = byCell.get(`${s.i! + di},${s.j! + dj}`);
        if (!n || n.symbol !== s.symbol || (amountToo && n.amount !== s.amount)) return true;
      }
    return false;
  };
  const on = (s: FeatureProps, step: number) => s.i! % step === 0 && s.j! % step === 0;

  const features = symbols.filter(({ properties: s }) => {
    const storm = s.symbol === 'Cb' || s.symbol === 'Cg';
    const dense = storm ? denseStorm : denseCloud;
    const sparse = storm ? sparseStorm : sparseCloud;
    let medium = Math.min(sparse, dense * 2);
    if (sparse % medium !== 0) medium = sparse; // keep the lattices nested
    if (!on(s, dense)) return false;
    return on(s, sparse) || differs(s, dense, false) || (on(s, medium) && differs(s, medium, true));
  });
  return { type: 'FeatureCollection', features };
}
