import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { ActivityPage } from "./ActivityPage";

const now = new Date(2026, 9, 14, 12);
const laptop = {
	deviceId: "laptop",
	name: "Laptop",
	state: "online",
	platform: "fixture-linux",
	agentVersion: "0.4.0-test",
	negotiatedProtocol: 1,
	capabilities: [],
	createdAt: "2026-10-04T12:00:00Z",
	lastSeenAt: null,
	revokedAt: null
};
const desktop = { ...laptop, deviceId: "desktop", name: "Desktop", revokedAt: "2026-10-05T12:00:00Z", state: "revoked" };

let changes: Record<string, unknown>[];
let localActivities: Record<string, unknown>[];
let conflicts: Record<string, unknown>[];
let failing: string | null;

/** Adds a change to the feed. Each one is a minute later than the last. */
function log(kind: string, skillName: string, source: string | null, more: Record<string, unknown> = {}) {
	const cursor = changes.length + 1;
	changes.push({
		cursor,
		eventId: `event-${cursor}`,
		kind,
		skillId: `${skillName}-id`,
		revisionId: `revision-${cursor}`,
		operationId: `operation-${cursor}`,
		committedAt: new Date(now.getTime() - 3_600_000 + cursor * 60_000).toISOString(),
		conflictId: null,
		source,
		skillName,
		previousSkillName: null,
		...more
	});
	return `revision-${cursor}`;
}

beforeEach(() => {
	vi.useFakeTimers({ now, toFake: ["Date"] });
	changes = [];
	localActivities = [];
	conflicts = [];
	failing = null;
	vi.stubGlobal(
		"fetch",
		vi.fn(async (url: string) => {
			if (failing && url.startsWith(failing))
				return new Response(JSON.stringify({ title: "Synthetic failure" }), { status: 500 });
			const data = url.startsWith("/api/activity/local")
				? { activities: localActivities }
				: url.startsWith("/api/library/changes")
					? { changes }
					: url.startsWith("/api/library/conflicts")
						? { conflicts }
						: url === "/api/devices"
							? { devices: [laptop, desktop], pairings: [] }
							: {
									targets: [],
									desired: [],
									observed: [],
									localSkills: [{ skillId: "notes", name: "local-notes" }]
								};
			return new Response(JSON.stringify(data));
		})
	);
});

afterEach(() => {
	cleanup();
	vi.useRealTimers();
	vi.unstubAllGlobals();
});

function renderPage(url = "/activity") {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<MemoryRouter initialEntries={[url]}>
				<ActivityPage csrfToken="csrf" />
			</MemoryRouter>
		</QueryClientProvider>
	);
	return client;
}

/** Every row as its sentence and action, newest first. */
async function rows() {
	return (await screen.findAllByRole("listitem")).map(row => {
		const cell = (name: string) => row.querySelector(`[data-cell="${name}"]`)?.textContent;
		return [cell("primary"), cell("action")].filter(Boolean).join(" | ");
	});
}

it("tells what happened to each skill in a sentence", async () => {
	log("revision-published", "api-docs", "owner");
	log("revision-published", "api-docs", "owner", { previousSkillName: "api-docs" });
	log("revision-published", "api-docs", "device:laptop", { previousSkillName: "api-docs" });
	log("revision-published", "api-guide", "owner", { previousSkillName: "api-docs" });
	log("skill-deleted", "api-guide", "owner", { previousSkillName: "api-guide" });
	log("revision-published", "api-guide", "restore", { previousSkillName: "api-guide" });
	log("revision-published", "changelog", "archive-import");
	log("revision-published", "code-review", "device:laptop");
	log("revision-published", "code-review", "device:desktop", { previousSkillName: "code-review" });
	log("skill-deleted", "code-review", "device:forgotten", { previousSkillName: "code-review" });
	log("revision-published", "code-review", "future-source", { previousSkillName: "code-review" });
	log("future-kind", "code-review", "owner", { previousSkillName: "code-review" });
	renderPage();
	expect(await rows()).toEqual([
		"code-review was updated",
		"Someone changed code-review | See changes",
		"A removed device deleted code-review",
		"Desktop changed code-review | See changes",
		"You started sharing code-review from Laptop",
		"You imported changelog",
		"You restored api-guide",
		"You deleted api-guide",
		"You renamed api-docs to api-guide | See changes",
		"Laptop changed api-docs | See changes",
		"You edited api-docs | See changes",
		"You created api-docs"
	]);
	expect(screen.getByRole("link", { name: "changelog" })).toHaveAttribute("href", "/skills/changelog-id");
	expect(screen.getAllByRole("link", { name: "See changes to api-docs" })[1]).toHaveAttribute(
		"href",
		"/skills/api-docs-id?revision=revision-2"
	);
});

it("offers a choice only while a conflict is open and names both sides", async () => {
	log("revision-published", "code-review", "owner", { previousSkillName: "code-review" });
	log("conflict-detected", "code-review", "device:laptop", { previousSkillName: "code-review" });
	// Keeping both logs the new skill first, then releases the original at its unchanged revision.
	log("conflict-resolved", "code-review-laptop", "conflict-resolution");
	log("conflict-resolved", "code-review", "owner", { revisionId: "revision-1", previousSkillName: "code-review" });
	log("revision-published", "code-review", "device:laptop", { previousSkillName: "code-review" });
	const open = log("conflict-detected", "code-review", "device:desktop", { previousSkillName: "code-review" });
	log("conflict-detected", "api-docs", "owner", { previousSkillName: "api-docs" });
	conflicts = [{ conflictId: "open", skillId: "code-review-id", incomingRevisionId: open, status: "open" }];
	const client = renderPage();
	expect(await rows()).toEqual([
		"You changed api-docs at the same time as another edit",
		"Desktop changed code-review at the same time as Laptop | Choose version",
		"Laptop changed code-review | See changes",
		"You resolved the conflict in code-review",
		"You kept both versions and saved one as code-review-laptop",
		"Laptop changed code-review at the same time as you",
		"You edited code-review | See changes"
	]);
	expect(screen.getByRole("link", { name: "Choose version of code-review" })).toHaveAttribute(
		"href",
		"/skills/code-review-id"
	);
	act(() => client.setQueryData(["conflicts"], { conflicts: [] }));
	await waitFor(() => expect(screen.queryByRole("link", { name: /Choose version/ })).toBeNull());
});

it("blames a later conflict on whoever wrote the shared version, not on who settled the last one", async () => {
	const shared = log("revision-published", "code-review", "device:laptop", { previousSkillName: "code-review" });
	const settled = log("conflict-detected", "code-review", "owner", { previousSkillName: "code-review" });
	log("conflict-resolved", "code-review", "device:laptop", {
		revisionId: shared,
		conflictId: "settled",
		previousSkillName: "code-review"
	});
	log("conflict-detected", "code-review", "device:desktop", { previousSkillName: "code-review" });
	// An older list of open conflicts still has the settled one.
	conflicts = [{ conflictId: "settled", skillId: "code-review-id", incomingRevisionId: settled, status: "open" }];
	renderPage();
	expect(await rows()).toEqual([
		"Desktop changed code-review at the same time as Laptop",
		"You resolved the conflict in code-review",
		"You changed code-review at the same time as Laptop",
		"Laptop changed code-review | See changes"
	]);
});

it("does not say a device was removed when the device list failed to load", async () => {
	failing = "/api/devices";
	log("revision-published", "api-docs", "device:laptop", { previousSkillName: "api-docs" });
	renderPage();
	expect(await rows()).toEqual(["A device changed api-docs | See changes"]);
	expect(screen.getByRole("alert")).toBeInTheDocument();
});

it("moves Today to Yesterday when the date changes on an open page", async () => {
	vi.useFakeTimers({ now, toFake: ["Date", "setInterval", "clearInterval"] });
	log("revision-published", "api-docs", "owner");
	renderPage();
	expect(await screen.findByRole("heading", { name: "Today" })).toBeInTheDocument();
	act(() => void vi.advanceTimersByTime(12 * 3_600_000 + 60_000));
	expect(screen.getByRole("heading", { name: "Yesterday" })).toBeInTheDocument();
});

it("does not call a skill created again when its conflict is resolved at the first revision", async () => {
	const first = log("conflict-resolved", "code-review-laptop", "conflict-resolution");
	log("conflict-resolved", "code-review-laptop", "conflict-resolution", { revisionId: first });
	renderPage();
	expect(await rows()).toEqual([
		"You resolved the conflict in code-review-laptop",
		"You kept both versions and saved one as code-review-laptop"
	]);
});

it("lists edits to device-only skills and groups everything by day", async () => {
	const at = (year: number, month: number, day: number) => new Date(year, month, day, 9).toISOString();
	const local = (eventId: string, sourceDeviceId: string, skillId: string, committedAt: string) =>
		localActivities.push({ eventId, sourceDeviceId, skillId, committedAt, operationId: "op", revisionId: "local" });
	log("revision-published", "api-docs", "owner");
	local("a", "laptop", "notes", at(2026, 9, 13));
	local("b", "laptop", "gone", at(2026, 9, 12));
	local("c", "forgotten", "notes", at(2025, 9, 12));
	renderPage();
	const days = await screen.findAllByRole("region");
	const date = (year: number, options: Intl.DateTimeFormatOptions) =>
		new Date(year, 9, 12).toLocaleDateString([], { day: "numeric", month: "long", ...options });
	expect(days.map(day => within(day).getByRole("heading").textContent)).toEqual([
		"Today",
		"Yesterday",
		date(2026, {}),
		date(2025, { year: "numeric" })
	]);
	expect((await rows()).slice(1)).toEqual([
		"You edited local-notes on Laptop",
		"You edited a skill on Laptop",
		"You edited a skill on a removed device"
	]);
	expect(screen.getByRole("link", { name: "local-notes" })).toHaveAttribute("href", "/devices/laptop/local/notes");
	expect(within(days[2]).queryByRole("link")).toBeNull();
});

it("opens old Delivery links as normal Activity and retries a failed load", async () => {
	failing = "/api/library/changes";
	log("revision-published", "api-docs", "owner");
	renderPage("/activity?view=delivery");
	expect(await screen.findByRole("alert")).toBeInTheDocument();
	failing = null;
	await userEvent.click(screen.getByRole("button", { name: "Retry" }));
	expect(await rows()).toEqual(["You created api-docs"]);
	expect(screen.queryByRole("alert")).toBeNull();
	expect(screen.queryByRole("tab")).toBeNull();
});
