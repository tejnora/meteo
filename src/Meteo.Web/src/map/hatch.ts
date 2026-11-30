import { cssColor } from './colors';

/** Image name of a hatch pattern: colour, spacing in screen pixels and direction ("/" or "\"). */
export function hatchId(color: string, spacing: number, backslash: boolean) {
  return `hatch|${color}|${Math.round(spacing)}|${backslash ? 'b' : 's'}`;
}

/**
 * Diagonal hatching tile with a constant on-screen spacing, like the WPF HatchBrush: the diagonal plus the two
 * corner pieces so neighbouring tiles join seamlessly.
 */
export function hatchImage(color: string, spacing: number, backslash: boolean, pixelRatio: number): ImageData {
  const px = Math.max(2, Math.round(spacing * pixelRatio));
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = px;
  const ctx = canvas.getContext('2d')!;
  ctx.strokeStyle = cssColor(color) ?? color;
  ctx.lineWidth = 1.4 * pixelRatio;
  ctx.lineCap = 'square';
  // HatchBackslash is defined in world coordinates (y up) – on screen it is "/" (the WPF legend: lee ///,
  // convergence \\\). Canvas y points down, so (0,0)→(px,px) is "\" and the mirrored one is "/".
  const P = (x: number, y: number): [number, number] => (backslash ? [x, px - y] : [x, y]);
  const seg = (a: [number, number], b: [number, number]) => {
    ctx.beginPath();
    ctx.moveTo(...P(...a));
    ctx.lineTo(...P(...b));
    ctx.stroke();
  };
  seg([0, 0], [px, px]);
  seg([-px / 2, px / 2], [px / 2, px * 1.5]);
  seg([px / 2, -px / 2], [px * 1.5, px / 2]);
  return ctx.getImageData(0, 0, px, px);
}
