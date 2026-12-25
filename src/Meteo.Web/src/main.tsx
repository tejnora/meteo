import { lazy, StrictMode, Suspense } from 'react';
import { createRoot } from 'react-dom/client';
import { CssBaseline, ThemeProvider, createTheme } from '@mui/material';
import { csCZ } from '@mui/material/locale';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { startPwa } from './pwa';

const theme = createTheme(
  {
    palette: {
      primary: { main: '#2D67A4' },
      background: { default: '#DCE6EE' },
    },
    typography: {
      fontFamily: '"Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif',
      fontSize: 13,
    },
    shape: { borderRadius: 6 },
  },
  csCZ,
);

// /admin = administration, everything else = the map (each loaded as its own chunk)
const isAdmin = /^\/admin(\/|$)/.test(window.location.pathname);
const Page = isAdmin ? lazy(() => import('./admin/AdminApp')) : lazy(() => import('./App'));
if (isAdmin) document.title = 'Meteo ČR – správa';
else startPwa(); // installed app and offline use: only the map, not the administration

const queryClient = new QueryClient({
  defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false } },
});

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <ThemeProvider theme={theme}>
        <CssBaseline />
        <Suspense fallback={null}>
          <Page />
        </Suspense>
      </ThemeProvider>
    </QueryClientProvider>
  </StrictMode>,
);
