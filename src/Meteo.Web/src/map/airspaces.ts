// Airspaces from the OpenAir file of the administration: outlines in the colours of the file, their state at the
// selected hour and a description of the airspaces under the cursor.
//  - permanent (CTR, TMA, P, R, D, national parks, RMZ/ATZ, drop zones): always active
//  - AMC-managed TRA/TSA: active only when the AUP/UUP of ŘLP activates them for that hour
//  Active airspaces get a light transparent fill of their colour.
//  - gliding sectors (TRA GA) and paragliding zones: no restriction, drawn dashed as before
import type { Feature, FeatureCollection } from 'geojson';
import { activeAt, plannedAreas, type AupActivation, type AupDay } from '../api/aup';

export type AirspaceState = 'permanent' | 'active' | 'inactive' | 'unknown' | 'neutral';

export interface AirspaceProps {
  name: string;
  category: string;
  color: string;
  lower: string;
  upper: string;
  frequency?: string;
  station?: string;
  dashed: boolean;
  prohibited: boolean;
  /** Added in the browser for the selected hour. */
  state?: AirspaceState;
  /** Light fill of an active airspace. */
  fill?: boolean;
  /** AUP activations covering the selected hour (JSON – MapLibre keeps only plain values in properties). */
  activations?: string;
}

const NEUTRAL = new Set(['TRA (plachtaři)', 'plachtařský sektor', 'paragliding']);

/** "LKTSA2A ČÁSLAV" → "TSA2A": the designator used by the AUP. */
function designator(name: string) {
  return (name.split(/\s+/)[0] ?? '').toUpperCase().replace(/^LK/, '');
}

const isAmcManaged = (key: string, planned: Set<string>) => /^(TRA|TSA)\d/.test(key) || planned.has(key);

/** Copies the airspaces with their state at the moment <paramref name="t"/> (UTC). */
export function withState(fc: FeatureCollection | null | undefined, plans: AupDay[] | undefined, t: Date | null): FeatureCollection | null {
  if (!fc) return null;
  const active = t ? activeAt(plans, t) : null;
  const planned = plannedAreas(plans);
  return {
    type: 'FeatureCollection',
    features: fc.features.map((f): Feature => {
      const p = f.properties as AirspaceProps;
      const key = designator(p.name);
      let state: AirspaceState;
      let activations: AupActivation[] = [];
      if (NEUTRAL.has(p.category)) state = 'neutral';
      else if (!isAmcManaged(key, planned)) state = 'permanent';
      else if (!active) state = 'unknown';
      else {
        activations = active.get(key) ?? [];
        state = activations.length > 0 ? 'active' : 'inactive';
      }
      return {
        ...f,
        properties: {
          ...p,
          state,
          fill: state === 'active' || state === 'permanent',
          activations: activations.length ? JSON.stringify(activations) : undefined,
        },
      };
    }),
  };
}

const localTime = new Intl.DateTimeFormat('cs-CZ', { timeZone: 'Europe/Prague', hour: '2-digit', minute: '2-digit' });

function describeState(a: AirspaceProps) {
  switch (a.state) {
    case 'active': {
      const list = (a.activations ? JSON.parse(a.activations) : []) as (Omit<AupActivation, 'fromUtc' | 'toUtc'> & { fromUtc: string; toUtc: string })[];
      return list
        .map((x) => `AKTIVNÍ ${localTime.format(new Date(x.fromUtc))}–${localTime.format(new Date(x.toUtc))} · ${x.lower} – ${x.upper} · ${x.unit}`)
        .join(' · ');
    }
    case 'inactive': return 'neaktivní (AUP)';
    case 'unknown': return 'AUP pro tuto dobu není';
    case 'permanent': return 'aktivní stále';
    default: return null;
  }
}

/** One line per airspace under the cursor, the lowest first. */
export function describeAirspaces(list: AirspaceProps[]) {
  return list
    .map((a) => {
      const parts = [`▱ ${a.name}`, a.category];
      const state = describeState(a);
      if (state) parts.push(state);
      if (a.state !== 'active') parts.push(`${a.lower} – ${a.upper}`);
      if (a.frequency && !a.name.includes(a.frequency)) parts.push(a.frequency);
      return parts.join(' · ');
    })
    .join('\n');
}

/** UTC instant of a local hour (Europe/Prague) on a date "yyyy-mm-dd". */
export function pragueToUtc(date: string, hour: number) {
  const [y, m, d] = date.split('-').map(Number);
  const guess = Date.UTC(y, m - 1, d, hour);
  // offset of Prague at that instant (twice: the first guess may be on the other side of a DST change)
  const offset = (t: number) => {
    const p = Object.fromEntries(
      new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/Prague', hourCycle: 'h23', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
        .formatToParts(new Date(t)).map((x) => [x.type, x.value]),
    );
    return Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute) - t;
  };
  let t = guess - offset(guess);
  t = guess - offset(t);
  return new Date(t);
}
