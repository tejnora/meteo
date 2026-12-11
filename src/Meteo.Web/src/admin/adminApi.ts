import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { UpdateState } from '../api/types';

export interface Session {
  username: string;
  isDefaultPassword: boolean;
}

export interface AdminUser {
  username: string;
  createdUtc: string;
  lastLoginUtc: string | null;
  isDefaultPassword: boolean;
}

export interface UpdateRecord {
  startUtc: string;
  endUtc: string;
  durationSeconds: number;
  ok: boolean;
  error: string | null;
  trigger: string;
  models: string | null;
}

export interface AdminStatus {
  update: UpdateState & { startedUtc: string | null; trigger: string | null };
  forecastCreatedUtc: string | null;
  modelRuns: string | null;
  lastUpdate: UpdateRecord | null;
  lastSuccessfulUpdate: UpdateRecord | null;
  history: UpdateRecord[];
  schedule: string[];
  autoUpdateEnabled: boolean;
  nextUpdateUtc: string | null;
  timeZone: string;
  version: string;
  aerodromes: { running: boolean; count: number; importedUtc: string | null; wef: string | null; lastError: string | null; trigger: string | null };
  airspaces: AirspaceState;
  turnpoints: TurnpointState;
  mapPoints: TurnpointState;
}

export interface Turnpoint {
  name: string;
  code: string | null;
  lat: number;
  lon: number;
  elevationM: number | null;
}

export interface TurnpointState {
  fileName: string | null;
  uploadedUtc: string | null;
  uploadedBy: string | null;
  points: Turnpoint[];
  warnings: string[];
}

export interface AirspaceState {
  fileName: string | null;
  uploadedUtc: string | null;
  uploadedBy: string | null;
  effective: string | null;
  count: number;
  shown: number;
  maxHeightM: number | null;
  warnings: string[];
}

/** Error with the server's message (problem details "detail"). */
export class ApiError extends Error {
  constructor(message: string, readonly status: number) {
    super(message);
  }
}

async function request<T>(method: string, url: string, body?: unknown): Promise<T> {
  const raw = body instanceof Blob;
  const r = await fetch(url, {
    method,
    headers: body !== undefined ? { 'Content-Type': raw ? 'application/octet-stream' : 'application/json' } : undefined,
    body: body === undefined ? undefined : raw ? body : JSON.stringify(body),
    credentials: 'same-origin',
  });
  if (!r.ok) {
    let message = `${r.status} ${r.statusText}`;
    try {
      const p = await r.json();
      if (p?.detail) message = p.detail;
    } catch {
      /* not JSON */
    }
    if (r.status === 429) message = 'Příliš mnoho pokusů – zkuste to za pár minut.';
    throw new ApiError(message, r.status);
  }
  return (r.status === 204 || r.status === 202 ? undefined : await r.json()) as T;
}

const keys = { session: ['admin', 'session'], status: ['admin', 'status'], users: ['admin', 'users'] };

/** Current admin session; null when not logged in. */
export function useSession() {
  return useQuery({
    queryKey: keys.session,
    queryFn: async () => {
      try {
        return await request<Session>('GET', '/api/admin/me');
      } catch (e) {
        if (e instanceof ApiError && e.status === 401) return null;
        throw e;
      }
    },
    retry: false,
  });
}

/** Any 401 means the session ended (e.g. the password was changed elsewhere) – back to the login form. */
function useOnAuthError() {
  const client = useQueryClient();
  return (e: unknown) => {
    if (e instanceof ApiError && e.status === 401) client.setQueryData(keys.session, null);
  };
}

export function useStatus(enabled: boolean) {
  const onError = useOnAuthError();
  return useQuery({
    queryKey: keys.status,
    queryFn: () => request<AdminStatus>('GET', '/api/admin/status').catch((e) => (onError(e), Promise.reject(e))),
    enabled,
    refetchInterval: (q) => (q.state.data?.update.running ? 2000 : 15_000),
  });
}

export function useUsers(enabled: boolean) {
  const onError = useOnAuthError();
  return useQuery({
    queryKey: keys.users,
    queryFn: () => request<AdminUser[]>('GET', '/api/admin/users').catch((e) => (onError(e), Promise.reject(e))),
    enabled,
  });
}

export function useLogin() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (v: { username: string; password: string }) => request<Session>('POST', '/api/admin/login', v),
    onSuccess: (s) => client.setQueryData(keys.session, s),
  });
}

export function useLogout() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: () => request<void>('POST', '/api/admin/logout'),
    onSettled: () => {
      client.removeQueries({ queryKey: ['admin'] });
      client.setQueryData(keys.session, null);
    },
  });
}

/** Wraps a mutation: refreshes the given queries afterwards and logs out on 401. */
function useAdminMutation<V, R>(fn: (v: V) => Promise<R>, refresh: (readonly string[])[]) {
  const client = useQueryClient();
  const onAuthError = useOnAuthError();
  return useMutation<R, Error, V>({
    mutationFn: fn,
    onError: onAuthError,
    onSuccess: () => refresh.forEach((k) => client.invalidateQueries({ queryKey: k })),
  });
}

export const useStartUpdate = () => useAdminMutation(() => request<void>('POST', '/api/admin/update'), [keys.status]);

export const useSaveSchedule = () =>
  useAdminMutation((times: string[]) => request<void>('PUT', '/api/admin/schedule', { times }), [keys.status]);

export const useCreateUser = () =>
  useAdminMutation((v: { username: string; password: string }) => request<AdminUser>('POST', '/api/admin/users', v), [keys.users]);

export const useUpdateUser = () =>
  useAdminMutation(
    (v: { username: string; newUsername?: string; newPassword?: string }) =>
      request<AdminUser>('PUT', `/api/admin/users/${encodeURIComponent(v.username)}`, { newUsername: v.newUsername, newPassword: v.newPassword }),
    [keys.users, keys.session],
  );

export const useDeleteUser = () =>
  useAdminMutation((username: string) => request<void>('DELETE', `/api/admin/users/${encodeURIComponent(username)}`), [keys.users]);

/** The OpenAir file is sent as it is (bytes) – the server detects UTF-8 or Windows-1250. */
export const useUploadAirspaces = () =>
  useAdminMutation((file: File) => request<AirspaceState>('POST', `/api/admin/airspaces?name=${encodeURIComponent(file.name)}`, file), [keys.status]);

export const useSaveAirspaceHeight = () =>
  useAdminMutation((maxHeightM: number | null) => request<void>('PUT', '/api/admin/airspaces/settings', { maxHeightM }), [keys.status]);

export const useDeleteAirspaces = () => useAdminMutation(() => request<void>('DELETE', '/api/admin/airspaces'), [keys.status]);

/** The SeeYou .cup file is sent as it is (bytes) – the server detects UTF-8 or Windows-1250. */
/** "turnpoints" = turn points of the ridge forecast, "mappoints" = general turn points of the map. */
export type TurnpointSet = 'turnpoints' | 'mappoints';

export const useUploadTurnpoints = (set: TurnpointSet) =>
  useAdminMutation((file: File) => request<TurnpointState>('POST', `/api/admin/${set}?name=${encodeURIComponent(file.name)}`, file), [keys.status]);

export const useDeleteTurnpoints = (set: TurnpointSet) => useAdminMutation(() => request<void>('DELETE', `/api/admin/${set}`), [keys.status]);

export const useImportAerodromes = () => useAdminMutation(() => request<void>('POST', '/api/admin/aerodromes/import'), [keys.status]);
