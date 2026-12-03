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

/** Triangle of a turn point (white edge), as an image. */
export function turnpointImage(pixelRatio: number): ImageData {
  const size = Math.round(14 * pixelRatio);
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
  ctx.fillStyle = TURNPOINT_COLOR;
  ctx.fill();
  return ctx.getImageData(0, 0, size, size);
}

/** Name with a white halo, as an image (the map style has no font glyphs). */
export function turnpointLabel(name: string, pixelRatio: number): ImageData {
  const font = `600 ${11 * pixelRatio}px "Segoe UI", Roboto, Arial, sans-serif`;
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
  ctx.fillStyle = TURNPOINT_COLOR;
  ctx.fillText(name, pad, canvas.height / 2);
  return ctx.getImageData(0, 0, canvas.width, canvas.height);
}
