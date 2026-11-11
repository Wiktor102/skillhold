import { createContext, useContext } from "react";

export const ConnectionContext = createContext({
	isUnavailable: false,
	isRetrying: false,
	isRestored: false,
	retry: () => {}
});

export const useServerConnection = () => useContext(ConnectionContext);
