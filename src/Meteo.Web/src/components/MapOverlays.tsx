import { Box, IconButton, Paper, Typography } from '@mui/material';
import ChevronLeftIcon from '@mui/icons-material/ChevronLeft';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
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
          {layer.subtitle}
        </Typography>
      )}
    </Paper>
  );
}

export function Legend({ layer }: { layer: LayerData | null }) {
  const items = layer?.legend ?? [];
  if (items.length === 0) return null;
  return (
    <Paper elevation={2} sx={{ ...overlay, right: 12, bottom: 36, maxWidth: 340, maxHeight: '60%', overflowY: 'auto' }}>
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
