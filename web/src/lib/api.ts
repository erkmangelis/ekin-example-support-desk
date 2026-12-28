// Every call to the API goes through here: the demo session header, the agent's token, the desk the
// agent works in (Ekin's X-Organization-Id header), and problem responses turned into errors.

import type { SampleAccount } from './types';

const DEMO_KEY = 'desk.demo';
const TOKEN_KEY = 'desk.token';
const DESK_KEY = 'desk.current';

export interface DemoSession { id: string; accounts: SampleAccount[]; password: string; idleMinutes: number }

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly code?: string, readonly errors?: Record<string, string[]>) {
    super(message);
  }
}

let demo: DemoSession | null = read<DemoSession>(DEMO_KEY);
let onExpired: (() => void) | null = null;
let onSignedOut: (() => void) | null = null;

function read<T>(key: string): T | null {
  try {
    const raw = sessionStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : null;
  } catch {
    return null;
  }
}

/** The demo copy this tab uses. sessionStorage is per tab, so a new tab gets a new copy. */
export const demoSession = () => demo;

/** Asks for a private copy of the demo once per tab; false when the server is not a demo (404). */
export async function startDemo(force = false): Promise<boolean> {
  if (demo && !force) return true;
  const response = await fetch('/v1/demo/sessions', { method: 'POST' });
  if (response.status === 404) return false;
  if (!response.ok) throw await toError(response);
  demo = (await response.json()) as DemoSession;
  sessionStorage.setItem(DEMO_KEY, JSON.stringify(demo));
  sessionStorage.removeItem(TOKEN_KEY);
  sessionStorage.removeItem(DESK_KEY);
  return true;
}

export const onDemoExpired = (handler: () => void) => { onExpired = handler; };
export const onSignOut = (handler: () => void) => { onSignedOut = handler; };

export const token = () => sessionStorage.getItem(TOKEN_KEY);
export function setToken(value: string | null) {
  if (value) sessionStorage.setItem(TOKEN_KEY, value);
  else { sessionStorage.removeItem(TOKEN_KEY); sessionStorage.removeItem(DESK_KEY); }
}

export const currentDesk = () => sessionStorage.getItem(DESK_KEY);
export const setCurrentDesk = (organizationId: string) => sessionStorage.setItem(DESK_KEY, organizationId);

async function toError(response: Response): Promise<ApiError> {
  let body: { title?: string; detail?: string; code?: string; errors?: Record<string, string[]> } = {};
  try {
    body = await response.json();
  } catch {
    // Not JSON: keep the status text.
  }
  const fromErrors = body.errors ? Object.values(body.errors).flat()[0] : undefined;
  const message = fromErrors ?? body.detail ?? body.title ?? (response.statusText || 'Something went wrong.');
  return new ApiError(message, response.status, body.code, body.errors);
}

function headersFor(init: RequestInit): Headers {
  const headers = new Headers(init.headers);
  if (demo) headers.set('X-Demo-Session', demo.id);
  const bearer = token();
  if (bearer) headers.set('Authorization', `Bearer ${bearer}`);
  const desk = currentDesk();
  if (desk && bearer && !headers.has('X-Organization-Id')) headers.set('X-Organization-Id', desk);
  return headers;
}

async function send(path: string, init: RequestInit & { json?: unknown } = {}): Promise<Response> {
  const headers = headersFor(init);
  let body = init.body;
  if (init.json !== undefined) {
    headers.set('Content-Type', 'application/json');
    body = JSON.stringify(init.json);
  }
  let response: Response;
  try {
    response = await fetch(path, { ...init, headers, body });
  } catch {
    throw new ApiError('Could not reach the server. Check your connection and try again.', 0);
  }
  if (response.status === 410 && demo) onExpired?.();
  if (response.status === 401 && token()) {
    setToken(null);
    onSignedOut?.();
  }
  if (!response.ok) throw await toError(response);
  return response;
}

export async function api<T>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const response = await send(path, init);
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

/** A multipart form with text fields and files, for opening a ticket or replying. */
export function form(fields: Record<string, string | boolean | undefined>, files: File[]): FormData {
  const data = new FormData();
  for (const [key, value] of Object.entries(fields)) {
    if (value !== undefined) data.append(key, String(value));
  }
  files.forEach((file) => data.append('files', file, file.name));
  return data;
}

/** Downloads a file the API serves (it needs the same headers, so a plain link would not do). */
export async function download(path: string, fileName: string) {
  const response = await send(path);
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** The live event stream for the signed-in agent. EventSource cannot send headers, so the token and demo go in the query. */
export function liveEvents(onEvent: (type: string, data: { organizationId?: string; ticket?: { organizationId: string } }) => void): () => void {
  const bearer = token();
  if (!bearer) return () => {};
  const query = new URLSearchParams({ access_token: bearer });
  if (demo) query.set('demo', demo.id);
  const source = new EventSource(`/v1/realtime/events?${query}`);
  const types = ['ticket.created', 'ticket.updated', 'ticket.message'];
  const listener = (event: MessageEvent<string>) => {
    try {
      onEvent(event.type, JSON.parse(event.data).data);
    } catch {
      // Ignore a frame that is not ours.
    }
  };
  types.forEach((type) => source.addEventListener(type, listener as EventListener));
  return () => source.close();
}
