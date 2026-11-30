// Cloud symbols of the planning view, drawn as SVG with the same geometry as the WPF viewer (Map/MapView.cs) and
// handed to MapLibre as high-resolution icons (MapLibre draws point symbols only as images).

type Shape =
  | { t: 'e'; x: number; y: number; rx: number; ry: number }
  | { t: 'r'; x: number; y: number; w: number; h: number; r: number }
  | { t: 'p'; pts: [number, number][] };

interface Template {
  body: Shape[];
  fill: string; // CSS colour or gradient reference
  gradient?: [string, string]; // top → bottom
  outline: string;
  details?: string; // extra SVG drawn on top
}

const BOX = 40; // icon size in CSS pixels, centred on (0, 0)
const fmt = (n: number) => Number(n.toFixed(2));

const ell = (s: number, ...e: [number, number, number, number][]): Shape[] =>
  e.map(([x, y, rx, ry]) => ({ t: 'e', x: x * s, y: y * s, rx: rx * s, ry: ry * s }));
const rect = (x: number, y: number, w: number, h: number, r: number): Shape => ({ t: 'r', x, y, w, h, r });

function cumulus(cx: number, cy: number, s: number): Shape[] {
  const shapes = [
    ...ell(s, [-0.55, 0.1, 0.45, 0.4], [0.55, 0.12, 0.42, 0.38], [-0.05, -0.25, 0.55, 0.55]),
    rect(-0.95 * s, 0.05 * s, 1.9 * s, 0.45 * s, 0.2 * s),
  ];
  return shapes.map((sh) => (sh.t === 'e' ? { ...sh, x: sh.x + cx, y: sh.y + cy } : sh.t === 'r' ? { ...sh, x: sh.x + cx, y: sh.y + cy } : sh));
}

function shapeSvg(sh: Shape): string {
  switch (sh.t) {
    case 'e':
      return `<ellipse cx="${fmt(sh.x)}" cy="${fmt(sh.y)}" rx="${fmt(sh.rx)}" ry="${fmt(sh.ry)}"/>`;
    case 'r':
      return `<rect x="${fmt(sh.x)}" y="${fmt(sh.y)}" width="${fmt(sh.w)}" height="${fmt(sh.h)}" rx="${fmt(sh.r)}"/>`;
    case 'p':
      return `<polygon points="${sh.pts.map(([x, y]) => `${fmt(x)},${fmt(y)}`).join(' ')}"/>`;
  }
}

function bodyExtent(body: Shape[]): [number, number] {
  let top = Infinity;
  let bottom = -Infinity;
  for (const sh of body) {
    if (sh.t === 'e') {
      top = Math.min(top, sh.y - sh.ry);
      bottom = Math.max(bottom, sh.y + sh.ry);
    } else if (sh.t === 'r') {
      top = Math.min(top, sh.y);
      bottom = Math.max(bottom, sh.y + sh.h);
    } else for (const [, y] of sh.pts) (top = Math.min(top, y)), (bottom = Math.max(bottom, y));
  }
  return [top, bottom];
}

/**
 * The silhouette of overlapping shapes: white halo and outline strokes of all parts first, then all fills on top,
 * so only the outer contour of the union stays outlined (the WPF viewer unions the geometries).
 */
function templateSvg(t: Template, pxSize: number): string {
  const shapes = t.body.map(shapeSvg).join('');
  let defs = '';
  let fill = t.fill;
  if (t.gradient) {
    const [y1, y2] = bodyExtent(t.body);
    defs = `<defs><linearGradient id="g" gradientUnits="userSpaceOnUse" x1="0" y1="${fmt(y1)}" x2="0" y2="${fmt(y2)}">` +
      `<stop offset="0" stop-color="${t.gradient[0]}"/><stop offset="1" stop-color="${t.gradient[1]}"/></linearGradient></defs>`;
    fill = 'url(#g)';
  }
  const h = BOX / 2;
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${pxSize}" height="${pxSize}" viewBox="${-h} ${-h} ${BOX} ${BOX}">${defs}` +
    `<g fill="none" stroke="rgba(255,255,255,0.55)" stroke-width="4.3" stroke-linejoin="round">${shapes}</g>` +
    `<g fill="none" stroke="${t.outline}" stroke-width="2.4" stroke-linejoin="round">${shapes}</g>` +
    `<g fill="${fill}" stroke="none">${shapes}</g>` +
    (t.details ?? '') +
    '</svg>';
}

const CU_FILL = '#FFFFFF';
const CU_STROKE = '#5B6B7C';
const SC_STROKE = '#4A525B';
const CB_STROKE = '#1E232A';
const BLUE = '#1E6FD9';
const LIGHTNING = '#FFD400';

function cumulusTemplate(amount: number): Template {
  const groups: [number, number, number][][] = [
    [[0, 0, 0.85]],
    [[-4.5, 2, 0.75], [4.5, -2, 0.75]],
    [[-6.5, 3, 0.68], [6.5, 3, 0.68], [0, -3.5, 0.68]],
  ];
  return { body: groups[amount - 1].flatMap(([x, y, sc]) => cumulus(x, y, 9 * sc)), fill: CU_FILL, outline: CU_STROKE };
}

function stratocumulus(): Template {
  const s = 9;
  return {
    body: [
      ...ell(s, [-0.75, -0.3, 0.44, 0.4], [-0.02, -0.38, 0.46, 0.42], [0.72, -0.28, 0.42, 0.38],
        [-1.08, 0.05, 0.36, 0.3], [-0.36, 0.02, 0.38, 0.32], [0.36, 0.03, 0.38, 0.32], [1.08, 0.06, 0.34, 0.29]),
      rect(-1.38 * s, 0.05 * s, 2.76 * s, 0.36 * s, 0.16 * s),
    ],
    fill: '',
    gradient: ['#CFD5DC', '#848E9A'],
    outline: SC_STROKE,
  };
}

function congestus(): Template {
  const s = 11;
  return {
    body: [
      ...ell(s, [-0.72, 0.36, 0.38, 0.32], [0, 0.3, 0.48, 0.4], [0.72, 0.36, 0.38, 0.32],
        [-0.5, -0.08, 0.42, 0.42], [0.12, -0.18, 0.48, 0.46], [0.62, -0.02, 0.34, 0.34],
        [-0.3, -0.55, 0.4, 0.38], [0.28, -0.62, 0.4, 0.4],
        [-0.1, -0.98, 0.32, 0.27], [0.38, -0.92, 0.24, 0.22], [-0.48, -0.82, 0.2, 0.18]),
      rect(-1.08 * s, 0.36 * s, 2.16 * s, 0.32 * s, 0.12 * s),
    ],
    fill: CU_FILL,
    outline: CU_STROKE,
    details: `<rect x="${fmt(-0.98 * s)}" y="${fmt(0.5 * s)}" width="${fmt(1.96 * s)}" height="${fmt(0.13 * s)}" rx="${fmt(0.06 * s)}" fill="#C5CED8"/>`,
  };
}

function cumulonimbus(thunder: boolean): Template {
  const s = 12;
  const P = (pts: [number, number][]): Shape => ({ t: 'p', pts: pts.map(([x, y]) => [x * s, y * s]) });
  const rainX = thunder ? [-0.75, -0.5, 0.6, 0.85] : [-0.6, -0.3, 0, 0.3, 0.6];
  const rain = rainX
    .map((x) => `<line x1="${fmt(x * s)}" y1="${fmt(0.82 * s)}" x2="${fmt((x - 0.14) * s)}" y2="${fmt(1.18 * s)}"/>`)
    .join('');
  const bolt = [[0.18, 0.05], [-0.22, 0.7], [0.02, 0.7], [-0.18, 1.3], [0.38, 0.52], [0.12, 0.52], [0.36, 0.05]]
    .map(([x, y]) => `${fmt(x * s)},${fmt(y * s)}`)
    .join(' ');
  return {
    body: [
      ...ell(s, [-0.62, 0.32, 0.42, 0.36], [0.62, 0.32, 0.42, 0.36], [0, 0.18, 0.55, 0.45],
        [-0.28, -0.25, 0.42, 0.45], [0.3, -0.3, 0.4, 0.42], [0, -0.62, 0.36, 0.34]),
      rect(-1.0 * s, 0.3 * s, 2.0 * s, 0.4 * s, 0.15 * s),
      P([[-0.75, -0.95], [1.35, -1.12], [1.2, -0.95], [0.4, -0.72], [-0.35, -0.7]]),
      ...ell(s, [-0.55, -0.88, 0.28, 0.12]),
    ],
    fill: '',
    gradient: ['#8C97A6', '#2B313B'],
    outline: CB_STROKE,
    details:
      `<g stroke="${BLUE}" stroke-width="1.4" stroke-linecap="round">${rain}</g>` +
      (thunder ? `<polygon points="${bolt}" fill="${LIGHTNING}" stroke="${CB_STROKE}" stroke-width="0.9" stroke-linejoin="round"/>` : ''),
  };
}

function blueThermal(): Template {
  return { body: [{ t: 'e', x: 0, y: 0, rx: 4.5, ry: 4.5 }], fill: 'rgba(255,255,255,0.67)', outline: BLUE };
}

/** Icon name of a symbol feature (see GeoJsonExporter.SymbolCode). */
export function symbolIcon(symbol: string | undefined, amount: number | undefined): string {
  const a = Math.min(3, Math.max(1, amount ?? 1));
  switch (symbol) {
    case 'Cu':
      return `sym-Cu-${a}`;
    case 'Sc':
      return 'sym-Sc';
    case 'Cg':
      return 'sym-Cg';
    case 'Cb':
      return a >= 2 ? 'sym-Cb-storm' : 'sym-Cb-showers';
    default:
      return 'sym-blue';
  }
}

/** Drawing order: storms last so they stay on top. */
export const SYMBOL_ORDER: Record<string, number> = { blue: 0, Cu: 1, Sc: 2, Cg: 3, Cb: 4 };

const TEMPLATES: Record<string, () => Template> = {
  'sym-Cu-1': () => cumulusTemplate(1),
  'sym-Cu-2': () => cumulusTemplate(2),
  'sym-Cu-3': () => cumulusTemplate(3),
  'sym-Sc': stratocumulus,
  'sym-Cg': congestus,
  'sym-Cb-showers': () => cumulonimbus(false),
  'sym-Cb-storm': () => cumulonimbus(true),
  'sym-blue': blueThermal,
};

async function rasterize(svg: string, px: number): Promise<ImageData> {
  const img = new Image(px, px);
  img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
  await img.decode();
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = px;
  const ctx = canvas.getContext('2d')!;
  ctx.drawImage(img, 0, 0, px, px);
  return ctx.getImageData(0, 0, px, px);
}

/** All symbol icons rasterised at (at least) 2× device pixels, ready for map.addImage(…, { pixelRatio }). */
export async function buildSymbolImages(pixelRatio: number): Promise<{ id: string; data: ImageData }[]> {
  const px = Math.round(BOX * pixelRatio);
  return Promise.all(Object.entries(TEMPLATES).map(async ([id, make]) => ({ id, data: await rasterize(templateSvg(make(), px), px) })));
}
