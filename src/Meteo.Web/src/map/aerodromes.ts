// Aerodrome symbols of the AIP layer: a ring with a runway bar (rotated on the map to the true bearing of the main
// runway, like on aeronautical charts), colour by category; labels "ICAO name" drawn with a white halo.

export type AerodromeCategory = 'intl' | 'public' | 'private' | 'mil';

export interface AerodromeProps {
  icao: string;
  name: string;
  category: AerodromeCategory;
  status: string | null;
  elevationM?: number;
  heading?: number;
  runways: string;
  frequencies: string;
  url: string;
}

export const AERODROME_COLORS: Record<AerodromeCategory, string> = {
  intl: '#12306B',
  public: '#1F5FBF',
  private: '#7A4FA0',
  mil: '#B3261E',
};

export const AERODROME_LABELS: Record<AerodromeCategory, string> = {
  intl: 'hlavní (AIP AD 2)',
  public: 'veřejné',
  private: 'neveřejné',
  mil: 'vojenské',
};

const BOX = 32;

function symbolSvg(color: string, runway: boolean, major: boolean, px: number) {
  const r = major ? 7.5 : 6.5;
  const ring = major ? 2.6 : 2.1;
  const bar = runway
    ? `<rect x="-2.3" y="-12.3" width="4.6" height="24.6" rx="1" fill="#fff"/><rect x="-1.5" y="-11.5" width="3" height="23" rx="0.6" fill="${color}"/>`
    : `<circle r="2" fill="${color}"/>`;
  const h = BOX / 2;
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${px}" height="${px}" viewBox="${-h} ${-h} ${BOX} ${BOX}">` +
    `<circle r="${r}" fill="none" stroke="#fff" stroke-width="${ring + 2.4}"/>` +
    `<circle r="${r}" fill="rgba(255,255,255,0.85)" stroke="${color}" stroke-width="${ring}"/>` +
    bar + '</svg>';
}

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

/** Icons "ad-{category}" (with runway bar) and "ad-{category}-round" (no runway data). */
export async function buildAerodromeImages(pixelRatio: number) {
  const px = Math.round(BOX * pixelRatio);
  const out: { id: string; data: ImageData }[] = [];
  for (const [cat, color] of Object.entries(AERODROME_COLORS)) {
    const major = cat === 'intl' || cat === 'mil';
    out.push({ id: `ad-${cat}`, data: await rasterize(symbolSvg(color, true, major, px), px) });
    out.push({ id: `ad-${cat}-round`, data: await rasterize(symbolSvg(color, false, major, px), px) });
  }
  return out;
}

/** Label "LKBE Benešov" with a white halo, as an image (the map style has no font glyphs). */
export function labelImage(icao: string, name: string, color: string, pixelRatio: number): ImageData {
  const font = `600 ${11 * pixelRatio}px "Segoe UI", Roboto, Arial, sans-serif`;
  const fontName = `${11 * pixelRatio}px "Segoe UI", Roboto, Arial, sans-serif`;
  const measure = document.createElement('canvas').getContext('2d')!;
  measure.font = font;
  const wIcao = measure.measureText(icao + ' ').width;
  measure.font = fontName;
  const wName = measure.measureText(name).width;
  const pad = 3 * pixelRatio;
  const canvas = document.createElement('canvas');
  canvas.width = Math.ceil(wIcao + wName + pad * 2);
  canvas.height = Math.ceil(15 * pixelRatio);
  const ctx = canvas.getContext('2d')!;
  ctx.textBaseline = 'middle';
  ctx.lineJoin = 'round';
  ctx.lineWidth = 3 * pixelRatio;
  ctx.strokeStyle = 'rgba(255,255,255,0.92)';
  const y = canvas.height / 2;
  const draw = (text: string, x: number, f: string, fill: string) => {
    ctx.font = f;
    ctx.strokeText(text, x, y);
    ctx.fillStyle = fill;
    ctx.fillText(text, x, y);
  };
  draw(icao, pad, font, color);
  draw(name, pad + wIcao, fontName, '#1E232A');
  return ctx.getImageData(0, 0, canvas.width, canvas.height);
}

/** One-line description for the pointer readout. */
export function describeAerodrome(a: AerodromeProps) {
  const parts = [`✈ ${a.icao} ${a.name}`, AERODROME_LABELS[a.category] ?? a.category];
  if (a.elevationM != null) parts.push(`${a.elevationM} m n. m.`);
  if (a.runways) parts.push(`RWY ${a.runways}`);
  if (a.frequencies) parts.push(a.frequencies);
  parts.push('klik = AIP');
  return parts.join(' · ');
}
