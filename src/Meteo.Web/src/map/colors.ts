/** Meteo.Core colours are WPF style: "#RRGGBB" or "#AARRGGBB" (alpha first). Returns a CSS colour. */
export function cssColor(c: string | null | undefined): string | null {
  if (!c) return null;
  if (c.length === 9 && c[0] === '#') {
    const a = parseInt(c.slice(1, 3), 16) / 255;
    const r = parseInt(c.slice(3, 5), 16);
    const g = parseInt(c.slice(5, 7), 16);
    const b = parseInt(c.slice(7, 9), 16);
    return `rgba(${r},${g},${b},${a.toFixed(3)})`;
  }
  return c;
}

/** Map background (same as the WPF viewer). */
export const MAP_BACKGROUND = '#DCE6EE';
