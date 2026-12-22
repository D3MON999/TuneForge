import { useEffect, useState } from "react";
import { bridge, type OperationResult, type TrackingReport, type UpdateState } from "./bridge";

const cardClass = "rounded-lg border border-border bg-card p-6";
const buttonClass =
  "min-h-11 shrink-0 cursor-pointer rounded-md border border-border px-4 font-medium disabled:cursor-not-allowed disabled:opacity-60";
const primaryClass =
  "min-h-11 shrink-0 cursor-pointer rounded-md bg-primary px-4 font-medium text-on-primary disabled:cursor-not-allowed disabled:opacity-60";

/** Runs an action, shows its outcome, and reloads afterwards. */
function useAction(reload: () => unknown) {
  const [busy, setBusy] = useState<string | null>(null);
  const [result, setResult] = useState<{ ok: boolean; message: string } | null>(null);
  async function run(key: string, work: () => Promise<{ ok: boolean; message: string }>) {
    setBusy(key);
    setResult(null);
    try {
      setResult(await work());
      await reload();
    } catch (reason) {
      setResult({ ok: false, message: (reason as Error).message });
    } finally {
      setBusy(null);
    }
  }
  return { busy, result, run };
}

function Message({ result }: { result: { ok: boolean; message: string } | null }) {
  return (
    <div role="status">
      {result?.message && <p className={`mt-3 font-medium ${result.ok ? "text-success" : "text-destructive"}`}>{result.message}</p>}
    </div>
  );
}

export function TrackingCard() {
  const [report, setReport] = useState<TrackingReport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const load = () => bridge.trackingRead().then(setReport, (reason: Error) => setError(reason.message));
  const { busy, result, run } = useAction(load);

  useEffect(() => {
    void load();
  }, []);

  /** Tweaks are put back first. If that's declined, the tracking parts are left for another try. */
  async function fix(current: TrackingReport): Promise<{ ok: boolean; message: string }> {
    if (current.resetTweaks.length > 0) {
      const applied = await bridge.apply(current.resetTweaks.map((tweak) => tweak.id), false);
      if (applied.results.some((item) => item.status !== "applied")) {
        return { ok: false, message: "Windows refused some of these settings." };
      }
    }
    if (current.parts.some((part) => part.backOn)) {
      return bridge.trackingSet(true);
    }
    return { ok: true, message: "Those settings are off again." };
  }

  if (!report) {
    return error ? <p role="alert" className="mb-5 font-medium text-destructive">{error}</p> : null;
  }

  const running = report.parts.filter((part) => part.running).length;
  const back = [...report.parts.filter((part) => part.backOn), ...report.resetTweaks].map((item) => item.title);
  const percent = report.total === 0 ? 100 : Math.round((report.off / report.total) * 100);

  return (
    <section aria-labelledby="tracking-title" className={`${cardClass} mb-5`}>
      <h2 id="tracking-title" className="text-lg font-semibold">
        Microsoft tracking
      </h2>
      <p className="mt-1 text-muted-foreground">
        The services and scheduled tasks Windows uses to collect data about your PC and how you use it.
      </p>

      <div className="mt-4 flex items-baseline justify-between gap-3">
        <p className="font-medium">
          {report.off} of {report.total} privacy protections on
        </p>
        <p className="text-sm text-muted-foreground tabular-nums">{percent}%</p>
      </div>
      <div
        role="progressbar"
        aria-label="Privacy protections on"
        aria-valuenow={percent}
        aria-valuemin={0}
        aria-valuemax={100}
        className="mt-2 h-2 overflow-hidden rounded-full bg-muted"
      >
        <div className="h-full rounded-full bg-primary" style={{ width: `${percent}%` }} />
      </div>
      <p className="mt-2 text-sm text-muted-foreground">Counts this list and the recommended privacy and AI settings below.</p>

      {back.length > 0 && (
        <div role="alert" className="mt-4 rounded-md border border-warning p-4">
          <p className="font-medium text-warning">{back.length === 1 ? "1 setting was" : `${back.length} settings were`} changed back</p>
          <p className="mt-1 text-sm text-muted-foreground">{back.join(", ")}. A Windows update often does this.</p>
          <button type="button" disabled={busy !== null} aria-busy={busy === "fix"} onClick={() => run("fix", () => fix(report))} className={`${primaryClass} mt-3`}>
            {busy === "fix" ? "Turning off" : "Turn off again"}
          </button>
        </div>
      )}

      <div className="mt-4 flex flex-wrap items-center gap-2">
        {running > 0 && back.length === 0 && (
          <button type="button" disabled={busy !== null} aria-busy={busy === "off"} onClick={() => run("off", () => bridge.trackingSet(true))} className={primaryClass}>
            {busy === "off" ? "Turning off" : "Turn off tracking"}
          </button>
        )}
        {report.turnedOff && (
          <button type="button" disabled={busy !== null} aria-busy={busy === "on"} onClick={() => run("on", () => bridge.trackingSet(false))} className={buttonClass}>
            {busy === "on" ? "Restoring" : "Put back how it was"}
          </button>
        )}
        <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className={buttonClass}>
          {open ? "Hide details" : running === 0 ? "Show details" : `Show details (${running} still on)`}
        </button>
      </div>
      <p className="mt-2 text-sm text-muted-foreground">
        Also adds a firewall rule that keeps the tracking service offline. Windows Update keeps working, but a big Windows upgrade may take longer to be offered.
      </p>
      <Message result={result} />

      {open && (
        <ul aria-label="Tracking parts" className="mt-3 grid gap-x-6 sm:grid-cols-2">
          {report.parts.map((part) => (
            <li key={part.id} className="flex min-h-9 items-center justify-between gap-3 border-b border-border text-sm">
              <span className="min-w-0 truncate" title={part.id}>
                {part.title}
              </span>
              <span className={`shrink-0 ${part.running ? "font-medium text-warning" : "text-muted-foreground"}`}>{part.running ? "On" : "Off"}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

const updateStates: Record<UpdateState["state"], string> = {
  none: "Nothing is waiting to install.",
  available: "An update is available, but isn't downloaded yet.",
  downloaded: "An update is downloaded and ready to install.",
  restart: "An update is already installed and waiting for a restart. Windows will finish it at the next restart, whichever button you use.",
  unknown: "Windows Update didn't say whether anything is waiting.",
};

export function UpdateControlCard() {
  const [state, setState] = useState<UpdateState | null>(null);
  const [confirming, setConfirming] = useState<"shutdown" | "restart" | null>(null);
  const load = () => bridge.updateState().then(setState, () => setState({ state: "unknown", titles: [], manual: false }));
  const { busy, result, run } = useAction(load);

  useEffect(() => {
    void load();
  }, []);

  function leave(restart: boolean) {
    setConfirming(null);
    return run("power", (): Promise<OperationResult> => bridge.powerSkipUpdates(restart));
  }

  return (
    <section aria-labelledby="updates-title" className={`${cardClass} mb-5`}>
      <h2 id="updates-title" className="text-lg font-semibold">
        Windows updates
      </h2>
      <p className="mt-1 text-muted-foreground">Shut down or restart without installing what's waiting, and choose when updates happen.</p>
      <p className={`mt-3 font-medium ${state?.state === "restart" ? "text-warning" : ""}`}>{state ? updateStates[state.state] : "Checking for waiting updates."}</p>
      {state && state.titles.length > 0 && (
        <ul className="mt-1 text-sm text-muted-foreground">
          {state.titles.map((title) => (
            <li key={title}>{title}</li>
          ))}
        </ul>
      )}

      <div className="mt-3 flex flex-wrap gap-2">
        <button type="button" disabled={busy !== null} onClick={() => setConfirming("shutdown")} className={buttonClass}>
          Shut down, skip updates
        </button>
        <button type="button" disabled={busy !== null} onClick={() => setConfirming("restart")} className={buttonClass}>
          Restart, skip updates
        </button>
      </div>
      {confirming && (
        <div className="mt-3 rounded-md border border-border bg-background p-4">
          <p className="font-medium">{confirming === "restart" ? "Restart this PC now?" : "Shut down this PC now?"}</p>
          <p className="mt-1 text-sm text-muted-foreground">Save your work first.</p>
          <div className="mt-3 flex gap-2">
            <button type="button" onClick={() => leave(confirming === "restart")} className={primaryClass}>
              {confirming === "restart" ? "Restart now" : "Shut down now"}
            </button>
            <button type="button" onClick={() => setConfirming(null)} className={buttonClass}>
              Cancel
            </button>
          </div>
        </div>
      )}
      <p className="mt-2 text-sm text-muted-foreground">Both are in the tray menu too, under Skip updates.</p>

      <label className="mt-4 flex min-h-11 cursor-pointer items-start gap-3 border-t border-border pt-4">
        <input
          type="checkbox"
          className="mt-1"
          checked={state?.manual ?? false}
          disabled={busy !== null || !state}
          onChange={() => run("manual", () => bridge.updateControl(!state?.manual))}
        />
        <span>
          <span className="font-medium">Updates only when I say</span>
          <span className="block text-sm text-muted-foreground">
            Windows asks before downloading, never restarts while you're signed in{state?.version ? `, and stays on ${state.version} until it stops getting security updates` : ""}. Security fixes
            wait for you too, so check for updates now and then. Windows asks for permission, and you can undo it from History.
          </span>
        </span>
      </label>
      <Message result={result} />
    </section>
  );
}
