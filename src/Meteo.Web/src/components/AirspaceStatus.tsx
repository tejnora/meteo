import { Button, LinearProgress, Tooltip, Typography } from '@mui/material';
import FlightIcon from '@mui/icons-material/Flight';
import ErrorOutlineIcon from '@mui/icons-material/ErrorOutlineOutlined';
import type { UseQueryResult } from '@tanstack/react-query';
import type { AupDay } from '../api/aup';
import StatusBox from './StatusBox';

const time = new Intl.DateTimeFormat('cs-CZ', { timeZone: 'Europe/Prague', hour: '2-digit', minute: '2-digit' });
const dayTime = new Intl.DateTimeFormat('cs-CZ', { timeZone: 'Europe/Prague', day: 'numeric', month: 'numeric', hour: '2-digit', minute: '2-digit' });

/**
 * State of the airspace use plan (AUP/UUP of ŘLP) loaded by the browser: current with the time of loading, or an error
 * (TRA/TSA then have no state) with a retry. Shown below the forecast update state when there are airspaces.
 */
export default function AirspaceStatus({ use }: { use: UseQueryResult<AupDay[]> }) {
  const now = new Date();
  const plans = use.data ?? [];
  const current = plans.find((p) => now >= p.fromUtc && now < p.toUtc);
  const next = plans.find((p) => p.fromUtc >= (current?.toUtc ?? now));
  const failed = use.isError;
  const loadedAt = use.dataUpdatedAt ? new Date(use.dataUpdatedAt) : null;

  return (
    <StatusBox
      sx={{ mt: 1 }}
      tone={failed ? 'error' : 'normal'}
      icon={failed
        ? <ErrorOutlineIcon fontSize="small" sx={{ color: 'error.main' }} />
        : <FlightIcon fontSize="small" sx={{ color: 'text.secondary', transform: 'rotate(45deg)' }} />}
      title={failed ? 'Vzdušné prostory: chyba ŘLP' : use.isPending ? 'Vzdušné prostory: načítám…' : 'Vzdušné prostory aktuální'}
      always={use.isPending && <LinearProgress sx={{ ml: 3.5, mt: 0.5 }} />}
    >
      {failed ? (
        <>
          <Tooltip title={use.error?.message ?? ''} placement="right">
            <Typography variant="caption" component="div" sx={{ color: 'error.dark' }}>
              Plán využití prostorů (AUP) se nepodařilo stáhnout z aup.rlp.cz – u TRA/TSA není známo, zda jsou aktivní.
              {loadedAt && use.data && ` Zobrazen stav načtený v ${time.format(loadedAt)}.`}
            </Typography>
          </Tooltip>
          <Button size="small" color="error" sx={{ mt: 0.25, ml: -0.75 }} disabled={use.isFetching} onClick={() => void use.refetch()}>
            Zkusit znovu
          </Button>
        </>
      ) : use.isSuccess ? (
        <Typography variant="caption" component="div" color="text.secondary">
          AUP ŘLP načten v {loadedAt ? time.format(loadedAt) : '–'}
          {current
            ? ` · platný do ${dayTime.format(current.toUtc)}${current.updates ? `, ${current.updates}× aktualizován (UUP)` : ''}`
            : ' · platný plán chybí'}
          {next ? ' · plán na zítřek vydán' : ' · plán na zítřek zatím není'}
        </Typography>
      ) : null}
    </StatusBox>
  );
}
