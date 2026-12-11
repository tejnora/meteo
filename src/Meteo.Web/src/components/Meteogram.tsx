// Meteogram of one aerodrome and day as SVG (vector, like the map): cloud cover by height, precipitation, thermals,
// temperature with stability (lapse rate) and wind barbs over relative humidity. Hours on the x axis are the forecast
// hours of the day (the soaring day, 08–19 local time).
import { useMemo, useState, type MouseEvent, type ReactElement } from 'react';
import { Box, Button, Collapse, Typography } from '@mui/material';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import ExpandLessIcon from '@mui/icons-material/ExpandLess';
import type { MeteogramData, MeteogramHour, MeteogramLevels } from '../api/types';

// ---- layout (SVG user units; the SVG scales to the width of the dialog) ----
const W = 1000;
const ML = 50; // left: height axis
const MR = 30; // right: panel names
const PW = W - ML - MR;
const GAP = 12;
const AXIS = 18; // hour labels under the last panel

type Key = 'clc' | 't' | 'rh' | 'lapse' | 'u' | 'v';

// ---- colours ----
const CLOUD_SKY = '#55687A';
const GROUND = '#6E9E4A';
const GRID = 'rgba(0,0,0,0.18)';
const GRID_LIGHT = 'rgba(255,255,255,0.35)';

/** Lapse rate (K/km) → colour: inversion purple, stable blue, moist-adiabatic green, unstable yellow → red. */
const LAPSE_STOPS: [number, string][] = [
  [-3, '#7B5EA7'], [0, '#5A8FCB'], [3, '#9CC7E8'], [5, '#CFE6C2'], [6.5, '#EFE7A0'], [8, '#F7C46C'], [9.3, '#EE8A52'], [10.5, '#D9534F'],
];
/** Relative humidity (%) → colour: dry sand, moist green, saturated blue-grey. */
const RH_STOPS: [number, string][] = [
  [10, '#D9B77E'], [35, '#EEDDB0'], [55, '#E6EFCF'], [70, '#B9DDA6'], [82, '#7FC08A'], [92, '#4F9E9C'], [100, '#3D6E91'],
];
/** Thermal quality (planning view, m/s) → colour, as on the map. */
const QUALITY_STOPS: [number, string][] = [[1.0, '#FFF1A8'], [1.6, '#FDB54E'], [2.2, '#E4570B']];

function hex(c: string) {
  const n = parseInt(c.slice(1), 16);
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
}

function scale(stops: [number, string][], v: number) {
  if (v <= stops[0][0]) return stops[0][1];
  for (let i = 1; i < stops.length; i++) {
    const [v1, c1] = stops[i];
    if (v <= v1) {
      const [v0, c0] = stops[i - 1];
      const t = (v - v0) / (v1 - v0);
      const a = hex(c0), b = hex(c1);
      return `rgb(${a.map((x, k) => Math.round(x + (b[k] - x) * t)).join(',')})`;
    }
  }
  return stops[stops.length - 1][1];
}

function qualityColor(q: number | null) {
  if (q == null || q < QUALITY_STOPS[0][0]) return '#D5D9DE';
  let c = QUALITY_STOPS[0][1];
  for (const [v, col] of QUALITY_STOPS) if (q >= v) c = col;
  return c;
}

// ---- profile interpolation ----

/** The profile with the lapse rate (K/km, between neighbouring levels with temperature) added. */
interface Profile extends MeteogramLevels {
  lapse: (number | null)[];
  ground: number;
}

function withLapse(h: MeteogramHour): Profile {
  const { z, t } = h.levels;
  const lapse = z.map((_, k) => {
    // centred difference where possible
    const a = k > 0 && t[k - 1] != null ? k - 1 : k;
    const b = k < z.length - 1 && t[k + 1] != null ? k + 1 : k;
    if (a === b || t[a] == null || t[b] == null) return null;
    return (-(t[b]! - t[a]!) / (z[b] - z[a])) * 1000;
  });
  return { ...h.levels, lapse, ground: h.modelTerrain ?? h.terrain ?? 0 };
}

/** Value of a profile at a height: linear between levels, the lowest level down to the ground, null above / below. */
function at(p: Profile, key: Key, z: number): number | null {
  const zs = p.z;
  const vs = p[key];
  if (zs.length === 0 || z < p.ground) return null;
  if (z <= zs[0]) return vs[0];
  for (let k = 0; k < zs.length - 1; k++) {
    if (z <= zs[k + 1]) {
      const a = vs[k], b = vs[k + 1];
      if (a == null || b == null) return a ?? b;
      return a + ((b - a) * (z - zs[k])) / (zs[k + 1] - zs[k]);
    }
  }
  return null;
}

// ---- marching squares: isolines of a regular grid (rows = heights, columns = times) ----

function isolines(grid: (number | null)[][], xs: number[], ys: number[], level: number) {
  const segs: [number, number, number, number][] = [];
  for (let r = 0; r < ys.length - 1; r++)
    for (let c = 0; c < xs.length - 1; c++) {
      const v = [grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]];
      if (v.some((x) => x == null)) continue;
      const [a, b, cc, d] = v as number[];
      const px = [xs[c], xs[c + 1], xs[c + 1], xs[c]];
      const py = [ys[r], ys[r], ys[r + 1], ys[r + 1]];
      const vals = [a, b, cc, d];
      const pts: [number, number][] = [];
      for (let e = 0; e < 4; e++) {
        const i = e, j = (e + 1) % 4;
        const vi = vals[i], vj = vals[j];
        if ((vi < level) !== (vj < level)) {
          const t = (level - vi) / (vj - vi);
          pts.push([px[i] + (px[j] - px[i]) * t, py[i] + (py[j] - py[i]) * t]);
        }
      }
      if (pts.length === 2) segs.push([pts[0][0], pts[0][1], pts[1][0], pts[1][1]]);
      else if (pts.length === 4) {
        segs.push([pts[0][0], pts[0][1], pts[1][0], pts[1][1]]);
        segs.push([pts[2][0], pts[2][1], pts[3][0], pts[3][1]]);
      }
    }
  return segs;
}

// ---- wind barb (knots: pennant 50, line 10, half line 5); u, v towards true east / north ----

function barbPath(x: number, y: number, u: number, v: number, len = 19) {
  const kt = Math.hypot(u, v) * 1.94384;
  if (kt < 2.5) return { calm: true, d: '' };
  // shaft towards where the wind comes from (screen y points down)
  const s = Math.hypot(u, v);
  const dx = -u / s, dy = v / s;
  // feathers on the right of the shaft looking upwind (northern hemisphere)
  const px = -dy, py = dx;
  const ex = x + dx * len, ey = y + dy * len;
  let d = `M${x.toFixed(1)},${y.toFixed(1)}L${ex.toFixed(1)},${ey.toFixed(1)}`;
  let rest = Math.round(kt / 5) * 5;
  let pos = 0;
  const step = 3.6, fl = 8;
  const pt = (o: number) => [ex - dx * o, ey - dy * o];
  while (rest >= 50) {
    const [ax, ay] = pt(pos), [bx, by] = pt(pos + step * 1.4);
    d += `M${ax.toFixed(1)},${ay.toFixed(1)}L${(ax + px * fl).toFixed(1)},${(ay + py * fl).toFixed(1)}L${bx.toFixed(1)},${by.toFixed(1)}Z`;
    pos += step * 1.4 + 1;
    rest -= 50;
  }
  while (rest >= 10) {
    const [ax, ay] = pt(pos);
    d += `M${ax.toFixed(1)},${ay.toFixed(1)}l${(px * fl + dx * 2.5).toFixed(1)},${(py * fl + dy * 2.5).toFixed(1)}`;
    pos += step;
    rest -= 10;
  }
  if (rest >= 5) {
    if (pos === 0) pos = step; // a lone half line is set off from the end
    const [ax, ay] = pt(pos);
    d += `M${ax.toFixed(1)},${ay.toFixed(1)}l${(px * fl * 0.5 + dx * 1.25).toFixed(1)},${(py * fl * 0.5 + dy * 1.25).toFixed(1)}`;
  }
  return { calm: false, d };
}

/** "25 km/h z 270°" from u, v (true east / north). */
export function windText(u: number, v: number) {
  const kmh = Math.hypot(u, v) * 3.6;
  if (kmh < 2) return 'bezvětří';
  const from = (Math.round((Math.atan2(-u, -v) * 180) / Math.PI / 10) * 10 + 360) % 360;
  return `${kmh.toFixed(0)} km/h z ${String(from).padStart(3, '0')}°`;
}

const fmt = (v: number | null | undefined, digits = 0) => (v == null ? '–' : v.toFixed(digits).replace('.', ','));

// ---- the chart ----

interface Panel {
  id: string;
  label: string;
  top: number;
  height: number;
  /** height range (m AMSL) of profile panels */
  z0?: number;
  z1?: number;
}

export default function Meteogram({ data }: { data: MeteogramData }) {
  const hours = data.hours;
  const h0 = hours[0]?.hour ?? 8;
  const h1 = hours[hours.length - 1]?.hour ?? 19;
  const cw = PW / (h1 - h0 + 1);
  const xOf = (hour: number) => ML + (hour - h0 + 0.5) * cw;
  const profiles = useMemo(() => hours.map(withLapse), [hours]);
  const elevation = data.elevationM ?? profiles[0]?.ground ?? 0;

  // value at a fractional hour: linear in time between the forecast hours
  const value = (key: Key, hour: number, z: number) => {
    let i = 0;
    while (i < hours.length - 1 && hours[i + 1].hour <= hour) i++;
    const a = at(profiles[i], key, z);
    if (i === hours.length - 1 || hour <= hours[i].hour) return a;
    const b = at(profiles[i + 1], key, z);
    if (a == null || b == null) return a ?? b;
    const t = (hour - hours[i].hour) / (hours[i + 1].hour - hours[i].hour);
    return a + (b - a) * t;
  };

  // vertical range of the lower panels: from the ground to above the thermals (at least 3000 m)
  const minGround = Math.min(elevation, ...profiles.map((p) => p.ground));
  const maxCeil = Math.max(0, ...hours.map((h) => h.ceiling ?? 0));
  const zLow = Math.max(0, Math.floor((minGround - 100) / 500) * 500);
  const zHigh = Math.min(4500, Math.max(3000, Math.ceil((maxCeil + 700) / 500) * 500));
  const maxPrecip = Math.max(2, Math.ceil(Math.max(0, ...hours.map((h) => h.precip ?? 0))));

  const panels: Panel[] = [];
  let y = 6;
  const add = (p: Omit<Panel, 'top'>) => {
    panels.push({ ...p, top: y });
    y += p.height + GAP;
  };
  add({ id: 'clouds', label: 'oblačnost', height: 96, z0: 0, z1: 10000 }); // the whole troposphere: high clouds too
  add({ id: 'precip', label: 'srážky', height: 38 });
  add({ id: 'thermal', label: 'termika', height: 46 });
  add({ id: 'temp', label: 'teplota + stabilita', height: 180, z0: zLow, z1: zHigh });
  add({ id: 'wind', label: 'vítr + vlhkost', height: 180, z0: zLow, z1: zHigh });
  const H = y - GAP + AXIS;
  const P = Object.fromEntries(panels.map((p) => [p.id, p])) as Record<string, Panel>;
  const yOf = (p: Panel, z: number) => p.top + p.height * (1 - (z - p.z0!) / (p.z1! - p.z0!));

  // sample grid: 4 steps per hour, ~1/60 of the panel height
  const field = useMemo(() => {
    const steps = (h1 - h0 + 1) * 4;
    const ts = Array.from({ length: steps }, (_, s) => h0 - 0.5 + (s + 0.5) / 4);
    const make = (p: Panel, key: Key, rows: number) => {
      const zs = Array.from({ length: rows }, (_, r) => p.z0! + ((r + 0.5) * (p.z1! - p.z0!)) / rows);
      return { zs, grid: zs.map((z) => ts.map((t) => value(key, Math.min(h1, Math.max(h0, t)), z))) };
    };
    return {
      ts,
      clc: make(P.clouds, 'clc', 100),
      lapse: make(P.temp, 'lapse', 64),
      t: make(P.temp, 't', 64),
      rh: make(P.wind, 'rh', 64),
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [profiles, zLow, zHigh]);

  /** Coloured cells of a sampled field, neighbouring cells of the same colour merged into one rectangle. */
  const cells = (p: Panel, f: { zs: number[]; grid: (number | null)[][] }, color: (v: number) => string | null) => {
    const out: ReactElement[] = [];
    const dx = PW / field.ts.length;
    const dz = (p.z1! - p.z0!) / f.zs.length;
    f.zs.forEach((z, r) => {
      const yTop = yOf(p, z + dz / 2), hgt = (p.height / f.zs.length) + 0.4;
      let start = 0, cur: string | null = null;
      const flush = (end: number) => {
        if (cur) out.push(<rect key={`${p.id}${r}-${start}`} x={ML + start * dx} y={yTop} width={(end - start) * dx + 0.4} height={hgt} fill={cur} />);
      };
      f.grid[r].forEach((v, c) => {
        const col = v == null ? null : color(v);
        if (col !== cur) {
          flush(c);
          start = c;
          cur = col;
        }
      });
      flush(f.grid[r].length);
    });
    return out;
  };

  const grounds = (p: Panel) => {
    // model terrain (green) and the aerodrome elevation (dashed)
    const pts = hours.map((h, i) => `${xOf(h.hour)},${yOf(p, Math.max(p.z0!, profiles[i].ground))}`);
    const x0 = ML, x1 = ML + PW;
    const first = yOf(p, Math.max(p.z0!, profiles[0]?.ground ?? p.z0!));
    const last = yOf(p, Math.max(p.z0!, profiles[profiles.length - 1]?.ground ?? p.z0!));
    return (
      <g>
        <path d={`M${x0},${p.top + p.height}L${x0},${first}L${pts.join('L')}L${x1},${last}L${x1},${p.top + p.height}Z`} fill={GROUND} />
        {elevation >= p.z0! && (
          <line x1={x0} x2={x1} y1={yOf(p, elevation)} y2={yOf(p, elevation)} stroke="#2F4A1C" strokeWidth={1} strokeDasharray="5 4" />
        )}
      </g>
    );
  };

  const heightAxis = (p: Panel, step: number, light = false) => {
    const out: ReactElement[] = [];
    for (let z = Math.ceil(p.z0! / step) * step; z <= p.z1!; z += step) {
      const yy = yOf(p, z);
      out.push(
        <g key={`${p.id}-z${z}`}>
          <line x1={ML} x2={ML + PW} y1={yy} y2={yy} stroke={light ? GRID_LIGHT : GRID} strokeWidth={0.6} />
          <text x={ML - 4} y={yy + 3.5} textAnchor="end" fontSize={10} fill="#333">{z}</text>
        </g>,
      );
    }
    return out;
  };

  const hourGrid = (p: Panel, light = false) =>
    hours.map((h) => (
      <line key={`${p.id}-h${h.hour}`} x1={xOf(h.hour)} x2={xOf(h.hour)} y1={p.top} y2={p.top + p.height}
        stroke={light ? GRID_LIGHT : GRID} strokeWidth={0.6} strokeDasharray="2 3" />
    ));

  const frame = (p: Panel) => (
    <g key={`${p.id}-frame`}>
      <rect x={ML} y={p.top} width={PW} height={p.height} fill="none" stroke="#333" strokeWidth={0.8} />
      <text transform={`translate(${ML + PW + 18},${p.top + p.height / 2}) rotate(-90)`} textAnchor="middle" fontSize={11} fill="#333">{p.label}</text>
    </g>
  );

  // isotherms every 2 °C, 0 °C emphasised; label at the right end of each
  const isotherms = useMemo(() => {
    const p = P.temp;
    const xs = field.ts.map((t) => ML + (t - h0 + 0.5) * cw);
    const ys = field.t.zs.map((z) => yOf(p, z));
    const vals = field.t.grid.flat().filter((v): v is number => v != null);
    if (vals.length === 0) return [];
    const lo = Math.floor(Math.min(...vals) / 2) * 2, hi = Math.ceil(Math.max(...vals) / 2) * 2;
    const out: { level: number; d: string; label: [number, number] | null }[] = [];
    for (let level = lo; level <= hi; level += 2) {
      const segs = isolines(field.t.grid, xs, ys, level);
      if (segs.length === 0) continue;
      let label: [number, number] | null = null;
      for (const [ax, ay, bx, by] of segs) {
        const [x, yy] = ax > bx ? [ax, ay] : [bx, by];
        if (!label || x > label[0]) label = [x, yy];
      }
      out.push({ level, d: segs.map(([ax, ay, bx, by]) => `M${ax.toFixed(1)},${ay.toFixed(1)}L${bx.toFixed(1)},${by.toFixed(1)}`).join(''), label });
    }
    return out;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [field]);

  // wind barbs every 500 m at each hour (closer they overlap: a barb with feathers is ~25 px tall)
  const barbs = useMemo(() => {
    const p = P.wind;
    const out: { x: number; y: number; d: string; calm: boolean }[] = [];
    hours.forEach((h, i) => {
      const prof = profiles[i];
      for (let z = Math.ceil((Math.max(p.z0!, prof.ground) + 150) / 500) * 500; z <= p.z1! - 150; z += 500) {
        const u = at(prof, 'u', z), v = at(prof, 'v', z);
        if (u == null || v == null) continue;
        const x = xOf(h.hour), yy = yOf(p, z);
        out.push({ x, y: yy, ...barbPath(x, yy, u, v) });
      }
    });
    return out;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [profiles, zLow, zHigh]);

  // ---- pointer readout ----
  const [legend, setLegend] = useState(false);
  const [hover, setHover] = useState<{ i: number; panel: Panel | null; z: number | null } | null>(null);
  const onMove = (e: MouseEvent<SVGSVGElement>) => {
    const svg = e.currentTarget;
    const pt = svg.createSVGPoint();
    pt.x = e.clientX;
    pt.y = e.clientY;
    const m = svg.getScreenCTM();
    if (!m) return;
    const q = pt.matrixTransform(m.inverse());
    if (q.x < ML || q.x > ML + PW) return setHover(null);
    const hour = h0 - 0.5 + (q.x - ML) / cw;
    let i = 0;
    hours.forEach((h, k) => {
      if (Math.abs(h.hour - hour) < Math.abs(hours[i].hour - hour)) i = k;
    });
    const panel = panels.find((p) => q.y >= p.top && q.y <= p.top + p.height) ?? null;
    const z = panel?.z0 != null ? panel.z0 + ((panel.top + panel.height - q.y) / panel.height) * (panel.z1! - panel.z0) : null;
    setHover({ i, panel, z });
  };

  const readout = (() => {
    if (!hover) return null;
    const h = hours[hover.i];
    const prof = profiles[hover.i];
    const lines: string[] = [];
    const head = [`${String(h.hour).padStart(2, '0')}:00`, `${h.model} běh ${new Date(h.runUtc).getUTCDate()}. ${String(new Date(h.runUtc).getUTCHours()).padStart(2, '0')} UTC`];
    if (h.t2m != null) head.push(`2 m: ${fmt(h.t2m, 1)} °C, rosný bod ${fmt(h.td2m, 1)} °C`);
    if (h.u10 != null && h.v10 != null) head.push(`vítr 10 m ${windText(h.u10, h.v10)}`);
    lines.push(head.join(' · '));
    const th: string[] = [];
    if (h.wStar != null && h.ceiling != null && (h.quality ?? 0) >= 1) {
      th.push(`W* ${fmt(h.wStar, 1)} m/s, stoupání ~${fmt(h.climb, 1)} m/s`);
      th.push(h.cloudBase != null ? `Cu základna ${fmt(h.cloudBase)} m` : `bezoblačná termika do ${fmt(h.ceiling)} m`);
      if (h.cumulusCover != null && h.cloudBase != null) th.push(`Cu ~${Math.round(h.cumulusCover * 8)}/8`);
    } else if (h.wStar != null && h.wStar >= 0.05) {
      // the bar shows W* also when it is too weak to fly: say why it does not count
      th.push(`W* ${fmt(h.wStar, 1)} m/s – pod prahem použitelné termiky (kvalita ≥ 1 m/s${(h.quality ?? 0) < h.wStar - 0.05 ? ' po srážce za nízký dostup, závětří, rozlití' : ''})`);
      if (h.cloudBase != null) th.push(`Cu základna ${fmt(h.cloudBase)} m`);
    } else th.push('bez termiky');
    if ((h.overdevelopment ?? 0) >= 0.3) th.push(`přerůstání ${fmt((h.overdevelopment ?? 0) * 100)} %`);
    th.push(`srážky ${fmt(h.precip, 1)} mm/h${(h.thunder ?? 0) > 0 ? ', bouřka' : (h.shower ?? 0) > 0.05 ? ', přeháňky' : ''}`);
    th.push(`oblačnost N/S/V ${fmt(h.cloudLow)}/${fmt(h.cloudMid)}/${fmt(h.cloudHigh)} %`);
    lines.push(th.join(' · '));
    if (hover.z != null) {
      const z = hover.z;
      const parts = [`${Math.round(z / 10) * 10} m n. m.`];
      if (z < prof.ground) parts.push('pod terénem modelu');
      else {
        const t = at(prof, 't', z), rh = at(prof, 'rh', z), clc = at(prof, 'clc', z), u = at(prof, 'u', z), v = at(prof, 'v', z), g = at(prof, 'lapse', z);
        if (t != null) parts.push(`${fmt(t, 1)} °C`);
        if (g != null) parts.push(`gradient ${fmt(g / 10, 2)} °C/100 m`);
        if (rh != null) parts.push(`vlhkost ${fmt(rh)} %`);
        if (u != null && v != null) parts.push(`vítr ${windText(u, v)}`);
        if (clc != null) parts.push(`oblačnost ${fmt(clc)} %`);
      }
      lines.push(parts.join(' · '));
    }
    return lines;
  })();

  const pc = P.clouds, pp = P.precip, pt = P.thermal, ptemp = P.temp, pw = P.wind;
  const barW = cw * 0.55;

  return (
    <Box>
      {/* as wide as the dialog, but never taller than the window leaves for it (dialog title, readout) – no scrolling */}
      <svg viewBox={`0 0 ${W} ${H}`} width="100%"
        style={{ display: 'block', fontFamily: 'inherit', userSelect: 'none', maxHeight: 'max(400px, calc(100dvh - 300px))' }}
        onMouseMove={onMove} onMouseLeave={() => setHover(null)} role="img" aria-label={`Meteogram ${data.icao}`}>
        <defs>
          {panels.map((p) => (
            <clipPath key={p.id} id={`mg-clip-${p.id}`}>
              <rect x={ML} y={p.top} width={PW} height={p.height} />
            </clipPath>
          ))}
        </defs>

        {/* cloud cover by height */}
        <g clipPath="url(#mg-clip-clouds)">
          <rect x={ML} y={pc.top} width={PW} height={pc.height} fill={CLOUD_SKY} />
          {data.profiles && cells(pc, field.clc, (v) => (v < 5 ? null : `rgba(255,255,255,${(Math.round(Math.min(100, v) / 10) / 10).toFixed(1)})`))}
          {grounds(pc)}
          {hourGrid(pc, true)}
          {hours.map((h) => h.cloudBase != null && (
            <path key={`cb${h.hour}`} d={cloudGlyph(xOf(h.hour), yOf(pc, h.cloudBase), 0.7)} fill="#fff" stroke="#E4570B" strokeWidth={1.2} />
          ))}
        </g>
        {heightAxis(pc, 2000)}
        {!data.profiles && <text x={ML + PW / 2} y={pc.top + pc.height / 2} textAnchor="middle" fontSize={12} fill="#fff">profil bude k dispozici po příští aktualizaci předpovědi</text>}
        {frame(pc)}

        {/* precipitation */}
        {hourGrid(pp)}
        {[0, maxPrecip / 2, maxPrecip].map((v) => (
          <g key={`pr${v}`}>
            <line x1={ML} x2={ML + PW} y1={pp.top + pp.height * (1 - v / maxPrecip)} y2={pp.top + pp.height * (1 - v / maxPrecip)} stroke={GRID} strokeWidth={0.6} />
            <text x={ML - 4} y={pp.top + pp.height * (1 - v / maxPrecip) + 3.5} textAnchor="end" fontSize={10} fill="#333">{v}</text>
          </g>
        ))}
        <text transform={`translate(${12},${pp.top + pp.height / 2}) rotate(-90)`} textAnchor="middle" fontSize={9} fill="#555">mm/h</text>
        {hours.map((h) => {
          const total = Math.min(maxPrecip, h.precip ?? 0), shower = Math.min(total, h.shower ?? 0);
          const x = xOf(h.hour) - barW / 2, yb = pp.top + pp.height;
          return (
            <g key={`p${h.hour}`}>
              {total > 0.02 && <rect x={x} y={yb - (total / maxPrecip) * pp.height} width={barW} height={(total / maxPrecip) * pp.height} fill="#4A8BD6" />}
              {shower > 0.02 && <rect x={x} y={yb - (shower / maxPrecip) * pp.height} width={barW} height={(shower / maxPrecip) * pp.height} fill="#1E4E9C" />}
              {(h.thunder ?? 0) > 0 && <text x={xOf(h.hour)} y={pp.top + 14} textAnchor="middle" fontSize={13} fill="#C62828">⚡</text>}
            </g>
          );
        })}
        {frame(pp)}

        {/* thermals: W* as bars coloured by the thermal quality of the planning view */}
        {hourGrid(pt)}
        {[0, 1, 2, 3, 4].map((v) => (
          <g key={`w${v}`}>
            {/* 1 m/s = threshold of usable thermals (weak thermals in the planning view): dashed */}
            <line x1={ML} x2={ML + PW} y1={pt.top + pt.height * (1 - v / 4)} y2={pt.top + pt.height * (1 - v / 4)}
              stroke={v === 1 ? '#8A6D3B' : GRID} strokeWidth={v === 1 ? 1 : 0.6} strokeDasharray={v === 1 ? '5 3' : undefined} />
            {v % 2 === 0 && <text x={ML - 4} y={pt.top + pt.height * (1 - v / 4) + 3.5} textAnchor="end" fontSize={10} fill="#333">{v}</text>}
          </g>
        ))}
        <text transform={`translate(${12},${pt.top + pt.height / 2}) rotate(-90)`} textAnchor="middle" fontSize={9} fill="#555">W* m/s</text>
        {hours.map((h) => {
          const w = Math.min(4, Math.max(0, h.wStar ?? 0));
          if (w < 0.05) return null;
          const yTop = pt.top + pt.height * (1 - w / 4);
          return (
            <g key={`t${h.hour}`}>
              <rect x={xOf(h.hour) - barW / 2} y={yTop} width={barW} height={pt.top + pt.height - yTop} fill={qualityColor(h.quality)} stroke="#8A6D3B" strokeWidth={0.5} />
              <text x={xOf(h.hour)} y={Math.max(pt.top + 10, yTop - 2)} textAnchor="middle" fontSize={10} fill="#333">{fmt(h.wStar, 1)}</text>
            </g>
          );
        })}
        {frame(pt)}

        {/* temperature, stability, thermal ceiling */}
        <g clipPath="url(#mg-clip-temp)">
          <rect x={ML} y={ptemp.top} width={PW} height={ptemp.height} fill="#EEF1F4" />
          {cells(ptemp, field.lapse, (v) => scale(LAPSE_STOPS, Math.round(v * 2) / 2))}
          {isotherms.map((iso) => (
            <path key={`iso${iso.level}`} d={iso.d} fill="none" stroke={iso.level === 0 ? '#1F4FD1' : '#6B4A3A'} strokeWidth={iso.level === 0 ? 2 : 0.8}
              strokeOpacity={iso.level === 0 ? 1 : 0.75} />
          ))}
          {grounds(ptemp)}
          {hourGrid(ptemp)}
          {/* usable thermal height: line; cumulus base: cloud */}
          <path d={ceilingPath(hours, xOf, (z) => yOf(ptemp, z))} fill="none" stroke="#B23C00" strokeWidth={2.4} strokeLinejoin="round" />
          {hours.map((h) => h.ceiling != null && (
            h.cloudBase != null
              ? <path key={`cu${h.hour}`} d={cloudGlyph(xOf(h.hour), yOf(ptemp, h.cloudBase), 1)} fill="#fff" stroke="#B23C00" strokeWidth={1.2} />
              : <circle key={`cu${h.hour}`} cx={xOf(h.hour)} cy={yOf(ptemp, h.ceiling)} r={3.2} fill="#1E6FD9" stroke="#fff" strokeWidth={1} />
          ))}
          {isotherms.map((iso) => iso.label && (
            <text key={`isol${iso.level}`} x={Math.min(ML + PW - 4, iso.label[0])} y={iso.label[1] - 2} textAnchor="end" fontSize={9.5}
              fill={iso.level === 0 ? '#1F4FD1' : '#4A3226'} fontWeight={iso.level === 0 ? 700 : 400}>{iso.level} °C</text>
          ))}
        </g>
        {heightAxis(ptemp, 500)}
        {frame(ptemp)}

        {/* wind barbs over relative humidity */}
        <g clipPath="url(#mg-clip-wind)">
          <rect x={ML} y={pw.top} width={PW} height={pw.height} fill="#EEF1F4" />
          {cells(pw, field.rh, (v) => scale(RH_STOPS, Math.round(v / 2.5) * 2.5))}
          {grounds(pw)}
          {hourGrid(pw)}
          {barbs.map((b, k) => (b.calm
            ? <circle key={`b${k}`} cx={b.x} cy={b.y} r={2.6} fill="none" stroke="#111" strokeWidth={1} />
            : <path key={`b${k}`} d={b.d} fill="#111" stroke="#111" strokeWidth={1.1} strokeLinecap="round" />))}
        </g>
        {heightAxis(pw, 500)}
        {frame(pw)}

        {/* hours */}
        {hours.map((h) => (
          <text key={`hl${h.hour}`} x={xOf(h.hour)} y={pw.top + pw.height + 13} textAnchor="middle" fontSize={10.5} fill="#333">
            {String(h.hour).padStart(2, '0')}:00
          </text>
        ))}
        <text x={ML - 4} y={pw.top + pw.height + 13} textAnchor="end" fontSize={9} fill="#555">m n. m.</text>

        {hover && (
          <g pointerEvents="none">
            <line x1={xOf(hours[hover.i].hour)} x2={xOf(hours[hover.i].hour)} y1={panels[0].top} y2={pw.top + pw.height} stroke="#000" strokeOpacity={0.5} strokeWidth={1} />
            {hover.panel?.z0 != null && hover.z != null && (
              <line x1={ML} x2={ML + PW} y1={yOf(hover.panel, hover.z)} y2={yOf(hover.panel, hover.z)} stroke="#000" strokeOpacity={0.35} strokeDasharray="3 3" />
            )}
          </g>
        )}
      </svg>

      {/* fixed height of three lines, no wrapping: the dialog must not change its size while the pointer moves */}
      <Box sx={{ height: 66, overflow: 'hidden', px: 1, py: 0.5, bgcolor: '#F6F7F9', borderRadius: 1, mt: 0.5, position: 'relative', pr: 12 }}>
        <Button size="small" onClick={() => setLegend((v) => !v)} sx={{ position: 'absolute', right: 4, top: 4, textTransform: 'none' }}
          endIcon={legend ? <ExpandLessIcon /> : <ExpandMoreIcon />}>
          Legenda
        </Button>
        {readout
          ? readout.map((l, k) => <Typography key={k} variant="body2" noWrap title={l} sx={{ fontVariantNumeric: 'tabular-nums', lineHeight: '19px' }}>{l}</Typography>)
          : <Typography variant="body2" color="text.secondary">Najeďte myší na meteogram pro hodnoty v dané hodině a výšce.</Typography>}
      </Box>
      <Collapse in={legend}><Legend /></Collapse>
    </Box>
  );
}

/** Small cumulus outline centred on its base at (x, y). */
function cloudGlyph(x: number, y: number, s: number) {
  const k = (v: number) => (v * s).toFixed(1);
  return `M${x - 11 * s},${y}` +
    `a${k(4)},${k(4)} 0 0 1 ${k(4)},${k(-6)}` +
    `a${k(5.5)},${k(5.5)} 0 0 1 ${k(9)},${k(-3)}` +
    `a${k(5)},${k(5)} 0 0 1 ${k(8)},${k(3)}` +
    `a${k(4)},${k(4)} 0 0 1 ${k(1)},${k(6)}Z`;
}

/** Polyline of the usable thermal height, broken where there are no thermals. */
function ceilingPath(hours: MeteogramHour[], xOf: (h: number) => number, yOf: (z: number) => number) {
  let d = '', pen = false;
  for (const h of hours) {
    if (h.ceiling == null || (h.quality ?? 0) < 1) {
      pen = false;
      continue;
    }
    d += `${pen ? 'L' : 'M'}${xOf(h.hour).toFixed(1)},${yOf(h.ceiling).toFixed(1)}`;
    pen = true;
  }
  return d;
}

function Swatches({ stops, labels }: { stops: [number, string][]; labels: string[] }) {
  return (
    <Box sx={{ display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: 0.25 }}>
      {labels.map((l, k) => (
        <Box key={l} sx={{ display: 'flex', alignItems: 'center', mr: 1 }}>
          <Box sx={{ width: 14, height: 10, bgcolor: stops[Math.min(k, stops.length - 1)][1], border: '1px solid rgba(0,0,0,0.25)', mr: 0.5 }} />
          <Typography variant="caption">{l}</Typography>
        </Box>
      ))}
    </Box>
  );
}

function Legend() {
  return (
    <Box sx={{ mt: 1, display: 'grid', gap: 0.5, gridTemplateColumns: { xs: '1fr', md: 'auto 1fr' }, columnGap: 2, alignItems: 'center' }}>
      <Typography variant="caption" sx={{ fontWeight: 600 }}>Stabilita (gradient)</Typography>
      <Swatches stops={LAPSE_STOPS} labels={['inverze', 'stabilní', '0,3 °C/100 m', '0,5', '0,65', '0,8', '0,93', '≥ 1 (suchoadiabatický)']} />
      <Typography variant="caption" sx={{ fontWeight: 600 }}>Relativní vlhkost</Typography>
      <Swatches stops={RH_STOPS} labels={['10 %', '35 %', '55 %', '70 %', '82 %', '92 %', '100 %']} />
      <Typography variant="caption" sx={{ fontWeight: 600 }}>Termika</Typography>
      <Typography variant="caption">
        sloupce W* barvou kvality jako v Plánování letu, šedě pod prahem použitelné termiky (čárkovaně 1 m/s) · <span style={{ color: '#B23C00', fontWeight: 700 }}>━</span> použitelná výška termiky,
        ☁ základna Cu, <span style={{ color: '#1E6FD9' }}>●</span> bezoblačná termika · přerušovaně nadmořská výška letiště, zeleně terén modelu (5 km)
      </Typography>
      <Typography variant="caption" sx={{ fontWeight: 600 }}>Vítr</Typography>
      <Typography variant="caption">praporek: čárka 10 kt (≈ 18 km/h), půlčárka 5 kt, trojúhelník 50 kt; ○ bezvětří · izotermy po 2 °C, <span style={{ color: '#1F4FD1', fontWeight: 700 }}>0 °C</span></Typography>
    </Box>
  );
}
