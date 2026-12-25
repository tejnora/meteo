import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Box, Drawer, Fab, LinearProgress, useMediaQuery, useTheme } from '@mui/material';
import MenuIcon from '@mui/icons-material/Menu';
import { useQueryClient } from '@tanstack/react-query';
import type { LngLat } from 'maplibre-gl';
import { fetchPoint, prefetchHours, useAerodromes, useAirspaces, useBaseMap, useForecast, useLayer, useMapPoints, useTurnpoints, type LayerRequest } from './api/client';
import { describeTurnpoint, type TurnpointProps } from './map/turnpoints';
import { describeAerodrome, type AerodromeProps } from './map/aerodromes';
import { describeAirspaces, pragueToUtc, withState, type AirspaceProps } from './map/airspaces';
import { noticesAt, useAirspaceUse } from './api/aup';
import { isSliceGroup, sliceHeight, useSelection } from './useSelection';
import { useCollapsedGroups } from './useCollapsedGroups';
import { useLegendOpen } from './useLegendOpen';
import { useLayerTree } from './useLayerTree';
import SidePanel, { type DisplayOptions } from './components/SidePanel';
import { Crosshair, CrosshairInfo, HeightArrows, HourArrows, Legend, LegendButton, OfflineNote, PointerInfo, TitleBox } from './components/MapOverlays';
import StatusBar from './components/StatusBar';
import RoutePanel from './components/RoutePanel';
import { useRoute } from './route/useRoute';
import { useBrowserOnline } from './pwa';

const MeteogramDialog = lazy(() => import('./components/MeteogramDialog'));

// MapLibre is the biggest part of the bundle – load it as its own chunk, in parallel with the UI
const ForecastMap = lazy(() => import('./map/ForecastMap'));

const PANEL_WIDTH = 300;

function formatPos(p: LngLat) {
  return `${p.lat.toFixed(3)}° N  ${p.lng.toFixed(3)}° E`;
}

export default function App() {
  const theme = useTheme();
  const wide = useMediaQuery(theme.breakpoints.up('md'));
  // touch screen without a mouse: no cursor to point with – a crosshair in the middle of the map instead (as on Windy)
  const crosshair = useMediaQuery('(hover: none)');
  // height of the crosshair readout at the bottom of the map: the legend and its button stay above it
  const [infoHeight, setInfoHeight] = useState(0);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const legend = useLegendOpen(wide);
  const [display, setDisplay] = useState<DisplayOptions>({ showRelief: true, showBorders: true, showArrows: true, showAerodromes: true, showAirspaces: true, showTurnpoints: true, showMapPoints: true });

  const forecast = useForecast();
  const info = forecast.data;
  // offline (no network, or the service worker answered with its stored copy): only what is stored can be shown
  const browserOnline = useBrowserOnline();
  const offline = !browserOnline || !!info?.offline;
  const baseMap = useBaseMap();
  const aerodromes = useAerodromes();
  const airspaces = useAirspaces();
  const turnpoints = useTurnpoints();
  const mapPoints = useMapPoints();
  const hasMapPoints = (mapPoints.data?.features.length ?? 0) > 0;
  const airspaceUse = useAirspaceUse();
  const selection = useSelection(info);
  const { collapsed, toggle: toggleGroup } = useCollapsedGroups();
  const tree = useLayerTree(info?.layers, selection, collapsed, toggleGroup);
  const { day, hour, layer: layerInfo } = selection;
  // ridge forecast: slices at different heights – on a phone the height is changed with ▲/▼ on the map
  const slices = useMemo(() => {
    const group = (info?.layers ?? []).filter((l) => l.group === layerInfo?.group);
    return layerInfo && isSliceGroup(group) ? [...group].sort((a, b) => sliceHeight(a) - sliceHeight(b)) : null;
  }, [info?.layers, layerInfo]);
  const sliceIndex = slices && layerInfo ? slices.findIndex((l) => l.id === layerInfo.id) : -1;
  // turn points belong to the ridge forecast: only on its layers
  const hasTurnpoints = (turnpoints.data?.features.length ?? 0) > 0 && /^Slope-/.test(layerInfo?.id ?? '');
  // planned route between aerodromes and turn points (the last one kept in a cookie), shown on every layer;
  // edited only with the route tool on – clicks then do not open meteograms
  const route = useRoute();
  const planning = route.editing;

  // airspace state at the selected hour (daily layers: noon); TRA/TSA from the AUP/UUP of ŘLP
  const moment = day ? pragueToUtc(day.date, hour ?? 12) : null;
  const momentKey = moment?.getTime() ?? 0;
  const airspacesNow = useMemo(
    () => withState(airspaces.data, airspaceUse.data, moment),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [airspaces.data, airspaceUse.data, momentKey],
  );
  // a failed download is shown in the status box below the forecast update; here only "no plan for this day"
  const aupNote = airspaceUse.data && moment && !airspaceUse.data.some((p) => moment >= p.fromUtc && moment < p.toUtc)
    ? 'Pro tento den ŘLP ještě nevydalo plán využití (AUP) – TRA/TSA bez stavu.'
    : null;
  const hasAirspaces = (airspaces.data?.features.length ?? 0) > 0;
  // temporary areas from NOTAMs (section F of the AUP): no coordinates, listed under the airspace switch
  const notices = useMemo(
    () => noticesAt(airspaceUse.data, moment),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [airspaceUse.data, momentKey],
  );

  const request: LayerRequest | null =
    info && day && layerInfo && (hour != null || layerInfo.daily)
      ? { version: info.version, layer: layerInfo, day: day.date, hour: hour ?? 12 }
      : null;
  const layer = useLayer(request);
  const layerData = layer.data ?? null;

  // background loading of the other hours of the selected day and layer
  const client = useQueryClient();
  const requestKey = request && `${request.version}|${request.layer.id}|${request.day}`;
  // only once the shown layer itself has arrived (not the previous one kept as placeholder), and a moment later, so
  // quickly stepping through layers or heights does not start loads that would be thrown away at once
  const shownLoaded = layer.isSuccess && !layer.isPlaceholderData;
  useEffect(() => {
    if (!request || !day || !shownLoaded || offline) return;
    let stop = () => {};
    const timer = window.setTimeout(() => {
      stop = prefetchHours(client, request, day.hours);
    }, 400);
    return () => {
      window.clearTimeout(timer);
      stop();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [requestKey, shownLoaded, offline]);

  // ←/→ = hour (or collapse/expand a group header), ↑/↓ = move in the layer tree (not while a slider or text field has the focus – they use the arrows themselves)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement;
      if (t.closest('input, textarea, [role="slider"]')) return;
      if (e.key === 'Escape' && planning && route.drawing) {
        route.finish();
        return;
      }
      const actions: Record<string, () => void> = {
        // on a group header ←/→ collapse/expand it, otherwise they change the hour
        ArrowRight: () => tree.horizontal(1) || selection.step(1),
        ArrowLeft: () => tree.horizontal(-1) || selection.step(-1),
        ArrowUp: () => tree.move(-1),
        ArrowDown: () => tree.move(1),
      };
      const action = actions[e.key];
      if (!action) return;
      e.preventDefault(); // the arrows must not scroll the panel
      action();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [selection, tree, planning, route]);

  // value under the cursor (or the crosshair): the position at once, the forecast value after a short pause (debounced request)
  const [pointer, setPointer] = useState<LngLat | null>(null);
  const [pointerText, setPointerText] = useState('');
  // only the forecast value (crosshair: no position, aerodromes or airspaces); the last one stays while the next loads
  const [pointerValue, setPointerValue] = useState('');
  const [aerodromeText, setAerodromeText] = useState('');
  // crosshair: the same, short – names (aerodromes with their runways, airspaces with their frequencies), on one line
  const [placeText, setPlaceText] = useState('');
  const onPointer = useCallback((p: LngLat | null, ad: AerodromeProps | null, spaces: AirspaceProps[], tp: TurnpointProps | null) => {
    setPointer(p);
    setAerodromeText([tp ? describeTurnpoint(tp) : '', ad ? describeAerodrome(ad) : '', describeAirspaces(spaces)].filter(Boolean).join('\n'));
    setPlaceText([tp ? `▲ ${tp.name}` : '', ad ? `✈ ${ad.icao} ${ad.name}${ad.runways ? ` RWY ${ad.runways}` : ''}` : '', ...spaces.map((a) => `▱ ${a.name}`)].filter(Boolean).join(' · '));
  }, []);
  const pointAbort = useRef<AbortController | null>(null);
  useEffect(() => {
    pointAbort.current?.abort();
    if (!pointer) {
      setPointerText('');
      setPointerValue('');
      return;
    }
    const pos = formatPos(pointer);
    setPointerText((prev) => (prev.startsWith(pos) ? prev : pos));
    if (!layerInfo || !day) return;
    const ctrl = new AbortController();
    pointAbort.current = ctrl;
    const timer = window.setTimeout(() => {
      fetchPoint(layerInfo.id, day.date, hour ?? day.hours[0] ?? 12, pointer.lat, pointer.lng, ctrl.signal)
        .then((r) => {
          setPointerText(r?.text ? `${pos}   ·   ${r.text}` : pos);
          setPointerValue(r?.text ?? '');
        })
        .catch(() => {});
    }, 120);
    return () => {
      window.clearTimeout(timer);
      ctrl.abort();
    };
  }, [pointer, layerInfo, day, hour]);

  // meteogram of a clicked aerodrome; its day starts at the day of the map and can be switched in the dialog
  const [meteogram, setMeteogram] = useState<{ aerodrome: AerodromeProps; day: string } | null>(null);
  const dayRef = useRef(day);
  dayRef.current = day;
  const onAerodromeClick = useCallback((ad: AerodromeProps) => {
    const d = dayRef.current?.date;
    if (d) setMeteogram({ aerodrome: ad, day: d });
  }, []);

  const onExport = layerData && layerInfo && day
    ? () => {
        const blob = new Blob([JSON.stringify(layerData.features)], { type: 'application/geo+json' });
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = `${layerInfo.id}_${day.date.replaceAll('-', '')}${layerInfo.daily ? '' : `_${String(hour).padStart(2, '0')}`}.geojson`;
        a.click();
        URL.revokeObjectURL(a.href);
      }
    : null;

  const panel = (
    <SidePanel
      info={info} selection={selection} display={display} onDisplayChange={setDisplay} onExport={onExport}
      collapsed={collapsed} tree={tree} airspaceNote={display.showAirspaces ? aupNote : null}
      airspaceUse={hasAirspaces && display.showAirspaces ? airspaceUse : null}
      notices={display.showAirspaces ? notices : undefined}
      hasTurnpoints={hasTurnpoints}
      hasMapPoints={hasMapPoints}
      routePanel={<RoutePanel state={route} />}
    />
  );
  // offline, a layer that was not downloaded before is not an error: a note on the map says so
  const layerMissingOffline = offline && layer.isError;
  const error = offline ? null : forecast.error?.message ?? layer.error?.message ?? baseMap.error?.message ?? null;

  return (
    // safe area of phones (notch, home bar; the page reaches under them: viewport-fit=cover)
    <Box
      sx={{
        display: 'flex', flexDirection: 'column', height: '100dvh', boxSizing: 'border-box',
        pt: 'env(safe-area-inset-top)', pb: 'env(safe-area-inset-bottom)', pl: 'env(safe-area-inset-left)', pr: 'env(safe-area-inset-right)',
      }}
    >
      <Box sx={{ display: 'flex', flex: 1, minHeight: 0 }}>
        <Drawer
          variant={wide ? 'permanent' : 'temporary'}
          open={wide || drawerOpen}
          onClose={() => setDrawerOpen(false)}
          sx={{ width: wide ? PANEL_WIDTH : undefined, flexShrink: 0, '& .MuiDrawer-paper': { width: PANEL_WIDTH, position: wide ? 'relative' : 'fixed', bgcolor: '#F6F7F9' } }}
        >
          {panel}
        </Drawer>

        <Box component="main" sx={{ position: 'relative', flex: 1, minWidth: 0 }}>
          <Suspense fallback={null}>
          <ForecastMap
            baseMap={baseMap.data ?? null}
            layer={layerData}
            bounds={info?.bounds ?? null}
            innerBounds={info?.innerBounds ?? null}
            showRelief={display.showRelief}
            showBorders={display.showBorders}
            showArrows={display.showArrows}
            aerodromes={aerodromes.data ?? null}
            showAerodromes={display.showAerodromes}
            airspaces={airspacesNow}
            showAirspaces={display.showAirspaces}
            turnpoints={turnpoints.data ?? null}
            showTurnpoints={hasTurnpoints && display.showTurnpoints}
            mapPoints={mapPoints.data ?? null}
            showMapPoints={hasMapPoints && display.showMapPoints}
            onPointer={onPointer}
            onAerodromeClick={onAerodromeClick}
            planning={planning}
            route={route.route}
            routeDrawing={route.drawing}
            onRoutePoint={route.click}
            onRouteEnd={route.finish}
            onRouteMove={route.move}
            onRouteInsert={route.insert}
            crosshair={crosshair}
          />
          </Suspense>
          {(layer.isFetching || baseMap.isLoading) && <LinearProgress sx={{ position: 'absolute', top: 0, left: 0, right: 0 }} />}
          <TitleBox layer={layerData} />
          {layerMissingOffline && <OfflineNote />}
          {/* the legend is toggled by the "i" button (remembered in a cookie; closed on a phone by default) */}
          {legend.open && <Legend layer={layerData} bottom={crosshair ? infoHeight : 0} />}
          {(layerData?.legend.length ?? 0) > 0 && <LegendButton open={legend.open} onToggle={legend.toggle} bottom={crosshair ? infoHeight : 0} />}
          {!wide && day && !layerInfo?.daily && day.hours.length > 1 && (
            <HourArrows
              canBack={selection.hourIndex > 0}
              canForward={selection.hourIndex < day.hours.length - 1}
              onStep={selection.step}
            />
          )}
          {!wide && slices && sliceIndex >= 0 && (
            <HeightArrows
              height={sliceHeight(slices[sliceIndex])}
              canUp={sliceIndex < slices.length - 1}
              canDown={sliceIndex > 0}
              onStep={(d) => selection.setLayer(slices[sliceIndex + d].id)}
              bottom={crosshair ? infoHeight : 0}
            />
          )}
          {crosshair ? (
            <>
              <Crosshair />
              <CrosshairInfo onHeight={setInfoHeight} text={[pointerValue, placeText].filter(Boolean).join('\n')} />
            </>
          ) : (
            <PointerInfo text={aerodromeText ? `${pointerText}
${aerodromeText}` : pointerText} />
          )}
          {!wide && (
            <Fab size="medium" color="primary" aria-label="Nastavení" onClick={() => setDrawerOpen(true)} sx={{ position: 'absolute', right: 12, top: 12 }}>
              <MenuIcon />
            </Fab>
          )}
        </Box>
      </Box>
      <StatusBar info={info} error={error} />
      {meteogram && (
        <Suspense fallback={null}>
          <MeteogramDialog
            aerodrome={meteogram.aerodrome}
            days={info?.days ?? []}
            day={meteogram.day}
            version={info?.version}
            onDayChange={(d) => setMeteogram((m) => (m ? { ...m, day: d } : m))}
            onClose={() => setMeteogram(null)}
          />
        </Suspense>
      )}
    </Box>
  );
}
