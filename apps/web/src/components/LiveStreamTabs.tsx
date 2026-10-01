import { useQuery } from '@tanstack/react-query';
import { useId, useRef, useState } from 'react';
import {
  fetchStreamSettings,
  STREAM_SETTINGS_POLL_INTERVAL,
  STREAM_SETTINGS_QUERY_KEY,
  type StreamEntry,
} from '../api/streams';
import styles from './LiveStreamTabs.module.css';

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

function isEmbeddableStream(stream: StreamEntry): boolean {
  return stream.url.trim().length > 0 && isHttpsUrl(stream.url);
}

function streamLabel(stream: StreamEntry): string {
  const label = stream.platform.trim();
  return label.length > 0 ? label : 'Live stream';
}

export function LiveStreamTabs() {
  const streamSettingsQuery = useQuery({
    queryKey: STREAM_SETTINGS_QUERY_KEY,
    queryFn: ({ signal }) => fetchStreamSettings(signal),
    refetchInterval: STREAM_SETTINGS_POLL_INTERVAL,
    refetchIntervalInBackground: false,
    retry: false,
  });
  const [activeStreamId, setActiveStreamId] = useState<string | null>(null);
  const tabRefs = useRef<Array<HTMLButtonElement | null>>([]);
  const idPrefix = useId().replaceAll(':', '');

  const streams = streamSettingsQuery.data?.streams.filter(isEmbeddableStream) ?? [];
  if (streams.length === 0) {
    return null;
  }

  const requestedIndex =
    activeStreamId === null ? -1 : streams.findIndex((stream) => stream.id === activeStreamId);
  const activeIndex = requestedIndex >= 0 ? requestedIndex : 0;
  const activeStream = streams[activeIndex];
  const headingId = `${idPrefix}-heading`;
  const panelId = `${idPrefix}-panel`;

  function selectStream(index: number, moveFocus = false) {
    const stream = streams[index];
    if (!stream) {
      return;
    }

    setActiveStreamId(stream.id);
    if (moveFocus) {
      tabRefs.current[index]?.focus();
    }
  }

  function handleTabKeyDown(index: number, event: React.KeyboardEvent<HTMLButtonElement>) {
    let nextIndex: number | null = null;
    if (event.key === 'ArrowRight' || event.key === 'ArrowDown') {
      nextIndex = (index + 1) % streams.length;
    } else if (event.key === 'ArrowLeft' || event.key === 'ArrowUp') {
      nextIndex = (index - 1 + streams.length) % streams.length;
    } else if (event.key === 'Home') {
      nextIndex = 0;
    } else if (event.key === 'End') {
      nextIndex = streams.length - 1;
    }

    if (nextIndex !== null) {
      event.preventDefault();
      selectStream(nextIndex, true);
    }
  }

  const activeTabId = `${idPrefix}-tab-${activeIndex}`;

  return (
    <section className={styles.region} aria-labelledby={headingId}>
      <div className={styles.panel}>
        <div className={styles.panelHeader}>
          <h2 id={headingId}>Live streams</h2>
          <span className={styles.panelHint}>Configured by the owner</span>
        </div>

        <div className={styles.tabs} role="tablist" aria-label="Live streams">
          {streams.map((stream, index) => {
            const tabId = `${idPrefix}-tab-${index}`;
            const label = streamLabel(stream);
            return (
              <button
                aria-controls={panelId}
                aria-selected={index === activeIndex}
                className={index === activeIndex ? styles.tabActive : styles.tab}
                id={tabId}
                key={stream.id}
                ref={(element) => {
                  tabRefs.current[index] = element;
                }}
                role="tab"
                tabIndex={index === activeIndex ? 0 : -1}
                type="button"
                onClick={() => selectStream(index)}
                onKeyDown={(event) => handleTabKeyDown(index, event)}
              >
                {label}
              </button>
            );
          })}
        </div>

        <div
          aria-labelledby={activeTabId}
          className={styles.frame}
          id={panelId}
          role="tabpanel"
          tabIndex={0}
        >
          <iframe
            allow="autoplay; fullscreen; picture-in-picture"
            allowFullScreen
            loading="lazy"
            referrerPolicy="no-referrer"
            sandbox="allow-scripts allow-same-origin"
            src={activeStream.url.trim()}
            title={`${streamLabel(activeStream)} live stream`}
          />
        </div>
      </div>
    </section>
  );
}
