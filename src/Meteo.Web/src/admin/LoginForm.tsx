import { useState, type FormEvent } from 'react';
import { Alert, Box, Button, Card, CardContent, Link, Stack, TextField, Typography } from '@mui/material';
import { useLogin } from './adminApi';

export default function LoginForm() {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const login = useLogin();

  const submit = (e: FormEvent) => {
    e.preventDefault();
    login.mutate({ username, password });
  };

  return (
    <Box sx={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', px: 2, bgcolor: 'background.default' }}>
      <Card sx={{ width: '100%', maxWidth: 380 }} elevation={3}>
        <CardContent component="form" onSubmit={submit} noValidate>
          <Typography variant="h5" component="h1" sx={{ fontWeight: 600 }}>
            Meteo ČR – správa
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
            Přihlaste se ke správě předpovědi a uživatelů.
          </Typography>
          <Stack spacing={2}>
            <TextField label="Jméno" value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" autoFocus required fullWidth />
            <TextField
              label="Heslo" type="password" value={password} onChange={(e) => setPassword(e.target.value)}
              autoComplete="current-password" required fullWidth
            />
            {login.error && <Alert severity="error">{login.error.message}</Alert>}
            <Button type="submit" variant="contained" size="large" disabled={!username || !password || login.isPending}>
              {login.isPending ? 'Přihlašuji…' : 'Přihlásit'}
            </Button>
            <Link href="/" variant="body2" sx={{ textAlign: 'center' }}>
              Zpět na mapu
            </Link>
          </Stack>
        </CardContent>
      </Card>
    </Box>
  );
}
