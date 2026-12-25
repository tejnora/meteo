import { useEffect, useRef, useState } from 'react';
import { Map as MlMap, MercatorCoordinate, setWorkerUrl, type GeoJSONSource, type LngLat, type StyleSpecification } from 'maplibre-gl';
import 'maplibre-gl/dist/maplibre-gl.css';
// MapLibre looks for its worker next to its own module, which is not where the bundler puts it – give it the URL
import workerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?url';
import type { Feature, FeatureCollection, Geometry, Polygon } from 'geojson';
import type { BaseMap, FeatureProps, LayerData, MeteoFeatures } from '../api/types';
import { cssColor, MAP_BACKGROUND } from './colors';
import { hatchId, hatchImage } from './hatch';
import { buildSymbolImages, symbolIcon, SYMBOL_ORDER } from './symbols';
import { thinSymbols, windArrows } from './geometry';
import { MAPPOINT_COLOR, MAPPOINT_TRI_PX, turnpointImage, turnpointLabel, turnpointWithLabel, type TurnpointProps } from './turnpoints';
import { AERODROME_COLORS, buildAerodromeImages, labelImage, type AerodromeCategory, type AerodromeProps } from './aerodromes';
import type { AirspaceProps } from './airspaces';
import { faiAreas, insertPoint, legLabel, movePoint, routeFeatures, routeMarks, type RoutePoint } from '../route/route';

// Everything is vector: relief, borders, forecast polygons and lines come as GeoJSON and are drawn by WebGL;
// wind arrows are line geometry recomputed on zoom. Only cloud symbols and hatch tiles are images (rendered from SVG /
// canvas at the device resolution), because MapLibre draws point symbols and fill patterns only from images.

export interface ForecastMapProps {
  baseMap: BaseMap | null;
  layer: LayerData | null;
  bounds: [number, number, number, number] | null;
  /** Box the initial view covers completely (no skewed grid edges visible until zoomed out). */
  innerBounds: [number, number, number, number] | null;
  showRelief: boolean;
  showBorders: boolean;
  showArrows: boolean;
  /** Aerodromes of the AIP (GeoJSON points), shown over every forecast layer. */
  aerodromes: FeatureCollection | null;
  showAerodromes: boolean;
  /** Airspace outlines (GeoJSON polygons from the administration), over the forecast and below the aerodromes. */
  airspaces: FeatureCollection | null;
  showAirspaces: boolean;
  /** Turn points from the administration (GeoJSON points), on top of everything. */
  turnpoints: FeatureCollection | null;
  showTurnpoints: boolean;
  /** General turn points from the administration (second .cup file), on every layer; thinned when zoomed out. */
  mapPoints: FeatureCollection | null;
  showMapPoints: boolean;
  /** Cursor position, the aerodrome under it (if any) and the airspaces it lies in. */
  onPointer: (pos: LngLat | null, aerodrome: AerodromeProps | null, airspaces: AirspaceProps[], turnpoint: TurnpointProps | null) => void;
  /** Click (tap) on an aerodrome symbol: its meteogram. */
  onAerodromeClick: (aerodrome: AerodromeProps) => void;
  /** Route tool on: clicks on aerodromes and turn points edit the route (no meteogram). */
  planning: boolean;
  /** The planned route, shown on every layer. */
  route: RoutePoint[];
  /** The route is being drawn: a line follows the cursor from its last point. */
  routeDrawing: boolean;
  /** Click on a point while the route tool is on; false = the click changed nothing. */
  onRoutePoint: (point: RoutePoint) => boolean;
  /** Right click while drawing: the route is finished. */
  onRouteEnd: () => void;
  /** A point of the route dragged (route tool on) onto another aerodrome or turn point. */
  onRouteMove: (index: number, point: RoutePoint) => void;
  /** The length label of a leg dragged onto an aerodrome or turn point: inserted before the index. */
  onRouteInsert: (index: number, point: RoutePoint) => void;
  /** Touch screen without a mouse: the readout is about the centre of the map (a crosshair there), not the cursor. */
  crosshair: boolean;
}

const ROUTE_COLOR = '#202124';
const FAI_COLOR = '#8E24AA';

setWorkerUrl(workerUrl);

const EMPTY: FeatureCollection ={ type: 'FeatureCollection', features: [] };
const PIXEL_RATIO = Math.max(2, Math.ceil(window.devicePixelRatio || 1));

type F = Feature<Geometry, FeatureProps & { fillCss?: string | null; strokeCss?: string | null; hatchImg?: string }>;

/** Adds CSS colours and hatch image names to the features (MapLibre expressions cannot parse #AARRGGBB). */
function prepare(fc: MeteoFeatures | null | undefined): FeatureCollection {
  if (!fc) return EMPTY;
  return {
    type: 'FeatureCollection',
    features: fc.features.map((f): F => {
      const p = f.properties;
      if (p.kind !== 'polygon' && p.kind !== 'line') return f;
      return {
        ...f,
        properties: {
          ...p,
          fillCss: cssColor(p.fill),
          strokeCss: cssColor(p.stroke),
          hatchImg: p.hatch ? hatchId(p.hatch, p.hatchSpacing ?? 8, !!p.hatchBackslash) : undefined,
        },
      };
    }),
  };
}

function boundsPolygon(b: [number, number, number, number]): FeatureCollection<Polygon> {
  const [w, s, e, n] = b;
  return {
    type: 'FeatureCollection',
    features: [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[[w, s], [e, s], [e, n], [w, n], [w, s]]] } }],
  };
}

const STYLE: StyleSpecification = {
  version: 8,
  sources: {
    relief: { type: 'geojson', data: EMPTY },
    meteo: { type: 'geojson', data: EMPTY, tolerance: 0.2 },
    veil: { type: 'geojson', data: EMPTY },
    borders: { type: 'geojson', data: EMPTY },
    arrows: { type: 'geojson', data: EMPTY },
    symbols: { type: 'geojson', data: EMPTY },
    aerodromes: { type: 'geojson', data: EMPTY },
    airspaces: { type: 'geojson', data: EMPTY },
    turnpoints: { type: 'geojson', data: EMPTY },
    mappoints: { type: 'geojson', data: EMPTY },
    fai: { type: 'geojson', data: EMPTY },
    route: { type: 'geojson', data: EMPTY },
    routePoints: { type: 'geojson', data: EMPTY },
    routeLabels: { type: 'geojson', data: EMPTY },
    routeMarks: { type: 'geojson', data: EMPTY },
    rubber: { type: 'geojson', data: EMPTY },
  },
  layers: [
    { id: 'background', type: 'background', paint: { 'background-color': MAP_BACKGROUND } },
    { id: 'relief', type: 'fill', source: 'relief', filter: ['!=', ['get', 'fillCss'], null], paint: { 'fill-color': ['get', 'fillCss'] } },
    // forecast fills are drawn opaque (the cumulative contours may overlap freely) …
    {
      id: 'meteo-fill', type: 'fill', source: 'meteo',
      filter: ['all', ['==', ['get', 'kind'], 'polygon'], ['!=', ['get', 'fillCss'], null]],
      paint: { 'fill-color': ['get', 'fillCss'] },
    },
    // … and the relief (or background) is laid over them again with 1 − opacity: the same result as the layer
    // opacity of the WPF viewer, (1 − a)·relief + a·forecast, without double blending where contours overlap
    { id: 'veil-relief', type: 'fill', source: 'relief', filter: ['!=', ['get', 'fillCss'], null], paint: { 'fill-color': ['get', 'fillCss'], 'fill-opacity': 0.3 } },
    { id: 'veil-plain', type: 'fill', source: 'veil', layout: { visibility: 'none' }, paint: { 'fill-color': MAP_BACKGROUND, 'fill-opacity': 0.3 } },
    {
      id: 'meteo-hatch', type: 'fill', source: 'meteo',
      filter: ['all', ['==', ['get', 'kind'], 'polygon'], ['has', 'hatchImg']],
      paint: { 'fill-pattern': ['get', 'hatchImg'] },
    },
    {
      id: 'meteo-outline', type: 'line', source: 'meteo',
      filter: ['all', ['==', ['get', 'kind'], 'polygon'], ['!=', ['get', 'strokeCss'], null]],
      layout: { 'line-join': 'round' },
      paint: {
        'line-color': ['get', 'strokeCss'],
        'line-width': ['get', 'strokeWidth'],
        'line-dasharray': ['case', ['get', 'dashed'], ['literal', [3, 2]], ['literal', [1, 0]]],
      },
    },
    {
      id: 'meteo-line', type: 'line', source: 'meteo',
      filter: ['==', ['get', 'kind'], 'line'],
      layout: { 'line-join': 'round', 'line-cap': 'round' },
      paint: {
        'line-color': ['get', 'strokeCss'],
        'line-width': ['get', 'strokeWidth'],
        'line-dasharray': ['case', ['get', 'dashed'], ['literal', [4, 3]], ['literal', [1, 0]]],
      },
    },
    {
      id: 'border-halo', type: 'line', source: 'borders',
      filter: ['!', ['get', 'dashed']],
      layout: { 'line-join': 'round' },
      paint: { 'line-color': 'rgba(255,255,255,0.59)', 'line-width': ['+', ['get', 'strokeWidth'], 2] },
    },
    {
      id: 'border', type: 'line', source: 'borders',
      layout: { 'line-join': 'round' },
      paint: {
        'line-color': ['get', 'strokeCss'],
        'line-width': ['get', 'strokeWidth'],
        'line-dasharray': ['case', ['get', 'dashed'], ['literal', [4, 3]], ['literal', [1, 0]]],
      },
    },
    // airspaces: an invisible fill only for finding the airspaces under the cursor, a light fill of the active ones,
    // and the outlines by state (see map/airspaces.ts): active and permanent solid, TRA/TSA not
    // activated by the AUP faint and dotted, no AUP for the hour and gliding sectors dashed
    { id: 'airspace-hit', type: 'fill', source: 'airspaces', paint: { 'fill-color': '#000', 'fill-opacity': 0 } },
    { id: 'airspace-fill', type: 'fill', source: 'airspaces', filter: ['==', ['get', 'fill'], true], paint: { 'fill-color': ['get', 'color'], 'fill-opacity': 0.06 } },
    {
      id: 'airspace-line', type: 'line', source: 'airspaces',
      layout: { 'line-join': 'round' },
      paint: {
        'line-color': ['case', ['==', ['get', 'state'], 'inactive'], '#6E6E6E', ['get', 'color']],
        'line-width': [
          'interpolate', ['linear'], ['zoom'],
          6, ['match', ['get', 'state'], 'active', 0.7, 'inactive', 0.4, ['case', ['get', 'prohibited'], 0.7, 0.45]],
          10, ['match', ['get', 'state'], 'active', 1.2, 'inactive', 0.6, ['case', ['get', 'prohibited'], 1.1, 0.8]],
        ],
        'line-opacity': ['match', ['get', 'state'], 'inactive', 0.4, 0.75],
        'line-dasharray': [
          'match', ['get', 'state'],
          'inactive', ['literal', [1.5, 2]],
          'unknown', ['literal', [4, 2.5]],
          'neutral', ['literal', [4, 2.5]],
          ['literal', [1, 0]],
        ],
      },
    },
    // FAI areas of the planned triangle (where its turn points may lie and the triangle stays FAI)
    { id: 'fai-fill', type: 'fill', source: 'fai', paint: { 'fill-color': FAI_COLOR, 'fill-opacity': 0.12 } },
    { id: 'fai-line', type: 'line', source: 'fai', layout: { 'line-join': 'round' }, paint: { 'line-color': FAI_COLOR, 'line-width': 1.3, 'line-opacity': 0.8 } },
    {
      id: 'arrow-halo', type: 'line', source: 'arrows',
      layout: { 'line-join': 'round', 'line-cap': 'round' },
      paint: { 'line-color': 'rgba(255,255,255,0.67)', 'line-width': 3.2 },
    },
    {
      id: 'arrow', type: 'line', source: 'arrows',
      layout: { 'line-join': 'round', 'line-cap': 'round' },
      paint: { 'line-color': '#191919', 'line-width': 1.3 },
    },
    {
      id: 'symbols', type: 'symbol', source: 'symbols',
      layout: {
        'icon-image': ['get', 'icon'],
        'icon-allow-overlap': true,
        'icon-ignore-placement': true,
        'symbol-sort-key': ['get', 'order'],
      },
    },
    // general turn points under the aerodromes: from about the size of a region (zoom 8) on; symbols that would collide
    // are left out by the map (fewer points when zoomed out, all of them close up); zoomed in further, the triangle and
    // its name are one image, so they are placed or dropped together (the triangle centre stays on the point)
    {
      id: 'mappoint', type: 'symbol', source: 'mappoints', minzoom: 8, maxzoom: 9.5,
      layout: { 'icon-image': 'mp', 'icon-allow-overlap': false, 'icon-padding': 6, 'icon-size': ['interpolate', ['linear'], ['zoom'], 8, 0.8, 9.5, 0.9] },
    },
    {
      id: 'mappoint-label', type: 'symbol', source: 'mappoints', minzoom: 9.5,
      layout: {
        'icon-image': ['concat', 'mpl|', ['to-string', ['get', 'id']]],
        'icon-anchor': 'bottom',
        'icon-offset': [0, MAPPOINT_TRI_PX / 2],
        'icon-allow-overlap': false,
        'icon-padding': 3,
      },
    },
    // aerodromes on top: ring with the runway bar turned to its true bearing (rotates with the map)
    {
      id: 'aerodrome', type: 'symbol', source: 'aerodromes',
      layout: {
        'icon-image': ['case', ['has', 'heading'], ['concat', 'ad-', ['get', 'category']], ['concat', 'ad-', ['get', 'category'], '-round']],
        'icon-rotate': ['coalesce', ['get', 'heading'], 0],
        'icon-rotation-alignment': 'map',
        'icon-allow-overlap': true,
        'icon-ignore-placement': true,
        'icon-size': ['interpolate', ['linear'], ['zoom'], 6, 0.7, 9, 0.95, 12, 1.15],
      },
    },
    {
      id: 'aerodrome-label', type: 'symbol', source: 'aerodromes', minzoom: 7.6,
      layout: {
        'icon-image': ['concat', 'lbl-', ['get', 'icao']],
        'icon-anchor': 'top',
        'icon-offset': [0, 9],
        'icon-allow-overlap': false, // labels give way to each other when zoomed out
      },
    },
    // turn points over the aerodromes; their names always shown (there are few of them)
    {
      id: 'turnpoint', type: 'symbol', source: 'turnpoints',
      layout: { 'icon-image': 'tp', 'icon-allow-overlap': true, 'icon-ignore-placement': true },
    },
    {
      id: 'turnpoint-label', type: 'symbol', source: 'turnpoints', minzoom: 8,
      layout: { 'icon-image': ['concat', 'tpl-', ['to-string', ['get', 'id']]], 'icon-anchor': 'bottom', 'icon-offset': [0, -8], 'icon-allow-overlap': false },
    },
    // planned route on top: the legs, the line following the cursor while drawing, the points and the leg lengths
    // turn point cylinders (r = 0.5 km) under the route
    { id: 'cylinder-fill', type: 'fill', source: 'routeMarks', filter: ['==', ['get', 'kind'], 'cylinder'], paint: { 'fill-color': ROUTE_COLOR, 'fill-opacity': 0.12 } },
    { id: 'cylinder-line', type: 'line', source: 'routeMarks', filter: ['==', ['get', 'kind'], 'cylinder'], paint: { 'line-color': ROUTE_COLOR, 'line-width': 1.2 } },
    { id: 'route-halo', type: 'line', source: 'route', layout: { 'line-join': 'round', 'line-cap': 'round' }, paint: { 'line-color': 'rgba(255,255,255,0.85)', 'line-width': 5.5 } },
    { id: 'route-line', type: 'line', source: 'route', layout: { 'line-join': 'round', 'line-cap': 'round' }, paint: { 'line-color': ROUTE_COLOR, 'line-width': 2.5 } },
    {
      id: 'rubber-line', type: 'line', source: 'rubber', filter: ['==', ['geometry-type'], 'LineString'],
      layout: { 'line-cap': 'round' }, paint: { 'line-color': ROUTE_COLOR, 'line-width': 2, 'line-dasharray': [2, 2] },
    },
    // start and finish lines (1 km, perpendicular to the first / last leg)
    {
      id: 'gate-halo', type: 'line', source: 'routeMarks', filter: ['!=', ['get', 'kind'], 'cylinder'],
      layout: { 'line-cap': 'round' }, paint: { 'line-color': 'rgba(255,255,255,0.9)', 'line-width': 6 },
    },
    {
      id: 'gate-line', type: 'line', source: 'routeMarks', filter: ['!=', ['get', 'kind'], 'cylinder'],
      layout: { 'line-cap': 'round' },
      paint: { 'line-color': ['match', ['get', 'kind'], 'start', '#2E7D32', '#C62828'], 'line-width': 3.5 },
    },
    {
      id: 'route-point', type: 'circle', source: 'routePoints',
      paint: {
        'circle-radius': ['case', ['get', 'first'], 6, 4.5],
        'circle-color': ['case', ['get', 'first'], '#FFFFFF', ROUTE_COLOR],
        'circle-stroke-color': ['case', ['get', 'first'], ROUTE_COLOR, '#FFFFFF'],
        'circle-stroke-width': 2,
      },
    },
    {
      id: 'route-label', type: 'symbol', source: 'routeLabels',
      layout: { 'icon-image': ['get', 'icon'], 'icon-allow-overlap': true, 'icon-ignore-placement': true },
    },
    {
      id: 'rubber-label', type: 'symbol', source: 'rubber', filter: ['==', ['geometry-type'], 'Point'],
      layout: { 'icon-image': ['get', 'icon'], 'icon-allow-overlap': true, 'icon-ignore-placement': true },
    },
  ],
};

function setData(map: MlMap, source: string, data: FeatureCollection) {
  (map.getSource(source) as GeoJSONSource | undefined)?.setData(data);
}

export default function ForecastMap({
  baseMap, layer, bounds, innerBounds, showRelief, showBorders, showArrows, aerodromes, showAerodromes, airspaces, showAirspaces, turnpoints, showTurnpoints, mapPoints, showMapPoints, onPointer, onAerodromeClick,
  planning, route, routeDrawing, onRoutePoint, onRouteEnd, onRouteMove, onRouteInsert, crosshair,
}: ForecastMapProps) {
  const container = useRef<HTMLDivElement>(null);
  const mapRef = useRef<MlMap | null>(null);
  const [ready, setReady] = useState(false);
  const onPointerRef = useRef(onPointer);
  onPointerRef.current = onPointer;
  const onAerodromeClickRef = useRef(onAerodromeClick);
  onAerodromeClickRef.current = onAerodromeClick;
  // planning state for the map event handlers (registered once)
  const planRef = useRef({ planning, route, routeDrawing, onRoutePoint, onRouteEnd, onRouteMove, onRouteInsert });
  planRef.current = { planning, route, routeDrawing, onRoutePoint, onRouteEnd, onRouteMove, onRouteInsert };
  // names of the general turn points by id: their label images are made only when the map needs them (thousands of points)
  const mapPointNames = useRef(new Map<string, string>());
  const layerRef = useRef<LayerData | null>(layer);
  layerRef.current = layer;
  const crosshairRef = useRef(crosshair);
  crosshairRef.current = crosshair;
  /** Reports what lies under the crosshair (set up with the map; null until then). */
  const updateCrosshair = useRef<(() => void) | null>(null);

  // ---- create the map once ----
  useEffect(() => {
    const map = new MlMap({
      container: container.current!,
      style: STYLE,
      center: [15.4, 49.8],
      zoom: 6.6,
      dragRotate: false,
      pitchWithRotate: false,
      renderWorldCopies: false,
      // the data sources are listed at the bottom of the side panel; the "i" button of the map toggles the legend (App)
      attributionControl: false,
    });
    map.touchZoomRotate.disableRotation();
    map.keyboard.disable(); // ←/→ change the hour (App), the map must not pan with them
    mapRef.current = map;
    (window as unknown as { __meteoMap?: MlMap }).__meteoMap = map; // for debugging from the browser console

    map.on('load', async () => {
      for (const { id, data } of [...(await buildSymbolImages(PIXEL_RATIO)), ...(await buildAerodromeImages(PIXEL_RATIO))])
        if (!map.hasImage(id)) map.addImage(id, data, { pixelRatio: PIXEL_RATIO });
      map.addImage('tp', turnpointImage(PIXEL_RATIO), { pixelRatio: PIXEL_RATIO });
      map.addImage('mp', turnpointImage(PIXEL_RATIO, MAPPOINT_COLOR, MAPPOINT_TRI_PX), { pixelRatio: PIXEL_RATIO });
      setReady(true);
    });
    // hatch tiles are created on demand when a layer needs them
    map.setMissingStyleImageResolver((id) => {
      const [kind, color, spacing, dir] = id.split('|');
      if (kind === 'hatch' && !map.hasImage(id))
        map.addImage(id, hatchImage(color, Number(spacing), dir === 'b', PIXEL_RATIO), { pixelRatio: PIXEL_RATIO });
      if (kind === 'rl' && !map.hasImage(id)) map.addImage(id, turnpointLabel(color, PIXEL_RATIO, ROUTE_COLOR, 11.5), { pixelRatio: PIXEL_RATIO });
      const name = kind === 'mpl' ? mapPointNames.current.get(color) : undefined;
      if (name && !map.hasImage(id)) map.addImage(id, turnpointWithLabel(name, PIXEL_RATIO, MAPPOINT_COLOR, MAPPOINT_TRI_PX, 10.5), { pixelRatio: PIXEL_RATIO });
    });
    // aerodrome under the cursor (within a few pixels): details in the readout
    const aerodromeAt = (p: { x: number; y: number }) =>
      map.getLayer('aerodrome') && map.getLayoutProperty('aerodrome', 'visibility') !== 'none'
        ? (map.queryRenderedFeatures([[p.x - 9, p.y - 9], [p.x + 9, p.y + 9]], { layers: ['aerodrome'] })[0]?.properties as AerodromeProps | undefined) ?? null
        : null;
    // airspaces containing the point; the topmost come first, i.e. the lowest (the source is ordered from the highest)
    const airspacesAt = (p: { x: number; y: number }): AirspaceProps[] => {
      if (!map.getLayer('airspace-hit') || map.getLayoutProperty('airspace-hit', 'visibility') === 'none') return [];
      const seen = new Set<string>();
      return map.queryRenderedFeatures([p.x, p.y], { layers: ['airspace-hit'] })
        .map((f) => f.properties as AirspaceProps)
        .filter((a) => !seen.has(a.name) && !!seen.add(a.name));
    };
    // a turn point of the ridge, otherwise a general one (only those the map shows)
    const turnpointAt = (p: { x: number; y: number }) => {
      const layers = ['turnpoint', 'mappoint', 'mappoint-label'].filter((l) => map.getLayer(l) && map.getLayoutProperty(l, 'visibility') !== 'none');
      if (layers.length === 0) return null;
      return (map.queryRenderedFeatures([[p.x - 8, p.y - 8], [p.x + 8, p.y + 8]], { layers })[0]?.properties as TurnpointProps | undefined) ?? null;
    };
    // aerodrome or turn point nearest to the cursor (of those the map shows), as a point of the route
    // (r = search radius in pixels: larger for a finger than for the mouse)
    const routePointAt = (p: { x: number; y: number }, r = 10): { point: RoutePoint; ad: AerodromeProps | null } | null => {
      const layers = ['aerodrome', 'turnpoint', 'mappoint', 'mappoint-label'].filter((l) => map.getLayer(l) && map.getLayoutProperty(l, 'visibility') !== 'none');
      if (layers.length === 0) return null;
      let best: { point: RoutePoint; ad: AerodromeProps | null } | null = null;
      let bestD = Infinity;
      for (const f of map.queryRenderedFeatures([[p.x - r, p.y - r], [p.x + r, p.y + r]], { layers })) {
        if (f.geometry.type !== 'Point') continue;
        const [lon, lat] = f.geometry.coordinates;
        const s = map.project([lon, lat]);
        const d = Math.hypot(s.x - p.x, s.y - p.y);
        if (d >= bestD) continue;
        bestD = d;
        const isAd = f.layer.id === 'aerodrome';
        const props = f.properties as AerodromeProps & TurnpointProps;
        best = {
          point: { kind: isAd ? 'ad' : 'tp', name: isAd ? `${props.icao} ${props.name}` : props.name, lon, lat },
          ad: isAd ? (props as AerodromeProps) : null,
        };
      }
      return best;
    };
    // while drawing, a dashed line with its length from the last point of the route to the cursor (or the point under it)
    const drawRubber = (p: { x: number; y: number } | null, lngLat: LngLat | null) => {
      const { planning: on, route: r, routeDrawing: drawing } = planRef.current;
      const last = r[r.length - 1];
      if (!on || !drawing || !last || !p || !lngLat) {
        setData(map, 'rubber', EMPTY);
        return;
      }
      const snap = routePointAt(p)?.point;
      const to = snap ?? { lon: lngLat.lng, lat: lngLat.lat };
      setData(map, 'rubber', {
        type: 'FeatureCollection',
        features: [
          { type: 'Feature', properties: {}, geometry: { type: 'LineString', coordinates: [[last.lon, last.lat], [to.lon, to.lat]] } },
          legLabel(last, to),
        ],
      });
    };
    // dragging a point of the route (route tool on) onto another aerodrome or turn point
    const routeIndexAt = (p: { x: number; y: number }, r = 7): number | null => {
      if (!map.getLayer('route-point')) return null;
      // several points of the route at one place (e.g. the start and the end): the last one is moved
      const hits = map.queryRenderedFeatures([[p.x - r, p.y - r], [p.x + r, p.y + r]], { layers: ['route-point'] });
      return hits.length ? Math.max(...hits.map((f) => Number(f.properties.i))) : null;
    };
    // the length label in the middle of a leg: dragged onto a point, that point is inserted into the leg
    const legAt = (p: { x: number; y: number }, r = 0): number | null => {
      if (!map.getLayer('route-label')) return null;
      const f = map.queryRenderedFeatures([[p.x - r, p.y - r], [p.x + r, p.y + r]], { layers: ['route-label'] })[0];
      return f && f.properties.leg != null ? Number(f.properties.leg) : null;
    };
    // index = the point moved, or (insert) the index the new point gets
    let drag: { index: number; insert: boolean; x: number; y: number; moved: boolean; target: RoutePoint | null } | null = null;
    let swallowClick = false;
    /** Starts dragging a point of the route or a leg label under p; false = nothing to drag there. */
    const startDrag = (p: { x: number; y: number }, r?: number) => {
      const index = routeIndexAt(p, r);
      const leg = index == null ? legAt(p, r) : null;
      if (index == null && leg == null) return false;
      drag = { index: index ?? leg! + 1, insert: index == null, x: p.x, y: p.y, moved: false, target: null };
      return true;
    };
    /** Drag preview: the route with the point moved (inserted) where it would snap, or at the pointer. */
    const moveDrag = (p: { x: number; y: number }, lngLat: LngLat, r?: number) => {
      if (!drag) return;
      if (!drag.moved && Math.hypot(p.x - drag.x, p.y - drag.y) < 4) return;
      drag.moved = true;
      setData(map, 'rubber', EMPTY);
      const snap = routePointAt(p, r)?.point ?? null;
      drag.target = snap;
      const free: RoutePoint = { kind: 'tp', name: '', lon: lngLat.lng, lat: lngLat.lat };
      const route = planRef.current.route;
      showRoute(map, (drag.insert ? insertPoint : movePoint)(route, drag.index, snap ?? free) ?? route);
      map.getCanvas().style.cursor = snap ? 'grabbing' : 'not-allowed';
    };
    map.on('mousedown', (e) => {
      if (!planRef.current.planning || e.originalEvent.button !== 0) return;
      if (startDrag(e.point)) e.preventDefault(); // no map panning while a point is dragged
    });
    const endDrag = () => {
      if (!drag) return;
      const d = drag;
      drag = null;
      if (!d.moved) return; // a plain click (e.g. on the last point to continue drawing)
      swallowClick = true;
      window.setTimeout(() => { swallowClick = false; }, 0);
      if (d.target) (d.insert ? planRef.current.onRouteInsert : planRef.current.onRouteMove)(d.index, d.target);
      else showRoute(map, planRef.current.route); // dropped beside the points: the route stays as it was
    };
    map.on('mouseup', endDrag);
    map.on('mousemove', (e) => {
      if (drag) {
        moveDrag(e.point, e.lngLat);
        return;
      }
      const ad = aerodromeAt(e.point);
      const planning = planRef.current.planning;
      // an aerodrome opens its meteogram; while planning, every point that can be added to the route or dragged
      map.getCanvas().style.cursor = (planning ? routeIndexAt(e.point) != null || legAt(e.point) != null || routePointAt(e.point) : ad) ? 'pointer' : '';
      if (!crosshairRef.current) onPointerRef.current(e.lngLat, ad, airspacesAt(e.point), turnpointAt(e.point));
      drawRubber(e.point, e.lngLat);
    });
    // crosshair (touch screen): the centre of the map; reported while the map moves and once the data under it are
    // drawn (aerodromes, airspaces), only when something changed – each report asks the server for the forecast value
    let lastCentre = '';
    const reportCentre = () => {
      if (!crosshairRef.current) return;
      const { clientWidth: w, clientHeight: h } = map.getContainer();
      if (!w || !h) return;
      const p = { x: w / 2, y: h / 2 };
      const pos = map.unproject([p.x, p.y]);
      const ad = aerodromeAt(p);
      const spaces = airspacesAt(p);
      const tp = turnpointAt(p);
      const key = [pos.lng.toFixed(4), pos.lat.toFixed(4), ad?.icao, tp?.name, ...spaces.map((a) => a.name)].join('|');
      if (key === lastCentre) return;
      lastCentre = key;
      onPointerRef.current(pos, ad, spaces, tp);
    };
    updateCrosshair.current = () => {
      lastCentre = '';
      if (crosshairRef.current) reportCentre();
      else onPointerRef.current(null, null, [], null);
    };
    // while panning at most every 100 ms (each report re-renders the app), then at once when the map stops
    let centreTimer = 0;
    map.on('move', () => {
      if (!centreTimer) centreTimer = window.setTimeout(() => { centreTimer = 0; reportCentre(); }, 100);
    });
    map.on('moveend', reportCentre);
    map.on('resize', reportCentre);
    map.on('idle', reportCentre);
    // touch (phone): taps with a larger reach of the finger, and dragging handled here – the click the browser makes
    // up after a tap is ignored
    const TOUCH_PX = 22;
    let touch: { x: number; y: number; moved: boolean } | null = null;
    let lastTap = 0;
    map.on('touchstart', (e) => {
      if (!planRef.current.planning || e.points.length !== 1) {
        if (drag) {
          drag = null;
          showRoute(map, planRef.current.route);
        }
        touch = null;
        return;
      }
      touch = { x: e.point.x, y: e.point.y, moved: false };
      if (startDrag(e.point, TOUCH_PX)) e.preventDefault(); // the finger moves the point, not the map
    });
    map.on('touchmove', (e) => {
      if (!touch) return;
      if (Math.hypot(e.point.x - touch.x, e.point.y - touch.y) > 10) touch.moved = true;
      moveDrag(e.point, e.lngLat, TOUCH_PX);
    });
    map.on('touchend', () => {
      if (!touch) return;
      const t = touch;
      touch = null;
      if (drag?.moved) {
        endDrag();
        lastTap = Date.now();
        return;
      }
      drag = null;
      if (t.moved) return; // the map was panned
      lastTap = Date.now();
      const hit = routePointAt(t, TOUCH_PX);
      if (hit) planRef.current.onRoutePoint(hit.point);
    });
    map.on('click', (e) => {
      if (swallowClick) return;
      if (planRef.current.planning && Date.now() - lastTap < 800) return; // already handled as a tap
      if (planRef.current.planning) {
        const hit = routePointAt(e.point);
        if (hit) planRef.current.onRoutePoint(hit.point);
        return;
      }
      const ad = aerodromeAt(e.point);
      if (ad) onAerodromeClickRef.current(ad);
    });
    map.on('contextmenu', (e) => {
      if (!planRef.current.planning || !planRef.current.routeDrawing) return;
      e.preventDefault();
      planRef.current.onRouteEnd();
    });
    map.on('mouseout', () => {
      if (drag) {
        drag.target = null;
        endDrag();
      }
      if (!crosshairRef.current) onPointerRef.current(null, null, [], null);
      drawRubber(null, null);
    });
    // arrows and symbol density depend on the zoom
    map.on('zoomend', () => {
      const l = layerRef.current;
      setData(map, 'arrows', windArrows(map, l?.features ?? null));
      setData(map, 'symbols', withIcons(thinSymbols(map, l?.features ?? null, l?.symbolSpacing ?? 0)));
    });

    return () => {
      window.clearTimeout(centreTimer);
      map.remove();
      mapRef.current = null;
    };
  }, []);

  // ---- crosshair switched on or off (e.g. a mouse plugged into a tablet) ----
  useEffect(() => {
    if (ready) updateCrosshair.current?.();
  }, [crosshair, ready]);

  // ---- extent ----
  const boundsKey = bounds?.join(',');
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !bounds) return;
    const [w, s, e, n] = bounds;
    const pad = 1.5;
    map.setMaxBounds([[w - pad * 2, s - pad], [e + pad * 2, n + pad]]);
    if (innerBounds) coverBounds(map, innerBounds);
    else map.fitBounds([[w, s], [e, n]], { padding: 20, animate: false });
    setData(map, 'veil', boundsPolygon(bounds));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [boundsKey, ready]);

  // a layer of a small area (ridge forecast): zoom to it when switching to it, not when its height or hour changes
  const layerBox = layer?.bbox?.join(',') ?? null;
  const lastBox = useRef<string | null>(null);
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || !layer) return;
    if (layerBox && layerBox !== lastBox.current) {
      const [w, s, e, n] = layer.bbox!;
      map.fitBounds([[w, s], [e, n]], { padding: 10, duration: 600 });
    }
    lastBox.current = layerBox;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [layerBox, ready, layer]);

  // ---- base map ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || !baseMap) return;
    setData(map, 'relief', prepare(baseMap.relief));
    setData(map, 'borders', prepare(baseMap.borders));
  }, [baseMap, ready]);

  // ---- forecast layer ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const fc = layer?.features ?? null;
    setData(map, 'meteo', prepare(fc));
    setData(map, 'arrows', windArrows(map, fc));
    setData(map, 'symbols', withIcons(thinSymbols(map, fc, layer?.symbolSpacing ?? 0)));
    const a = layer?.opacity ?? 1;
    map.setPaintProperty('veil-relief', 'fill-opacity', 1 - a);
    map.setPaintProperty('veil-plain', 'fill-opacity', 1 - a);
    map.setPaintProperty('meteo-hatch', 'fill-opacity', a);
    map.setPaintProperty('meteo-outline', 'line-opacity', a);
  }, [layer, ready]);

  // ---- aerodromes ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || !aerodromes) return;
    for (const f of aerodromes.features) {
      const a = f.properties as AerodromeProps;
      const id = `lbl-${a.icao}`;
      if (!map.hasImage(id))
        map.addImage(id, labelImage(a.icao, a.name, AERODROME_COLORS[a.category as AerodromeCategory] ?? '#333', PIXEL_RATIO), { pixelRatio: PIXEL_RATIO });
    }
    setData(map, 'aerodromes', aerodromes);
  }, [aerodromes, ready]);

  // ---- turn points (label images are replaced: names may change with the same id) ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    for (const f of turnpoints?.features ?? []) {
      const t = f.properties as TurnpointProps;
      const id = `tpl-${t.id}`;
      if (map.hasImage(id)) map.removeImage(id);
      map.addImage(id, turnpointLabel(t.name, PIXEL_RATIO), { pixelRatio: PIXEL_RATIO });
    }
    setData(map, 'turnpoints', turnpoints ?? EMPTY);
  }, [turnpoints, ready]);

  // ---- general turn points (label images are made on demand; old ones are dropped: names may change with the same id) ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    for (const id of map.listImages()) if (id.startsWith('mpl|')) map.removeImage(id);
    mapPointNames.current = new Map((mapPoints?.features ?? []).map((f) => {
      const t = f.properties as TurnpointProps;
      return [String(t.id), t.name];
    }));
    setData(map, 'mappoints', mapPoints ?? EMPTY);
  }, [mapPoints, ready]);

  // ---- planned route ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    showRoute(map, route);
    if (!planning || !routeDrawing || route.length === 0) setData(map, 'rubber', EMPTY);
    // a double click finishes the route (second click on its last point) – it must not zoom then
    if (planning) map.doubleClickZoom.disable();
    else map.doubleClickZoom.enable();
  }, [planning, route, routeDrawing, ready]);

  // ---- airspaces ----
  useEffect(() => {
    const map = mapRef.current;
    if (map && ready) setData(map, 'airspaces', airspaces ?? EMPTY);
  }, [airspaces, ready]);

  // ---- display toggles ----
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const vis = (id: string, on: boolean) => map.setLayoutProperty(id, 'visibility', on ? 'visible' : 'none');
    vis('relief', showRelief);
    vis('veil-relief', showRelief);
    vis('veil-plain', !showRelief);
    vis('border', showBorders);
    vis('border-halo', showBorders);
    vis('arrow', showArrows);
    vis('arrow-halo', showArrows);
    vis('aerodrome', showAerodromes);
    vis('aerodrome-label', showAerodromes);
    vis('airspace-hit', showAirspaces);
    vis('airspace-fill', showAirspaces);
    vis('airspace-line', showAirspaces);
    vis('turnpoint', showTurnpoints);
    vis('turnpoint-label', showTurnpoints);
    vis('mappoint', showMapPoints);
    vis('mappoint-label', showMapPoints);
  }, [showRelief, showBorders, showArrows, showAerodromes, showAirspaces, showTurnpoints, showMapPoints, ready]);

  return <div ref={container} style={{ position: 'absolute', inset: 0 }} />;
}

/** The route line, its points, leg lengths and FAI areas. */
function showRoute(map: MlMap, route: RoutePoint[]) {
  const { line, points, labels } = routeFeatures(route);
  setData(map, 'route', line);
  setData(map, 'routePoints', points);
  setData(map, 'routeLabels', labels);
  setData(map, 'fai', faiAreas(route));
  setData(map, 'routeMarks', routeMarks(route));
}

/** Centres the box and zooms so that it covers the whole view (fitBounds would only make it fit inside). */
function coverBounds(map: MlMap, [w, s, e, n]: [number, number, number, number]) {
  const sw = MercatorCoordinate.fromLngLat([w, s]);
  const ne = MercatorCoordinate.fromLngLat([e, n]);
  const { clientWidth: width, clientHeight: height } = map.getContainer();
  if (!width || !height) return;
  // world size at zoom z is 512 · 2^z px; the box must be at least as wide and as tall as the view
  const zoom = Math.log2(Math.max(width / (ne.x - sw.x), height / (sw.y - ne.y)) / 512);
  map.jumpTo({ center: [(w + e) / 2, (s + n) / 2], zoom });
}

function withIcons(fc: FeatureCollection<Geometry, FeatureProps>): FeatureCollection {
  return {
    type: 'FeatureCollection',
    features: fc.features.map((f) => ({
      ...f,
      properties: { ...f.properties, icon: symbolIcon(f.properties.symbol, f.properties.amount), order: SYMBOL_ORDER[f.properties.symbol ?? 'blue'] ?? 0 },
    })),
  };
}
