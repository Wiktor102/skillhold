import type { BootstrapResponse } from '@skills-sync/api-client';

export const BOOTSTRAP_ENDPOINT = '/api/bootstrap';

type ProtocolShape = BootstrapResponse['protocol'];

export class BootstrapRequestError extends Error {
  readonly status: number | null;

  constructor(message: string, status: number | null = null, options?: ErrorOptions) {
    super(message, options);
    this.name = 'BootstrapRequestError';
    this.status = status;
  }
}

export class BootstrapResponseError extends Error {
  constructor(message: string, options?: ErrorOptions) {
    super(message, options);
    this.name = 'BootstrapResponseError';
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isProtocol(value: unknown): value is ProtocolShape {
  if (!isRecord(value)) {
    return false;
  }

  return (
    Number.isInteger(value.minimum) &&
    Number.isInteger(value.maximum) &&
    Number.isInteger(value.preferred)
  );
}

function isBootstrapResponse(value: unknown): value is BootstrapResponse {
  if (!isRecord(value)) {
    return false;
  }

  return (
    typeof value.serverVersion === 'string' &&
    isProtocol(value.protocol) &&
    Array.isArray(value.capabilities) &&
    value.capabilities.every((capability) => typeof capability === 'string')
  );
}

export function parseBootstrapResponse(value: unknown): BootstrapResponse {
  if (!isBootstrapResponse(value)) {
    throw new BootstrapResponseError(
      'The server returned an invalid bootstrap response. Expected serverVersion, protocol, and capabilities.',
    );
  }

  return value;
}

export async function fetchBootstrap(signal?: AbortSignal): Promise<BootstrapResponse> {
  let response: Response;

  try {
    response = await fetch(BOOTSTRAP_ENDPOINT, {
      headers: { Accept: 'application/json' },
      signal,
    });
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') {
      throw error;
    }

    throw new BootstrapRequestError(
      'The server could not be reached. Check that it is running and try again.',
      null,
      { cause: error },
    );
  }

  if (!response.ok) {
    const status = response.status;
    const detail = response.statusText ? ` ${response.statusText}` : '';
    throw new BootstrapRequestError(
      `The server rejected the bootstrap request with HTTP ${status}.${detail}`,
      status,
    );
  }

  let payload: unknown;

  try {
    payload = await response.json();
  } catch (error) {
    throw new BootstrapResponseError(
      'The server returned unreadable JSON for the bootstrap response.',
      {
        cause: error,
      },
    );
  }

  return parseBootstrapResponse(payload);
}

export function describeBootstrapError(error: unknown): string {
  if (error instanceof BootstrapRequestError) {
    if (error.status === 404) {
      return 'The server does not expose /api/bootstrap yet. Start the server with the foundation API enabled, then try again.';
    }

    if (error.status !== null) {
      return `${error.message} Confirm the server URL and try again.`;
    }

    return error.message;
  }

  if (error instanceof BootstrapResponseError) {
    return error.message;
  }

  return 'The server could not be reached. Check that it is running and try again.';
}
