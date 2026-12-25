import { useLayoutEffect, useRef } from 'react';
import { Box, IconButton, Paper, Typography } from '@mui/material';
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import KeyboardArrowUpIcon from '@mui/icons-material/KeyboardArrowUp';
import KeyboardArrowDownIcon from '@mui/icons-material/KeyboardArrowDown';
import InfoOutlinedIcon from '@mui/icons-material/InfoOutlined';
import type { LayerData } from '../api/types';
import { cssColor } from '../map/colors';

const overlay = {
  position: 'absolute',
  px: 1.5,
  py: 1,
  bgcolor: 'rgba(255,255,255,0.9)',
  backdropFilter: 'blur(4px)',
  pointerEvents: 'none',
  maxWidth: 'calc(100% - 24px)',
} as const;

export function TitleBox({ layer }: { layer: LayerData | null }) {
  if (!layer) return null;
  return (
    <Paper elevation={2} sx={{ ...overlay, top: 12, left: 12 }}>
      <Typography variant="subtitle1" sx={{ fontWeight: 600, lineHeight: 1.3 }}>
        {layer.title}
      </Typography>
      {layer.subtitle && (
        <Typography variant="body2" color="text.secondary">
          <BoldTime text={layer.subtitle} />
        </Typography>
      )}
    </Paper>
  );
}

/** The first time of day in the text ("13:00") in bold, so that the hour of the map is easy to find. */
function BoldTime({ text }: { text: string }) {
  const m = /\b\d{1,2}:\d{2}\b/.exec(text);
  if (!m) return <>{text}</>;
  return (
    <>
      {text.slice(0, m.index)}
      <Box component="b" sx={{ fontWeight: 700, color: 'text.primary' }}>{m[0]}</Box>
      {text.slice(m.index + m[0].length)}
    </>
  );
}

/** bottom = space taken at the bottom of the map by the crosshair readout (px). */
export function Legend({ layer, bottom = 0 }: { layer: LayerData | null; bottom?: number }) {
  const items = layer?.legend ?? [];
  if (items.length === 0) return null;
  return (
    <Paper
      elevation={2}
      // on a phone only the lower half, so that it does not cover the hour arrows in the middle of the edges
      sx={{ ...overlay, right: 12, bottom: 48 + bottom, maxWidth: 340, maxHeight: { xs: `max(80px, calc(50% - ${90 + bottom}px))`, md: '60%' }, overflowY: 'auto' }}
    >
      {items.map((l, i) => (
        <Box key={i} sx={{ display: 'flex', alignItems: 'center', gap: 0.75, my: 0.25 }}>
          <Box
            sx={{
              width: 22, height: 12, flex: 'none', bgcolor: cssColor(l.color) ?? 'transparent',
              border: '1px solid rgba(0,0,0,0.25)',
            }}
          />
          <Typography variant="body2" sx={{ fontSize: 12, lineHeight: 1.3 }}>
            {l.label}
          </Typography>
        </Box>
      ))}
    </Paper>
  );
}

/** The "i" button in the bottom right corner of the map that shows or hides the legend. */
export function LegendButton({ open, onToggle, bottom = 0 }: { open: boolean; onToggle: () => void; bottom?: number }) {
  return (
    <IconButton
      size="small"
      aria-label={open ? 'Skrýt legendu' : 'Zobrazit legendu'}
      aria-pressed={open}
      title={open ? 'Skrýt legendu' : 'Zobrazit legendu'}
      onClick={onToggle}
      sx={{
        position: 'absolute', right: 12, bottom: 10 + bottom, width: 30, height: 30,
        bgcolor: open ? 'primary.main' : 'rgba(255,255,255,0.9)',
        color: open ? 'primary.contrastText' : 'rgba(0,0,0,0.75)',
        boxShadow: 2,
        '&:hover': { bgcolor: open ? 'primary.dark' : '#fff' },
      }}
    >
      <InfoOutlinedIcon fontSize="small" />
    </IconButton>
  );
}

export function PointerInfo({ text }: { text: string }) {
  if (!text) return null;
  return (
    <Paper elevation={2} sx={{ ...overlay, left: 12, bottom: 36, maxWidth: 'min(640px, calc(100% - 380px))', display: { xs: 'none', sm: 'block' } }}>
      <Typography variant="body2" sx={{ fontFamily: 'Consolas, "Roboto Mono", monospace', fontSize: 12, whiteSpace: 'pre-wrap' }}>
        {text}
      </Typography>
    </Paper>
  );
}

/** Crosshair in the middle of the map (touch screens): the readout below it is about the point under it. */
export function Crosshair() {
  const arm = (d: string) => (
    <>
      <path d={d} stroke="rgba(255,255,255,0.9)" strokeWidth={4} strokeLinecap="round" />
      <path d={d} stroke="#202124" strokeWidth={1.6} strokeLinecap="round" />
    </>
  );
  return (
    <Box
      component="svg" viewBox="-20 -20 40 40" aria-hidden
      sx={{ position: 'absolute', left: '50%', top: '50%', width: 40, height: 40, transform: 'translate(-50%, -50%)', pointerEvents: 'none' }}
    >
      {arm('M -16 0 H -5 M 5 0 H 16 M 0 -16 V -5 M 0 5 V 16')}
      <circle r={1.6} fill="#202124" stroke="rgba(255,255,255,0.9)" strokeWidth={1} />
    </Box>
  );
}

/**
 * Readout of the point under the crosshair: a bar across the bottom of the map. Its height (0 when hidden) is reported,
 * so that the legend and its button move up above it.
 */
export function CrosshairInfo({ text, onHeight }: { text: string; onHeight: (px: number) => void }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) {
      onHeight(0);
      return;
    }
    const ro = new ResizeObserver(() => onHeight(el.offsetHeight));
    ro.observe(el);
    onHeight(el.offsetHeight);
    return () => {
      ro.disconnect();
      onHeight(0);
    };
  }, [!text, onHeight]); // eslint-disable-line react-hooks/exhaustive-deps
  if (!text) return null;
  return (
    <Paper
      ref={ref}
      elevation={0}
      square
      sx={{ ...overlay, left: 0, right: 0, bottom: 0, maxWidth: 'none', px: 1.5, py: 0.75, borderTop: 1, borderColor: 'divider' }}
    >
      <Typography variant="body2" sx={{ fontFamily: 'Consolas, "Roboto Mono", monospace', fontSize: 11.5, lineHeight: 1.35, whiteSpace: 'pre-wrap' }}>
        {text}
      </Typography>
    </Paper>
  );
}

/** Offline and the selected layer / hour was not downloaded before. */
export function OfflineNote() {
  return (
    <Paper elevation={2} sx={{ ...overlay, top: 96, left: '50%', transform: 'translateX(-50%)', width: 'max-content', bgcolor: 'rgba(255,236,150,0.95)' }}>
      <Typography variant="body2" sx={{ fontWeight: 600 }}>
        Offline – tato vrstva není stažená
      </Typography>
    </Paper>
  );
}

const arrowSx = {
  position: 'absolute',
  top: '50%',
  transform: 'translateY(-50%)',
  width: 44,
  height: 64,
  borderRadius: 2,
  color: 'rgba(0,0,0,0.75)',
  bgcolor: 'rgba(255,255,255,0.45)',
  '&:hover, &:active': { bgcolor: 'rgba(255,255,255,0.7)' },
  '&.Mui-disabled': { opacity: 0.25, color: 'rgba(0,0,0,0.75)' },
} as const;

/** Semi-transparent previous/next hour buttons on the map edges (for touch screens without the keyboard arrows). */
export function HourArrows({ canBack, canForward, onStep }: { canBack: boolean; canForward: boolean; onStep: (delta: 1 | -1) => void }) {
  return (
    <>
      <IconButton aria-label="Předchozí hodina" disabled={!canBack} onClick={() => onStep(-1)} sx={{ ...arrowSx, left: 4 }}>
        <ChevronLeftIcon sx={{ fontSize: 40 }} />
      </IconButton>
      <IconButton aria-label="Další hodina" disabled={!canForward} onClick={() => onStep(1)} sx={{ ...arrowSx, right: 4 }}>
        <ChevronRightIcon sx={{ fontSize: 40 }} />
      </IconButton>
    </>
  );
}

/**
 * Semi-transparent higher / lower buttons for the height of the ridge slice (touch screens without ↑/↓): in the middle
 * at the top (below the title) and at the bottom (above the crosshair readout, bottom = its height).
 */
export function HeightArrows({ height, canUp, canDown, onStep, bottom = 0 }: {
  height: number; canUp: boolean; canDown: boolean; onStep: (delta: 1 | -1) => void; bottom?: number;
}) {
  const sx = { ...arrowSx, left: '50%', transform: 'translateX(-50%)', width: 64, height: 44 } as const;
  return (
    <>
      <IconButton aria-label={`Výš (řez ${height} m n. m.)`} disabled={!canUp} onClick={() => onStep(1)} sx={{ ...sx, top: 100 }}>
        <KeyboardArrowUpIcon sx={{ fontSize: 40 }} />
      </IconButton>
      <IconButton aria-label={`Níž (řez ${height} m n. m.)`} disabled={!canDown} onClick={() => onStep(-1)} sx={{ ...sx, top: 'auto', bottom: 10 + bottom }}>
        <KeyboardArrowDownIcon sx={{ fontSize: 40 }} />
      </IconButton>
    </>
  );
}
