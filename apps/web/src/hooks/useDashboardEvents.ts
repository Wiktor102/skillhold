import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';

const authKeys = new Set(['auth-session', 'setup-status']);

export function useDashboardEvents() {
  const queryClient = useQueryClient();
  const [state, setState] = useState<'connecting' | 'connected' | 'disconnected'>('connecting');
  useEffect(() => {
    let disposed = false;
    let stop: (() => Promise<void>) | undefined;
    let retry: ReturnType<typeof setTimeout> | undefined;
    const refresh = () => {
      if (!disposed)
        void queryClient.invalidateQueries({
          predicate: (query) => !authKeys.has(String(query.queryKey[0])),
        });
    };
    // The event client is loaded only after authentication.
    void import('@microsoft/signalr')
      .then(({ HubConnectionBuilder, LogLevel }) => {
        if (disposed) return;
        const connection = new HubConnectionBuilder()
          .withUrl('/hubs/dashboard')
          .withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => 5000 })
          .configureLogging(LogLevel.None)
          .build();
        stop = () => connection.stop();
        let refreshTimer: ReturnType<typeof setTimeout> | undefined;
        const scheduleRefresh = () => {
          if (refreshTimer) return;
          refreshTimer = setTimeout(() => {
            refreshTimer = undefined;
            refresh();
          }, 150);
        };
        connection.on('LibraryChanged', scheduleRefresh);
        connection.on('DeploymentChanged', scheduleRefresh);
        connection.on('AuthorityChanged', scheduleRefresh);
        connection.onreconnecting(() => {
          if (!disposed) {
            setState('disconnected');
            void queryClient.invalidateQueries({ queryKey: ['auth-session'] });
          }
        });
        connection.onreconnected(() => {
          if (!disposed) {
            setState('connected');
            refresh();
          }
        });
        const start = async () => {
          try {
            await connection.start();
            if (disposed) {
              await connection.stop();
              return;
            }
            setState('connected');
            refresh();
          } catch {
            if (!disposed) {
              setState('disconnected');
              retry = setTimeout(() => void start(), 5000);
            }
          }
        };
        void start();
        const previousStop = stop;
        stop = async () => {
          if (refreshTimer) clearTimeout(refreshTimer);
          await previousStop();
        };
      })
      .catch(() => {
        if (!disposed) setState('disconnected');
      });
    const reconnect = () => refresh();
    window.addEventListener('online', reconnect);
    return () => {
      disposed = true;
      if (retry) clearTimeout(retry);
      window.removeEventListener('online', reconnect);
      void stop?.();
    };
  }, [queryClient]);
  return state;
}
