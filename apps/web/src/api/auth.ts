import type { SessionResponse, SetupStatusResponse } from '@skills-sync/api-client';
import { requestJson, requestVoid } from './request';

export type { SessionResponse, SetupStatusResponse } from '@skills-sync/api-client';

export const SETUP_STATUS_ENDPOINT = '/api/setup/status';
export const SETUP_ENDPOINT = '/api/setup';
export const SESSION_ENDPOINT = '/api/auth/session';
export const LOGIN_ENDPOINT = '/api/auth/login';
export const LOGOUT_ENDPOINT = '/api/auth/logout';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isNullableString(value: unknown): value is string | null {
  return value === null || typeof value === 'string';
}

export function parseSetupStatusResponse(value: unknown): SetupStatusResponse {
  if (!isRecord(value) || typeof value.isConfigured !== 'boolean') {
    throw new Error('The server returned an invalid setup status response.');
  }

  return { isConfigured: value.isConfigured };
}

export function parseSessionResponse(value: unknown): SessionResponse {
  if (
    !isRecord(value) ||
    typeof value.isAuthenticated !== 'boolean' ||
    !isNullableString(value.expiresAt) ||
    !isNullableString(value.csrfToken)
  ) {
    throw new Error('The server returned an invalid session response.');
  }

  return {
    isAuthenticated: value.isAuthenticated,
    expiresAt: value.expiresAt,
    csrfToken: value.csrfToken,
  };
}

export function fetchSetupStatus(signal?: AbortSignal): Promise<SetupStatusResponse> {
  return requestJson(
    SETUP_STATUS_ENDPOINT,
    'checking server setup',
    { headers: { Accept: 'application/json' }, signal },
    parseSetupStatusResponse,
  );
}

export function setupAccount(
  bootstrapSecret: string,
  password: string,
  signal?: AbortSignal,
): Promise<void> {
  return requestVoid(SETUP_ENDPOINT, 'creating the owner account', {
    method: 'POST',
    headers: {
      Accept: 'application/json',
      'Content-Type': 'application/json',
      'X-SkillSync-Bootstrap': bootstrapSecret,
    },
    body: JSON.stringify({ bootstrapSecret, password }),
    signal,
  });
}

export function fetchSession(signal?: AbortSignal): Promise<SessionResponse> {
  return requestJson(
    SESSION_ENDPOINT,
    'checking your session',
    { headers: { Accept: 'application/json' }, signal },
    parseSessionResponse,
  );
}

export function login(password: string, signal?: AbortSignal): Promise<void> {
  return requestVoid(LOGIN_ENDPOINT, 'signing in', {
    method: 'POST',
    headers: {
      Accept: 'application/json',
      'Content-Type': 'application/json',
    },
    body: JSON.stringify({ password }),
    signal,
  });
}

export function logout(csrfToken: string, signal?: AbortSignal): Promise<void> {
  return requestVoid(LOGOUT_ENDPOINT, 'signing out', {
    method: 'POST',
    headers: {
      Accept: 'application/json',
      'X-CSRF-Token': csrfToken,
    },
    signal,
  });
}
