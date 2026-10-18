import { useQueries, useQuery } from "@tanstack/react-query";
import { deploymentQuery, devicesQuery } from "../api/queries";

export function useComputerInventory() {
	const devices = useQuery(devicesQuery);
	const computers =
		devices.data?.devices.filter(device => device.revokedAt === null && device.state.toLowerCase() !== "revoked") ?? [];
	const inventories = useQueries({
		queries: computers.map(device => ({ ...deploymentQuery(device.deviceId), refetchInterval: 30_000 }))
	});
	return { devices, computers: computers.map((device, index) => ({ device, inventory: inventories[index] })) };
}
