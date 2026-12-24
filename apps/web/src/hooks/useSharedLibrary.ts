import { useQuery } from "@tanstack/react-query";
import { libraryQuery } from "../api/queries";

/**
 * Shared skills, including deleted ones. Sharing a device's skill returns its new ID before the device publishes it,
 * so while `publishing` names one, the list is polled until it appears.
 */
export function useSharedLibrary(publishing: string | null | undefined, enabled = true) {
	const isPublished = (skills: { skillId: string; isShared: boolean; isDeleted: boolean }[] = []) =>
		skills.some(skill => skill.skillId === publishing && skill.isShared && !skill.isDeleted);
	const library = useQuery({
		...libraryQuery(true),
		enabled,
		refetchInterval: ({ state }) => (publishing && !isPublished(state.data?.skills) ? 1_000 : false)
	});
	return { library, published: isPublished(library.data?.skills) };
}
