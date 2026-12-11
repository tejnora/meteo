import { Box, Button, FormControlLabel, IconButton, Stack, Switch, Tooltip, Typography } from '@mui/material';
import CloseIcon from '@mui/icons-material/Close';
import RouteIcon from '@mui/icons-material/Route';
import StatusBox from './StatusBox';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutlined';
import { claimedKm, distanceKm, FAI_MIN, formatKm, triangleOf, turnpointCount } from '../route/route';
import type { RouteState } from '../route/useRoute';

const pct = (x: number) => `${Math.round(x * 100)} %`;

/**
 * The planned route as a collapsible box of the panel (like the airspace state): the first line is the summary, the
 * details are the route tool switch, the points, leg lengths, total, FAI triangle and delete.
 */
export default function RoutePanel({ state }: { state: RouteState }) {
  const { route, editing } = state;
  const legs = route.slice(1).map((p, i) => distanceKm(route[i], p));
  const total = legs.reduce((s, l) => s + l, 0);
  const tri = triangleOf(route);
  const title = 'Trasa letu' + (route.length > 1 ? ` · ${formatKm(total)}${tri?.fai ? ' · FAI' : ''}` : editing ? ' · kreslení' : '');

  return (
    <StatusBox sx={{ mt: 1 }} icon={<RouteIcon fontSize="small" sx={{ color: editing ? 'primary.main' : 'text.secondary' }} />} title={title}>
      <FormControlLabel
        control={<Switch size="small" checked={editing} onChange={(e) => state.setEditing(e.target.checked)} />}
        label="Vytvořit / upravit let"
      />
      {route.length > 0 && (
        <>
          <Box component="ol" sx={{ m: 0, pl: 2.5, fontSize: 13 }}>
            {route.map((p, i) => (
              <li key={i}>
                <Stack direction="row" sx={{ alignItems: 'center', gap: 0.5 }}>
                  <Box component="span" sx={{ flex: 1, minWidth: 0 }}>{p.name}</Box>
                  {i > 0 && (
                    <Typography component="span" variant="body2" color="text.secondary" sx={{ fontSize: 12, whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
                      {formatKm(legs[i - 1])}
                    </Typography>
                  )}
                  <Tooltip title="Odebrat bod">
                    <IconButton size="small" aria-label={`Odebrat bod ${p.name}`} onClick={() => state.remove(i)} sx={{ p: 0.25, mr: -0.5 }}>
                      <CloseIcon sx={{ fontSize: 14 }} />
                    </IconButton>
                  </Tooltip>
                </Stack>
              </li>
            ))}
          </Box>
          <Typography variant="body2" sx={{ mt: 0.75, fontWeight: 600 }}>
            Celkem {formatKm(total)}
            {legs.length > 0 && <Typography component="span" variant="body2" color="text.secondary"> · {legs.length} {legs.length === 1 ? 'rameno' : legs.length < 5 ? 'ramena' : 'ramen'}</Typography>}
          </Typography>
          {turnpointCount(route) > 0 && (
            <Typography variant="body2" color="text.secondary" sx={{ fontSize: 12 }}>
              Započítatelná {formatKm(claimedKm(route, total))} (−1 km za každý otočný bod, válec 0,5 km)
            </Typography>
          )}
          {tri && (
            <Typography variant="body2" sx={{ mt: 0.25, color: tri.fai ? 'success.main' : 'warning.dark' }}>
              {tri.fai ? 'FAI trojúhelník' : 'Není FAI trojúhelník'}
              {!tri.closed && ` (po uzavření ${formatKm(tri.perimeter)})`} – nejkratší rameno {pct(tri.shortestShare)}, potřeba {pct(FAI_MIN)}
            </Typography>
          )}
          <Stack direction="row" sx={{ mt: 1, gap: 1 }}>
            <Button size="small" variant="outlined" color="error" startIcon={<DeleteOutlineIcon />} onClick={state.clear}>
              Smazat trasu
            </Button>
          </Stack>
        </>
      )}
    </StatusBox>
  );
}
