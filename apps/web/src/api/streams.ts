import type {
  StreamEntry,
  StreamSettingsResponse,
  UpdateStreamSettingsRequest,
} from '@skillhold/api-client';
import { requestJson } from './request';

export type {
  StreamEntry,
  StreamSettingsResponse,
  UpdateStreamSettingsRequest,
} from '@skillhold/api-client';

export const STREAM_SETTINGS_ENDPOINT = '/api/settings/streams';
export const STREAM_SETTINGS_QUERY_KEY = ['stream-settings'] as const;
export const STREAM_SETTINGS_POLL_INTERVAL = 15_000;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isRevision(value: unknown): value is StreamSettingsResponse['revision'] {
  return (
    (typeof value === 'number' && Number.isSafeInteger(value) && value >= 0) ||
    (typeof value === 'string' && /^(?:0|[1-9]\d*)$/.test(value))
  );
}

function isStreamEntry(value: unknown): value is StreamEntry {
  return (
    isRecord(value) &&
    typeof value.id === 'string' &&
    typeof value.platform === 'string' &&
    typeof value.url === 'string'
  );
}

export function parseStreamSettingsResponse(value: unknown): StreamSettingsResponse {
  if (
    !isRecord(value) ||
    !isRevision(value.revision) ||
    !Array.isArray(value.streams) ||
    !value.streams.every(isStreamEntry)
  ) {
    throw new Error('The server returned invalid livestream settings.');
  }

  return {
    revision: value.revision,
    streams: value.streams,
  };
}

export function fetchStreamSettings(signal?: AbortSignal): Promise<StreamSettingsResponse> {
  return requestJson(
    STREAM_SETTINGS_ENDPOINT,
    'loading livestream settings',
    { headers: { Accept: 'application/json' }, signal },
    parseStreamSettingsResponse,
  );
}

export function updateStreamSettings(
  expectedRevision: UpdateStreamSettingsRequest['expectedRevision'],
  streams: StreamEntry[],
  csrfToken: string,
): Promise<StreamSettingsResponse> {
  const request: UpdateStreamSettingsRequest = { expectedRevision, streams };

  return requestJson(
    STREAM_SETTINGS_ENDPOINT,
    'saving livestream settings',
    {
      method: 'PUT',
      headers: {
        Accept: 'application/json',
        'Content-Type': 'application/json',
        'X-CSRF-Token': csrfToken,
      },
      body: JSON.stringify(request),
    },
    parseStreamSettingsResponse,
  );
}
