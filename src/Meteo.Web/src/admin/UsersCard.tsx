import { useState, type FormEvent } from 'react';
import {
  Alert, Button, Card, CardHeader, Chip, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle, IconButton,
  Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TextField, Tooltip,
} from '@mui/material';
import EditIcon from '@mui/icons-material/Edit';
import DeleteIcon from '@mui/icons-material/Delete';
import PersonAddIcon from '@mui/icons-material/PersonAdd';
import { useCreateUser, useDeleteUser, useUpdateUser, type AdminUser } from './adminApi';
import { formatDateTime } from './format';

const MIN_PASSWORD = 8;

/** Create (user = null) or edit a user: new name and/or new password. */
export function UserDialog({ open, user, onClose }: { open: boolean; user: AdminUser | null; onClose: () => void }) {
  const create = useCreateUser();
  const update = useUpdateUser();
  const [username, setUsername] = useState(user?.username ?? '');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const mutation = user ? update : create;

  const nameChanged = user ? username.trim() !== user.username : true;
  const passwordError =
    password && password.length < MIN_PASSWORD ? `Alespoň ${MIN_PASSWORD} znaků.` : confirm && confirm !== password ? 'Hesla se neshodují.' : '';
  const valid =
    username.trim().length >= 2 && !passwordError && (user ? nameChanged || (password && confirm === password) : password && confirm === password);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!valid) return;
    const done = { onSuccess: onClose };
    if (user)
      update.mutate({ username: user.username, newUsername: nameChanged ? username.trim() : undefined, newPassword: password || undefined }, done);
    else create.mutate({ username: username.trim(), password }, done);
  };

  return (
    <Dialog open={open} onClose={onClose} fullWidth maxWidth="xs" slotProps={{ paper: { component: 'form', onSubmit: submit } }}>
      <DialogTitle>{user ? `Upravit uživatele ${user.username}` : 'Nový uživatel'}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ mt: 1 }}>
          <TextField label="Jméno" value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="off" autoFocus fullWidth
            helperText="Písmena bez diakritiky, číslice, . - _" />
          <TextField
            label={user ? 'Nové heslo (nechte prázdné beze změny)' : 'Heslo'} type="password" value={password}
            onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" fullWidth
            error={!!password && password.length < MIN_PASSWORD} helperText={`Alespoň ${MIN_PASSWORD} znaků`}
          />
          <TextField
            label="Heslo znovu" type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" fullWidth
            disabled={!password} error={!!passwordError && !!confirm} helperText={confirm ? passwordError : ' '}
          />
          {user && password && (
            <Alert severity="info">Po změně hesla se uživatel odhlásí na ostatních zařízeních.</Alert>
          )}
          {mutation.error && <Alert severity="error">{mutation.error.message}</Alert>}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose}>Zrušit</Button>
        <Button type="submit" variant="contained" disabled={!valid || mutation.isPending}>
          {user ? 'Uložit' : 'Přidat'}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

export function UsersCard({ users, currentUser }: { users: AdminUser[]; currentUser: string }) {
  const [dialog, setDialog] = useState<{ user: AdminUser | null } | null>(null);
  const [toDelete, setToDelete] = useState<AdminUser | null>(null);
  const del = useDeleteUser();
  const isMe = (u: AdminUser) => u.username.toLowerCase() === currentUser.toLowerCase();

  return (
    <Card>
      <CardHeader
        title="Uživatelé"
        subheader="Kdo se může přihlásit do správy"
        action={
          <Button variant="outlined" startIcon={<PersonAddIcon />} onClick={() => setDialog({ user: null })}>
            Přidat
          </Button>
        }
      />
      <TableContainer>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Jméno</TableCell>
              <TableCell sx={{ display: { xs: 'none', sm: 'table-cell' } }}>Vytvořen</TableCell>
              <TableCell>Poslední přihlášení</TableCell>
              <TableCell align="right">Akce</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {users.map((u) => (
              <TableRow key={u.username}>
                <TableCell>
                  {u.username}
                  {isMe(u) && <Chip size="small" label="vy" sx={{ ml: 1 }} />}
                  {u.isDefaultPassword && <Chip size="small" color="warning" label="výchozí heslo" sx={{ ml: 1 }} />}
                </TableCell>
                <TableCell sx={{ display: { xs: 'none', sm: 'table-cell' }, whiteSpace: 'nowrap' }}>{formatDateTime(u.createdUtc)}</TableCell>
                <TableCell sx={{ whiteSpace: 'nowrap' }}>{formatDateTime(u.lastLoginUtc)}</TableCell>
                <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>
                  <Tooltip title="Upravit jméno nebo heslo">
                    <IconButton size="small" onClick={() => setDialog({ user: u })} aria-label={`Upravit ${u.username}`}>
                      <EditIcon fontSize="small" />
                    </IconButton>
                  </Tooltip>
                  <Tooltip title={isMe(u) ? 'Sami sebe smazat nelze' : users.length === 1 ? 'Poslední uživatel' : 'Smazat'}>
                    <span>
                      <IconButton size="small" disabled={isMe(u) || users.length === 1} onClick={() => setToDelete(u)} aria-label={`Smazat ${u.username}`}>
                        <DeleteIcon fontSize="small" />
                      </IconButton>
                    </span>
                  </Tooltip>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>

      {/* key: a fresh form for every opening */}
      {dialog && <UserDialog key={dialog.user?.username ?? '+'} open user={dialog.user} onClose={() => setDialog(null)} />}

      <Dialog open={!!toDelete} onClose={() => setToDelete(null)}>
        <DialogTitle>Smazat uživatele?</DialogTitle>
        <DialogContent>
          <DialogContentText>
            Uživatel <b>{toDelete?.username}</b> se už nebude moci přihlásit. Tuto akci nelze vrátit.
          </DialogContentText>
          {del.error && <Alert severity="error" sx={{ mt: 2 }}>{del.error.message}</Alert>}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setToDelete(null)}>Zrušit</Button>
          <Button color="error" variant="contained" disabled={del.isPending}
            onClick={() => toDelete && del.mutate(toDelete.username, { onSuccess: () => setToDelete(null) })}>
            Smazat
          </Button>
        </DialogActions>
      </Dialog>
    </Card>
  );
}
