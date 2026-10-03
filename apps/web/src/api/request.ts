import { sessionChangedEvent } from './sessionEvents';

export class ApiRequestError extends Error {
  readonly status: number | null;

  constructor(message: string, status: number | null = null, options?: ErrorOptions) {
    super(message, options);
    this.name = 'ApiRequestError';
    this.status = status;
  }
}

export class ApiResponseError extends Error {
  constructor(message: string, options?: ErrorOptions) {
    super(message, options);
    this.name = 'ApiResponseError';
  }
}

function operationLabel(operation: string): string {
  return operation.endsWith('.') ? operation : `${operation}.`;
}

function requestErrorMessage(operation: string, status: number): string {
  const label = operationLabel(operation);

  if (status === 401) {
    if (operation === 'signing in') {
      return `The password was not accepted (HTTP 401). Check it and try again.`;
    }

    if (operation === 'creating the owner account') {
      return `The bootstrap secret was not accepted (HTTP 401). Check it and try again.`;
    }

    return `Your session has expired or is not signed in (HTTP 401). ${label} Sign in again.`;
  }

  if (status === 403) {
    if (operation === 'creating the owner account') {
      return `The bootstrap secret was not accepted (HTTP 403). Check it and try again.`;
    }

    return `The server did not authorize this request (HTTP 403). ${label} Refresh the page and sign in again if needed.`;
  }

  if (status === 409) {
    return `The server rejected this because its state changed (HTTP 409). ${label} Refresh and try again.`;
  }

  if (status === 429) {
    return `The server is limiting requests (HTTP 429). ${label} Wait a moment and try again.`;
  }

  if (status >= 500) {
    return `The server could not complete this request (HTTP ${status}). ${label} Try again.`;
  }

  return `The server rejected this request (HTTP ${status}). ${label} Check the form and try again.`;
}

async function request(endpoint: string, operation: string, init: RequestInit): Promise<Response> {
  try {
    const response = await fetch(endpoint, {
      ...init,
      credentials: 'same-origin',
    });

    if (!response.ok) {
      if (
        (response.status === 401 || response.status === 403) &&
        !endpoint.startsWith('/api/auth/') &&
        !endpoint.startsWith('/api/setup')
      )
        window.dispatchEvent(new Event(sessionChangedEvent));
      let detail: string | undefined;
      try {
        const problem: unknown = await response.json();
        if (
          problem &&
          typeof problem === 'object' &&
          'detail' in problem &&
          typeof problem.detail === 'string'
        ) {
          detail = problem.detail;
        }
      } catch {
        /* Status-based errors also cover empty responses. */
      }
      throw new ApiRequestError(
        detail
          ? `${detail} (HTTP ${response.status}).`
          : requestErrorMessage(operation, response.status),
        response.status,
      );
    }

    return response;
  } catch (error) {
    if (error instanceof ApiRequestError) {
      throw error;
    }

    if (error instanceof DOMException && error.name === 'AbortError') {
      throw error;
    }

    throw new ApiRequestError(
      `The server could not be reached while ${operationLabel(operation)} Check that it is running and try again.`,
      null,
      { cause: error },
    );
  }
}

export async function requestJson<T>(
  endpoint: string,
  operation: string,
  init: RequestInit,
  parse: (value: unknown) => T,
): Promise<T> {
  const response = await request(endpoint, operation, init);
  let payload: unknown;

  try {
    payload = await response.json();
  } catch (error) {
    throw new ApiResponseError(`The server returned unreadable JSON for ${operation}.`, {
      cause: error,
    });
  }

  return parse(payload);
}

export async function requestVoid(
  endpoint: string,
  operation: string,
  init: RequestInit,
): Promise<void> {
  await request(endpoint, operation, init);
}

export async function requestBytes(
  endpoint: string,
  operation: string,
  init: RequestInit = {},
): Promise<Uint8Array> {
  return new Uint8Array(await (await request(endpoint, operation, init)).arrayBuffer());
}

export function describeApiError(error: unknown): string {
  if (error instanceof ApiRequestError || error instanceof ApiResponseError) {
    return error.message;
  }

  if (error instanceof Error) {
    return error.message;
  }

  return 'The server could not be reached. Check that it is running and try again.';
}
