import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import { StopSharingDialog } from "./StopSharingDialog";
afterEach(() => {
	cleanup();
	vi.unstubAllGlobals();
	vi.restoreAllMocks();
});
it("requires a computer for keep-one and sends the chosen retention with the current shared base", async () => {
	Object.defineProperty(HTMLDialogElement.prototype, "showModal", {
		configurable: true,
		value: function (this: HTMLDialogElement) {
			this.setAttribute("open", "");
		}
	});
	const writes: unknown[] = [];
	vi.stubGlobal(
		"fetch",
		vi.fn(async (_url: string, init?: RequestInit) => {
			if (init?.method === "POST") {
				writes.push(JSON.parse(String(init.body)));
				return Response.json({ skillId: "shared", isShared: false });
			}
			return Response.json({
				devices: [
					{
						deviceId: "laptop",
						name: "Laptop",
						platform: "Linux",
						agentVersion: "1",
						state: "offline",
						negotiatedProtocol: 1,
						capabilities: [],
						createdAt: "2026-10-15T00:00:00Z",
						lastSeenAt: null,
						revokedAt: null
					}
				],
				pairings: []
			});
		})
	);
	const onStopped = vi.fn();
	render(
		<QueryClientProvider client={new QueryClient()}>
			<StopSharingDialog skillId="shared" revisionId="base" csrfToken="csrf" onClose={vi.fn()} onStopped={onStopped} />
		</QueryClientProvider>
	);
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Keep copies" }), "keep-one");
	expect(screen.getByRole("button", { name: "Stop sharing" })).toBeDisabled();
	await screen.findByRole("option", { name: "Laptop" });
	await userEvent.selectOptions(screen.getByRole("combobox", { name: "Computer" }), "laptop");
	await userEvent.click(screen.getByRole("button", { name: "Stop sharing" }));
	await waitFor(() => expect(onStopped).toHaveBeenCalledOnce());
	expect(writes[0]).toMatchObject({ expectedSharedRevisionId: "base", retention: "keep-one", keepOnDeviceId: "laptop" });
});
