// @vitest-environment happy-dom
import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { bridge, type TrackingReport } from "./bridge";
import { TrackingCard, UpdateControlCard } from "./PrivacyCards";

vi.mock("./bridge", () => ({
  bridge: { trackingRead: vi.fn(), trackingSet: vi.fn(), apply: vi.fn(), updateState: vi.fn(), updateControl: vi.fn(), powerSkipUpdates: vi.fn() },
}));

const api = vi.mocked(bridge);
const ok = (message: string) => ({ ok: true, message, restartNeeded: false });
const report = (extra: Partial<TrackingReport> = {}): TrackingReport => ({
  parts: [
    { id: "DiagTrack", title: "Tracking service", kind: "service", running: true, backOn: false },
    { id: "Proxy", title: "Disk check report", kind: "task", running: false, backOn: false },
  ],
  turnedOff: false,
  resetTweaks: [],
  off: 5,
  total: 10,
  ...extra,
});

afterEach(() => {
  cleanup();
  vi.resetAllMocks();
});

describe("Microsoft tracking", () => {
  it("shows what's still on and turns it off", async () => {
    const user = userEvent.setup();
    api.trackingRead.mockResolvedValue(report());
    api.trackingSet.mockResolvedValue(ok("Turned off 1 part."));
    render(<TrackingCard />);

    expect(await screen.findByText("5 of 10 privacy protections on")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Put back how it was" })).toBeNull();
    await user.click(screen.getByRole("button", { name: "Turn off tracking" }));
    expect(api.trackingSet).toHaveBeenCalledWith(true);
    expect(await screen.findByText("Turned off 1 part.")).toBeTruthy();
  });

  it("fixes what an update changed back", async () => {
    const user = userEvent.setup();
    const parts = [{ id: "DiagTrack", title: "Tracking service", kind: "service" as const, running: true, backOn: true }];
    api.trackingRead.mockResolvedValue(report({ parts, turnedOff: true, resetTweaks: [{ id: "ai.disable-copilot", title: "Disable Microsoft Copilot" }] }));
    api.apply.mockResolvedValue({ changeSetId: 1, restorePoint: "skipped", results: [{ id: "ai.disable-copilot", status: "applied" }] } as never);
    api.trackingSet.mockResolvedValue(ok("Done."));
    render(<TrackingCard />);

    expect((await screen.findByRole("alert")).textContent).toContain("2 settings were changed back");
    await user.click(screen.getByRole("button", { name: "Turn off again" }));
    expect(api.apply).toHaveBeenCalledWith(["ai.disable-copilot"], false);
    expect(api.trackingSet).toHaveBeenCalledWith(true);
  });
});

describe("Windows updates", () => {
  it("only shuts down after a second click", async () => {
    const user = userEvent.setup();
    api.updateState.mockResolvedValue({ state: "downloaded", titles: ["Cumulative Update"], manual: false, version: "26H2" });
    api.powerSkipUpdates.mockResolvedValue(ok("Shutting down."));
    render(<UpdateControlCard />);

    expect(await screen.findByText(/downloaded and ready/)).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Shut down, skip updates" }));
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(api.powerSkipUpdates).not.toHaveBeenCalled();

    await user.click(screen.getByRole("button", { name: "Restart, skip updates" }));
    await user.click(screen.getByRole("button", { name: "Restart now" }));
    expect(api.powerSkipUpdates).toHaveBeenCalledWith(true);
  });

  it("makes updates wait", async () => {
    const user = userEvent.setup();
    api.updateState.mockResolvedValue({ state: "none", titles: [], manual: false, version: "26H2" });
    api.updateControl.mockResolvedValue(ok("Saved."));
    render(<UpdateControlCard />);
    await screen.findByText(/stays on 26H2/);
    await user.click(screen.getByRole("checkbox"));
    expect(api.updateControl).toHaveBeenCalledWith(true);
  });
});
