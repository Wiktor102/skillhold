import { useQueries, useQuery } from "@tanstack/react-query";
import { deploymentQuery, devicesQuery, onlinePollInterval } from "../api/queries";

export function useComputerInventory(deviceId?: string | null) {
	const devices = useQuery(devicesQuery);
	const enrolledComputers =
		devices.data?.devices.filter(device => device.revokedAt === null && device.state.toLowerCase() !== "revoked") ?? [];
	const computers = deviceId ? enrolledComputers.filter(device => device.deviceId === deviceId) : enrolledComputers;
	const inventories = useQueries({
		queries: computers.map(device => ({ ...deploymentQuery(device.deviceId), refetchInterval: onlinePollInterval }))
	});
	return {
		devices,
		enrolledComputers,
		computers: computers.map((device, index) => ({ device, inventory: inventories[index] }))
	};
}
