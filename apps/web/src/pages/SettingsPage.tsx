import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type FormEvent } from 'react';
import {
  fetchStreamSettings,
  STREAM_SETTINGS_POLL_INTERVAL,
  STREAM_SETTINGS_QUERY_KEY,
  updateStreamSettings,
  type StreamEntry,
  type StreamSettingsResponse,
} from '../api/streams';
import { ApiRequestError, describeApiError } from '../api/request';
import styles from './SettingsPage.module.css';

type SettingsPageProps = {
  csrfToken: string | null;
  onSessionExpired?: () => void;
};

type DraftState = {
  revision: StreamSettingsResponse['revision'];
  streams: StreamEntry[];
};

type SaveInput = {
  expectedRevision: StreamSettingsResponse['revision'];
  streams: StreamEntry[];
};

type StreamField = 'platform' | 'url';

function sameStreams(left: StreamEntry[], right: StreamEntry[]): boolean {
  return (
    left.length === right.length &&
    left.every(
      (stream, index) =>
        stream.id === right[index]?.id &&
        stream.platform === right[index]?.platform &&
        stream.url === right[index]?.url,
    )
  );
}

function isHttpsUrl(value: string): boolean {
  try {
    const url = new URL(value.trim());
    return (
      url.protocol === 'https:' &&
      url.hostname.length > 0 &&
      url.username.length === 0 &&
      url.password.length === 0
    );
  } catch {
    return false;
  }
}

function streamError(stream: StreamEntry, index: number, streams: StreamEntry[]): string | null {
  if (stream.id.trim().length === 0) {
    return `Stream ${index + 1} needs an identifier.`;
  }

  if (
    streams.some(
      (candidate, candidateIndex) => candidateIndex !== index && candidate.id === stream.id,
    )
  ) {
    return `Stream ${index + 1} has the same identifier as another stream.`;
  }

  if (stream.platform.trim().length === 0) {
    return `Stream ${index + 1} needs a platform label.`;
  }

  if (stream.platform.trim().length > 40) {
    return `Stream ${index + 1} platform labels must be 40 characters or fewer.`;
  }

  const url = stream.url.trim();
  if (url.length > 2048) {
    return `Stream ${index + 1} embed URLs must be 2048 characters or fewer.`;
  }

  if (url.length > 0 && !isHttpsUrl(url)) {
    return `Stream ${index + 1} needs an HTTPS embed URL without credentials, or leave the URL blank.`;
  }

  return null;
}

function validateStreams(streams: StreamEntry[]): string | null {
  if (streams.length > 12) {
    return 'You can configure up to 12 livestreams.';
  }

  for (const [index, stream] of streams.entries()) {
    const error = streamError(stream, index, streams);
    if (error !== null) {
      return error;
    }
  }

  return null;
}

function createStreamId(): string {
  if (typeof globalThis.crypto?.randomUUID === 'function') {
    return globalThis.crypto.randomUUID();
  }

  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (character) => {
    const random = Math.floor(Math.random() * 16);
    const value = character === 'x' ? random : (random & 0x3) | 0x8;
    return value.toString(16);
  });
}

function isUnauthorized(error: unknown): boolean {
  return error instanceof ApiRequestError && error.status === 401;
}

function StreamRow({
  stream,
  index,
  total,
  disabled,
  onChange,
  onMove,
  onRemove,
}: {
  stream: StreamEntry;
  index: number;
  total: number;
  disabled: boolean;
  onChange: (field: StreamField, value: string) => void;
  onMove: (direction: -1 | 1) => void;
  onRemove: () => void;
}) {
  const platformId = `stream-platform-${index}`;
  const urlId = `stream-url-${index}`;
  const rowError = streamError(stream, index, [stream]);
  const urlError = rowError?.includes('HTTPS embed URL') || rowError?.includes('embed URLs');

  return (
    <fieldset className={styles.streamRow}>
      <legend>Stream {index + 1}</legend>
      <div className={styles.rowActions}>
        <button
          aria-label={`Move stream ${index + 1} up`}
          className={styles.iconButton}
          disabled={disabled || index === 0}
          type="button"
          onClick={() => onMove(-1)}
        >
          Move up
        </button>
        <button
          aria-label={`Move stream ${index + 1} down`}
          className={styles.iconButton}
          disabled={disabled || index === total - 1}
          type="button"
          onClick={() => onMove(1)}
        >
          Move down
        </button>
        <button
          className={styles.removeButton}
          disabled={disabled}
          type="button"
          onClick={onRemove}
        >
          Remove
        </button>
      </div>

      <div className={styles.fields}>
        <div className={styles.field}>
          <label htmlFor={platformId}>Platform label</label>
          <input
            id={platformId}
            maxLength={40}
            name={platformId}
            required
            type="text"
            value={stream.platform}
            onChange={(event) => onChange('platform', event.target.value)}
          />
        </div>
        <div className={styles.field}>
          <label htmlFor={urlId}>HTTPS embed URL</label>
          <input
            aria-invalid={urlError || undefined}
            aria-describedby={urlError ? `${urlId}-hint` : undefined}
            id={urlId}
            maxLength={2048}
            name={urlId}
            placeholder="https://…"
            type="url"
            value={stream.url}
            onChange={(event) => onChange('url', event.target.value)}
          />
          {urlError && (
            <p className={styles.fieldError} id={`${urlId}-hint`}>
              Use an HTTPS URL without credentials, or leave this field blank to hide the tab.
            </p>
          )}
        </div>
      </div>
    </fieldset>
  );
}

function LoadingState() {
  return (
    <section className={styles.statePanel} aria-busy="true" aria-live="polite" role="status">
      <h2>Loading livestream settings</h2>
      <p>Reading the owner configuration from the server.</p>
    </section>
  );
}

export function SettingsPage({ csrfToken, onSessionExpired }: SettingsPageProps) {
  const queryClient = useQueryClient();
  const settingsQuery = useQuery({
    queryKey: STREAM_SETTINGS_QUERY_KEY,
    queryFn: ({ signal }) => fetchStreamSettings(signal),
    refetchInterval: STREAM_SETTINGS_POLL_INTERVAL,
    refetchIntervalInBackground: false,
    retry: false,
  });
  const [localDraft, setLocalDraft] = useState<DraftState | null>(null);
  const [validationError, setValidationError] = useState<string | null>(null);

  const serverSettings = settingsQuery.data;
  const draftIsDirty =
    localDraft !== null &&
    serverSettings !== undefined &&
    !sameStreams(localDraft.streams, serverSettings.streams);
  const streams = draftIsDirty ? localDraft.streams : (serverSettings?.streams ?? []);
  const expectedRevision = draftIsDirty ? localDraft.revision : (serverSettings?.revision ?? null);

  const saveMutation = useMutation({
    mutationFn: ({ expectedRevision: revision, streams: nextStreams }: SaveInput) => {
      if (csrfToken === null) {
        throw new Error(
          'Your session did not include a CSRF token. Refresh the page and sign in again.',
        );
      }

      return updateStreamSettings(revision, nextStreams, csrfToken);
    },
    onError: (error) => {
      if (isUnauthorized(error)) {
        onSessionExpired?.();
      }

      if (error instanceof ApiRequestError && error.status === 409) {
        void queryClient.invalidateQueries({ queryKey: STREAM_SETTINGS_QUERY_KEY });
      }
    },
    onSuccess: (updated) => {
      queryClient.setQueryData(STREAM_SETTINGS_QUERY_KEY, updated);
      setLocalDraft(null);
      setValidationError(null);
    },
  });

  useEffect(() => {
    if (isUnauthorized(settingsQuery.error) || isUnauthorized(saveMutation.error)) {
      onSessionExpired?.();
    }
  }, [onSessionExpired, saveMutation.error, settingsQuery.error]);

  function updateDraft(change: (current: StreamEntry[]) => StreamEntry[]) {
    if (serverSettings === undefined) {
      return;
    }

    const baseStreams =
      draftIsDirty && localDraft !== null ? localDraft.streams : serverSettings.streams;
    const baseRevision =
      draftIsDirty && localDraft !== null ? localDraft.revision : serverSettings.revision;
    setLocalDraft({ revision: baseRevision, streams: change(baseStreams) });
    setValidationError(null);
  }

  function updateStream(index: number, field: StreamField, value: string) {
    updateDraft((current) =>
      current.map((stream, streamIndex) =>
        streamIndex === index ? { ...stream, [field]: value } : stream,
      ),
    );
  }

  function moveStream(index: number, direction: -1 | 1) {
    updateDraft((current) => {
      const nextIndex = index + direction;
      if (nextIndex < 0 || nextIndex >= current.length) {
        return current;
      }

      const next = [...current];
      const [moved] = next.splice(index, 1);
      next.splice(nextIndex, 0, moved);
      return next;
    });
  }

  function addStream() {
    updateDraft((current) => [...current, { id: createStreamId(), platform: '', url: '' }]);
  }

  function removeStream(index: number) {
    updateDraft((current) => current.filter((_, streamIndex) => streamIndex !== index));
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (expectedRevision === null) {
      return;
    }

    const error = validateStreams(streams);
    if (error !== null) {
      setValidationError(error);
      return;
    }

    const normalizedStreams = streams.map((stream) => ({
      ...stream,
      platform: stream.platform.trim(),
      url: stream.url.trim(),
    }));
    saveMutation.mutate({ expectedRevision, streams: normalizedStreams });
  }

  if (settingsQuery.isPending) {
    return (
      <div className={styles.page}>
        <header className={styles.pageHeader}>
          <h1>Settings</h1>
          <p>Manage the livestream tabs shown to signed-in users.</p>
        </header>
        <LoadingState />
      </div>
    );
  }

  if (settingsQuery.isError && serverSettings === undefined) {
    return (
      <div className={styles.page}>
        <header className={styles.pageHeader}>
          <h1>Settings</h1>
          <p>Manage the livestream tabs shown to signed-in users.</p>
        </header>
        <section className={`${styles.statePanel} ${styles.statePanelError}`} role="alert">
          <h2>Livestream settings unavailable</h2>
          <p>{describeApiError(settingsQuery.error)}</p>
          <button
            className={styles.secondaryButton}
            type="button"
            onClick={() => void settingsQuery.refetch()}
          >
            Try again
          </button>
        </section>
      </div>
    );
  }

  return (
    <div className={styles.page}>
      <header className={styles.pageHeader}>
        <div>
          <h1>Settings</h1>
          <p>Manage the livestream tabs shown to signed-in users.</p>
        </div>
      </header>

      <section className={styles.panel} aria-labelledby="stream-settings-heading">
        <div className={styles.panelHeader}>
          <div>
            <h2 id="stream-settings-heading">Livestream tabs</h2>
            <p>Use an HTTPS embed URL. Entries with a blank URL stay saved but remain hidden.</p>
          </div>
          <button
            className={styles.secondaryButton}
            disabled={streams.length >= 12 || saveMutation.isPending}
            type="button"
            onClick={addStream}
          >
            Add livestream
          </button>
        </div>

        {settingsQuery.isError && (
          <p className={styles.syncWarning} role="status">
            The latest server settings could not be loaded. Your current form is still available.
          </p>
        )}

        {draftIsDirty &&
          serverSettings !== undefined &&
          localDraft !== null &&
          localDraft.revision !== serverSettings.revision && (
            <div className={styles.changeNotice} role="status">
              <p>The server changed these settings while you were editing.</p>
              <button
                className={styles.textButton}
                type="button"
                onClick={() => {
                  setLocalDraft(null);
                  setValidationError(null);
                  saveMutation.reset();
                }}
              >
                Use latest server settings
              </button>
            </div>
          )}

        <form className={styles.form} noValidate onSubmit={handleSubmit}>
          {streams.length > 0 ? (
            <div className={styles.streamList}>
              {streams.map((stream, index) => (
                <StreamRow
                  disabled={saveMutation.isPending}
                  index={index}
                  key={stream.id}
                  stream={stream}
                  total={streams.length}
                  onChange={(field, value) => updateStream(index, field, value)}
                  onMove={(direction) => moveStream(index, direction)}
                  onRemove={() => removeStream(index)}
                />
              ))}
            </div>
          ) : (
            <p className={styles.emptyState}>
              No livestreams configured. Add one when you are ready.
            </p>
          )}

          {validationError && (
            <p className={styles.error} role="alert">
              {validationError}
            </p>
          )}
          {saveMutation.isError && !validationError && (
            <p className={styles.error} role="alert">
              {describeApiError(saveMutation.error)}
            </p>
          )}
          {saveMutation.isSuccess && !draftIsDirty && (
            <p className={styles.success} role="status">
              Livestream settings saved.
            </p>
          )}

          <div className={styles.formFooter}>
            <span className={styles.revision}>
              Revision {expectedRevision === null ? 'n/a' : expectedRevision}
            </span>
            <button
              className={styles.primaryButton}
              disabled={saveMutation.isPending || expectedRevision === null}
              type="submit"
            >
              {saveMutation.isPending ? 'Saving…' : 'Save settings'}
            </button>
          </div>
        </form>
      </section>
    </div>
  );
}
