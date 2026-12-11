import { useState } from 'react';
import { Alert, AppBar, Box, Button, CircularProgress, Container, Stack, Toolbar, Typography } from '@mui/material';
import MapIcon from '@mui/icons-material/Map';
import LogoutIcon from '@mui/icons-material/Logout';
import { useLogout, useSession, useStatus, useUsers } from './adminApi';
import LoginForm from './LoginForm';
import { AerodromesCard, AirspacesCard, ForecastCard, HistoryCard, ScheduleCard, TurnpointsCard } from './ForecastCards';
import { UserDialog, UsersCard } from './UsersCard';

/** /admin: login, forecast updates (manual, schedule, history) and user management. */
export default function AdminApp() {
  const session = useSession();
  const loggedIn = !!session.data;
  const status = useStatus(loggedIn);
  const users = useUsers(loggedIn);
  const logout = useLogout();
  const [changeOwn, setChangeOwn] = useState(false);

  if (session.isLoading)
    return (
      <Box sx={{ minHeight: '100dvh', display: 'grid', placeItems: 'center' }}>
        <CircularProgress />
      </Box>
    );
  if (!session.data) return <LoginForm />;

  const me = users.data?.find((u) => u.username.toLowerCase() === session.data!.username.toLowerCase()) ?? null;

  return (
    <Box sx={{ minHeight: '100dvh', bgcolor: '#F3F5F8' }}>
      <AppBar position="sticky" elevation={1}>
        <Toolbar sx={{ gap: 1 }}>
          <Typography variant="h6" component="h1" sx={{ flex: 1, fontWeight: 600 }} noWrap>
            Meteo ČR – správa
            {status.data && (
              <Typography component="span" variant="body2" sx={{ ml: 1.5, opacity: 0.75 }}>
                verze {status.data.version}
              </Typography>
            )}
          </Typography>
          <Button color="inherit" startIcon={<MapIcon />} href="/">
            Mapa
          </Button>
          <Typography variant="body2" sx={{ display: { xs: 'none', sm: 'block' }, opacity: 0.85 }}>
            {session.data.username}
          </Typography>
          <Button color="inherit" startIcon={<LogoutIcon />} onClick={() => logout.mutate()}>
            Odhlásit
          </Button>
        </Toolbar>
      </AppBar>

      <Container maxWidth="lg" sx={{ py: 3 }}>
        <Stack spacing={3}>
          {session.data.isDefaultPassword && (
            <Alert
              severity="warning"
              action={me && <Button color="inherit" size="small" onClick={() => setChangeOwn(true)}>Změnit heslo</Button>}
            >
              Používáte výchozí heslo. Změňte ho, než bude správa dostupná z internetu.
            </Alert>
          )}
          {(status.error || users.error) && <Alert severity="error">{(status.error ?? users.error)!.message}</Alert>}
          {status.data ? (
            <>
              <ForecastCard status={status.data} />
              <ScheduleCard status={status.data} />
              <AerodromesCard status={status.data} />
              <AirspacesCard status={status.data} />
              <TurnpointsCard status={status.data} />
              <TurnpointsCard status={status.data} set="mappoints" />
            </>
          ) : (
            <CircularProgress sx={{ alignSelf: 'center' }} />
          )}
          {users.data && <UsersCard users={users.data} currentUser={session.data.username} />}
          {status.data && <HistoryCard status={status.data} />}
        </Stack>
      </Container>

      {changeOwn && me && <UserDialog open user={me} onClose={() => setChangeOwn(false)} />}
    </Box>
  );
}
