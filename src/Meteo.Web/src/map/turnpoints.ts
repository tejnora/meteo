/** Turn points from the administration (GeoJSON points with a name). */
export interface TurnpointProps {
  id: number;
  name: string;
  code?: string;
  elevationM?: number;
}

/** One-line description for the pointer readout. */
export function describeTurnpoint(t: TurnpointProps) {
  return ['▲ otočný bod ' + t.name, t.code, t.elevationM != null ? `${t.elevationM} m n. m.` : ''].filter(Boolean).join(' · ');
}

export const TURNPOINT_COLOR = '#C2185B';
/** General turn points of the map (the second .cup file): smaller and in another colour than those of the ridge. */
export const MAPPOINT_COLOR = '#00695C';
/** Size of the triangle of a general turn point, in CSS pixels. */
export const MAPPOINT_TRI_PX = 11;

/** Triangle of a turn point (white edge), as an image. */
export function turnpointImage(pixelRatio: number, color = TURNPOINT_COLOR, px = 14): ImageData {
  const size = Math.round(px * pixelRatio);
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = size;
  const ctx = canvas.getContext('2d')!;
  const m = 2 * pixelRatio;
  ctx.beginPath();
  ctx.moveTo(size / 2, m);
  ctx.lineTo(size - m, size - m);
  ctx.lineTo(m, size - m);
  ctx.closePath();
  ctx.lineJoin = 'round';
  ctx.lineWidth = 2.5 * pixelRatio;
  ctx.strokeStyle = '#FFFFFF';
  ctx.stroke();
  ctx.fillStyle = color;
  ctx.fill();
  return ctx.getImageData(0, 0, size, size);
}

/** Name with a white halo, as an image (the map style has no font glyphs). */
export function turnpointLabel(name: string, pixelRatio: number, color = TURNPOINT_COLOR, fontPx = 11): ImageData {
  const font = `600 ${fontPx * pixelRatio}px "Segoe UI", Roboto, Arial, sans-serif`;
  const measure = document.createElement('canvas').getContext('2d')!;
  measure.font = font;
  const pad = 3 * pixelRatio;
  const canvas = document.createElement('canvas');
  canvas.width = Math.ceil(measure.measureText(name).width + pad * 2);
  canvas.height = Math.ceil(15 * pixelRatio);
  const ctx = canvas.getContext('2d')!;
  ctx.font = font;
  ctx.textBaseline = 'middle';
  ctx.lineJoin = 'round';
  ctx.lineWidth = 3 * pixelRatio;
  ctx.strokeStyle = 'rgba(255,255,255,0.92)';
  ctx.strokeText(name, pad, canvas.height / 2);
  ctx.fillStyle = color;
  ctx.fillText(name, pad, canvas.height / 2);
  return ctx.getImageData(0, 0, canvas.width, canvas.height);
}

/**
 * Triangle with its name above it in one image (triangle centred at the bottom): the map places or drops them
 * together, so a name never stands without its triangle and a triangle never gets pushed away by a neighbour's name.
 */
export function turnpointWithLabel(name: string, pixelRatio: number, color = TURNPOINT_COLOR, triPx = 11, fontPx = 11): ImageData {
  const tri = turnpointImage(pixelRatio, color, triPx);
  const label = turnpointLabel(name, pixelRatio, color, fontPx);
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(tri.width, label.width);
  canvas.height = label.height + tri.height;
  const ctx = canvas.getContext('2d')!;
  ctx.putImageData(label, Math.round((canvas.width - label.width) / 2), 0);
  ctx.putImageData(tri, Math.round((canvas.width - tri.width) / 2), label.height);
  return ctx.getImageData(0, 0, canvas.width, canvas.height);
}
