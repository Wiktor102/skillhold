import { useQuery } from "@tanstack/react-query";
import type { DevelopmentPackagesResponse } from "@skillhold/api-client";
import { fetchBootstrap } from "../api/bootstrap";
import { ApiResponseError, requestJson } from "../api/request";

export function useDevelopment() {
	const bootstrap = useQuery({
		queryKey: ["bootstrap"],
		queryFn: ({ signal }) => fetchBootstrap(signal),
		staleTime: 60_000,
		retry: false
	});
	const isDevelopment = bootstrap.data?.isDevelopment === true;
	const packages = useQuery({
		queryKey: ["development-packages"],
		queryFn: ({ signal }) =>
			requestJson<DevelopmentPackagesResponse>(
				"/api/development/packages",
				"checking development downloads",
				{ signal },
				parseDevelopmentPackages
			),
		enabled: isDevelopment,
		refetchInterval: 10_000,
		retry: false
	});
	return { isDevelopment, packages };
}

export function developmentIdentity(packages: DevelopmentPackagesResponse): string {
	return `${packages.version} · ${packages.sourceCommit.slice(0, 8)}${packages.dirty ? " · dirty" : ""}${packages.stale ? " · downloads stale" : ""}`;
}

function parseDevelopmentPackages(value: unknown): DevelopmentPackagesResponse {
	if (!value || typeof value !== "object") throw new ApiResponseError("Invalid development package metadata.");
	const data = value as DevelopmentPackagesResponse;
	if (
		typeof data.version !== "string" ||
		typeof data.windowsPrerequisite !== "string" ||
		typeof data.inputFingerprint !== "string" ||
		!(data.builtAt === null || (typeof data.builtAt === "string" && Number.isFinite(Date.parse(data.builtAt)))) ||
		typeof data.sourceCommit !== "string" ||
		typeof data.dirty !== "boolean" ||
		typeof data.stale !== "boolean" ||
		!Array.isArray(data.platforms) ||
		!data.platforms.every(
			platform =>
				platform !== null &&
				typeof platform === "object" &&
				["linux", "windows"].includes(platform.platform) &&
				typeof platform.architecture === "string" &&
				typeof platform.installerFileName === "string" &&
				typeof platform.artifactFileName === "string" &&
				platform.installerFileName.length <= 181 &&
				!platform.installerFileName.includes("..") &&
				/^[a-zA-Z0-9._-]+$/.test(platform.installerFileName) &&
				platform.artifactFileName.length <= 181 &&
				!platform.artifactFileName.includes("..") &&
				/^[a-zA-Z0-9._-]+$/.test(platform.artifactFileName)
		)
	)
		throw new ApiResponseError("Invalid development package metadata.");
	return data;
}
