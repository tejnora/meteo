import { lazy, Suspense } from 'react';
import {
  Box, CircularProgress, Dialog, DialogContent, DialogTitle, IconButton, ToggleButton, ToggleButtonGroup, Typography, useMediaQuery, useTheme,
} from '@mui/material';
import CloseIcon from '@mui/icons-material/Close';
import { useMeteogram } from '../api/client';
import type { DayInfo } from '../api/types';
import type { AerodromeProps } from '../map/aerodromes';

const Meteogram = lazy(() => import('./Meteogram'));

interface Props {
  aerodrome: AerodromeProps | null;
  days: DayInfo[];
  day: string | null;
  version: number | undefined;
  onDayChange: (day: string) => void;
  onClose: () => void;
}

/** Meteogram of the clicked aerodrome in a dialog; the day can be switched here (the map keeps its own day). */
export default function MeteogramDialog({ aerodrome, days, day, version, onDayChange, onClose }: Props) {
  const theme = useTheme();
  const phone = useMediaQuery(theme.breakpoints.down('md'));
  const query = useMeteogram(aerodrome?.icao ?? null, day, version);
  const data = query.data;

  return (
    <Dialog open={aerodrome != null} onClose={onClose} fullScreen={phone} fullWidth maxWidth="md" scroll="body">
      {/* title and the day switch on one line, so the chart gets the height */}
      <DialogTitle sx={{ pr: 6, py: 1, display: 'flex', alignItems: 'center', flexWrap: 'wrap', columnGap: 2, rowGap: 0.5 }}>
        <Box component="span">
          Meteogram {aerodrome?.icao} {aerodrome?.name}
          {aerodrome?.elevationM != null && (
            <Typography component="span" variant="body2" color="text.secondary" sx={{ ml: 1 }}>{aerodrome.elevationM} m n. m.</Typography>
          )}
        </Box>
        <ToggleButtonGroup
          exclusive size="small" value={day} sx={{ flexWrap: 'wrap' }}
          onChange={(_, v: string | null) => v && onDayChange(v)}
        >
          {days.map((d) => (
            <ToggleButton key={d.date} value={d.date} sx={{ px: 1.25, py: 0, textTransform: 'none' }}>{d.label}</ToggleButton>
          ))}
        </ToggleButtonGroup>
        <IconButton aria-label="Zavřít" onClick={onClose} sx={{ position: 'absolute', right: 8, top: 6 }}>
          <CloseIcon />
        </IconButton>
      </DialogTitle>
      <DialogContent sx={{ pt: 0, pb: 1 }}>
        {/* on a phone the chart keeps a readable width and scrolls sideways */}
        <Box sx={{ overflowX: 'auto' }}>
          <Box sx={{ minWidth: 760 }}>
            {query.isLoading && (
              <Box sx={{ display: 'flex', justifyContent: 'center', py: 12 }}><CircularProgress /></Box>
            )}
            {query.error && <Typography color="error">Meteogram se nepodařilo načíst: {query.error.message}</Typography>}
            {!query.isLoading && !query.error && !data && <Typography sx={{ py: 4 }}>Pro tento den není předpověď.</Typography>}
            {data && (
              <Suspense fallback={null}>
                <Meteogram data={data} />
              </Suspense>
            )}
          </Box>
        </Box>
        {data && (
          <Typography variant="caption" color="text.secondary" component="p" sx={{ mt: 0.5 }}>
            Profil modelu ve čtverci 5 km s letištěm, termika ve čtverci 1 km. {modelsText(data.hours)}
          </Typography>
        )}
      </DialogContent>
    </Dialog>
  );
}

function modelsText(hours: { model: string; runUtc: string }[]) {
  const runs = [...new Set(hours.map((h) => {
    const r = new Date(h.runUtc);
    return `${h.model} běh ${r.getUTCDate()}. ${r.getUTCMonth() + 1}. ${String(r.getUTCHours()).padStart(2, '0')} UTC`;
  }))];
  return runs.join(', ') + '.';
}
