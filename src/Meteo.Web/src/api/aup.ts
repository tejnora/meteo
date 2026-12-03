// Airspace Use Plan (AUP) and its updates (UUP) of ŘLP ČR, loaded by the browser straight from aup.rlp.cz (the pages
// allow any origin). One AUP covers 06:00–06:00 UTC; the index lists the valid one with its UUPs and the next day's AUP.
// Section C (areas managed by the AMC: TRA/TSA) gives the state of the airspaces of the map – areas not managed by the
// AMC are active as published in AIP. Section F lists temporary areas and warnings from NOTAMs (without a position).
import { useQuery } from '@tanstack/react-query';

const BASE = 'https://aup.rlp.cz/';

/** One activation: an area, its vertical limits and the time it is active (UTC). */
export interface AupActivation {
  /** Designator as in the AUP, e.g. "TSA2A", "TRA10". */
  area: string;
  lower: string;
  upper: string;
  fromUtc: Date;
  toUtc: Date;
  unit: string;
  info: string;
}

/** A temporary restriction or warning of section F, published by a NOTAM (the AUP gives no coordinates). */
export interface AupNotice {
  notam: string;
  lower: string;
  upper: string;
  fromUtc: Date;
  toUtc: Date;
  /** Place, e.g. "NADLESI", "LKPJ". */
  place: string;
  /** Activity code, e.g. "PJE", "OAT", "WRNG". */
  activity: string;
}

/** The plan of one AUP day after applying its UUPs. */
export interface AupDay {
  /** Start of the plan (06:00 UTC). */
  fromUtc: Date;
  toUtc: Date;
  activations: AupActivation[];
  /** Section F: temporary areas and warnings from NOTAMs. */
  notices: AupNotice[];
  /** Number of updates (UUP) applied. */
  updates: number;
}

/** A row of section C, or of section F with the NOTAM in "area", the place in "unit" and the activity in "info". */
interface Row { no: string; area: string; lower: string; upper: string; from: string; to: string; unit: string; info: string }

async function fetchText(url: string, signal?: AbortSignal) {
  const r = await fetch(url, { signal, cache: 'no-cache' });
  if (!r.ok) throw new Error(`${url}: ${r.status}`);
  return r.text();
}

/** "02.12.2026 06:00" (UTC) → Date. */
function parseUtc(s: string) {
  const m = /(\d{2})\.(\d{2})\.(\d{4})\s+(\d{2}):(\d{2})/.exec(s);
  return m ? new Date(Date.UTC(+m[3], +m[2] - 1, +m[1], +m[4], +m[5])) : null;
}

/** Rows of one section ("C/", "F/" …) of an AUP / UUP page. */
function section(doc: Document, letter: string): Row[] {
  const rows: Row[] = [];
  let current = '';
  for (const tr of Array.from(doc.querySelectorAll('tr'))) {
    const cells = Array.from(tr.querySelectorAll('td, th')).map((c) => (c.textContent ?? '').replace(/\s+/g, ' ').trim());
    const head = /^([A-F])\//.exec(cells[0] ?? '');
    if (head) { current = head[1]; continue; }
    if (current !== letter || cells.length < 8 || !/^\d+\.$/.test(cells[0])) continue;
    const [no, area, lower, upper, from, to, unit, info] = cells;
    rows.push({ no, area: area.toUpperCase(), lower, upper, from, to, unit, info });
  }
  return rows;
}

/** "HH:MM" of a plan starting at 06:00 UTC: times before 06:00 belong to the next calendar day. */
function timeIn(day: Date, hhmm: string) {
  const m = /(\d{1,2}):(\d{2})/.exec(hhmm);
  if (!m) return null;
  const t = new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), day.getUTCDate(), +m[1], +m[2]));
  if (t < day) t.setUTCDate(t.getUTCDate() + 1);
  return t;
}

/** Start and end of a row; an end at or before the start (e.g. "06:00", the end of the plan) is on the next day. */
function span(day: Date, from: string, to: string): [Date, Date] | null {
  const f = timeIn(day, from), t = timeIn(day, to);
  if (!f || !t) return null;
  if (t <= f) t.setUTCDate(t.getUTCDate() + 1);
  return [f, t];
}

async function loadPlans(signal?: AbortSignal): Promise<AupDay[]> {
  const index = new DOMParser().parseFromString(await fetchText(BASE, signal), 'text/html');
  // each AUP link is followed (in the next <dl>) by the links of its UUPs, oldest first
  const days: { aup: string; from: Date; to: Date; uups: string[] }[] = [];
  for (const a of Array.from(index.querySelectorAll('a[href]'))) {
    const href = a.getAttribute('href') ?? '';
    const text = a.parentElement?.textContent ?? '';
    const range = /od\s+(\d{2}\.\d{2}\.\d{4}\s+\d{2}:\d{2})\s+UTC\s+do\s+(\d{2}\.\d{2}\.\d{4}\s+\d{2}:\d{2})/i.exec(text);
    if (/data\/aup_\d{8}\.htm/i.test(href) && range) {
      const from = parseUtc(range[1]), to = parseUtc(range[2]);
      if (from && to) days.push({ aup: href, from, to, uups: [] });
    } else if (/data\/uup_/i.test(href) && days.length > 0) {
      days[days.length - 1].uups.push(href);
    }
  }

  return Promise.all(days.map(async (d) => {
    const pages = await Promise.all([d.aup, ...d.uups].map((h) => fetchText(new URL(h, BASE).href, signal)));
    // AUP rows by their number; an update replaces the row with the same number, "CNL" cancels it.
    // Section F by the NOTAM; an update lists only its changes (NIL = none).
    const rows = new Map<string, Row>();
    const notes = new Map<string, Row>();
    pages.forEach((html) => {
      const doc = new DOMParser().parseFromString(html, 'text/html');
      for (const r of section(doc, 'C')) {
        if (/CNL/i.test(r.info)) rows.delete(r.no);
        else rows.set(r.no, r);
      }
      for (const r of section(doc, 'F')) {
        if (/CNL/i.test(r.info)) notes.delete(r.area);
        else notes.set(r.area, r);
      }
    });
    const activations: AupActivation[] = [];
    for (const r of rows.values()) {
      const s = span(d.from, r.from, r.to);
      if (s) activations.push({ area: r.area, lower: r.lower, upper: r.upper, fromUtc: s[0], toUtc: s[1], unit: r.unit, info: r.info });
    }
    const notices: AupNotice[] = [];
    for (const r of notes.values()) {
      const s = span(d.from, r.from, r.to);
      if (s) notices.push({ notam: r.area, lower: r.lower, upper: r.upper, fromUtc: s[0], toUtc: s[1], place: r.unit, activity: r.info });
    }
    notices.sort((a, b) => +a.fromUtc - +b.fromUtc);
    return { fromUtc: d.from, toUtc: d.to, activations, notices, updates: d.uups.length };
  }));
}

/** Current and next AUP (with updates); refreshed every 10 minutes. */
export function useAirspaceUse() {
  return useQuery({
    queryKey: ['aup'],
    queryFn: ({ signal }) => loadPlans(signal),
    staleTime: 5 * 60_000,
    refetchInterval: 10 * 60_000,
    retry: 1,
  });
}

/** Activation state of the AMC-managed areas at a moment: null = no plan published (or loaded) for that time. */
export function activeAt(plans: AupDay[] | undefined, t: Date): Map<string, AupActivation[]> | null {
  const plan = plans?.find((p) => t >= p.fromUtc && t < p.toUtc);
  if (!plan) return null;
  const active = new Map<string, AupActivation[]>();
  for (const a of plan.activations)
    if (t >= a.fromUtc && t < a.toUtc) active.set(a.area, [...(active.get(a.area) ?? []), a]);
  return active;
}

/** Section F items (NOTAM areas and warnings) valid at a moment. */
export function noticesAt(plans: AupDay[] | undefined, t: Date | null): AupNotice[] {
  if (!t) return [];
  const plan = plans?.find((p) => t >= p.fromUtc && t < p.toUtc);
  return plan?.notices.filter((n) => t >= n.fromUtc && t < n.toUtc) ?? [];
}

/** Designators managed by the AMC in any loaded plan (beyond the TRA/TSA naming rule). */
export function plannedAreas(plans: AupDay[] | undefined) {
  return new Set((plans ?? []).flatMap((p) => p.activations.map((a) => a.area)));
}
