import { type KeyboardEvent, useRef, useState } from "react";

const buttonClass = "min-h-11 cursor-pointer rounded-md border border-border px-4 font-medium";

/** A key pressed again this soon after letting go is a worn switch, not a finger. */
export const KEY_CHATTER_MS = 35;

/** AltGr reaches Windows as Left Ctrl and Right Alt at the same moment, faster than two fingers manage. */
const ALTGR_MS = 5;

export type KeyboardSize = "100" | "80" | "75" | "60";

export const keyboardSizes: { id: KeyboardSize; label: string }[] = [
  { id: "100", label: "Full size (100%)" },
  { id: "80", label: "No number pad (TKL)" },
  { id: "75", label: "Compact (75%)" },
  { id: "60", label: "Small (60%)" },
];

/** Positions and sizes are in key widths, the way keyboards are measured. */
interface Key {
  code: string;
  label: string;
  x: number;
  y: number;
  w: number;
  h: number;
}

type Cell = [code: string, label: string, width?: number];

function row(y: number, x: number, cells: Cell[]): Key[] {
  let at = x;
  return cells.map(([code, label, w = 1]) => {
    const key = { code, label, x: at, y, w, h: 1 };
    at += w;
    return key;
  });
}

const letters = (text: string): Cell[] => [...text].map((letter) => [`Key${letter}`, letter]);
const digits: Cell[] = [..."1234567890"].map((digit) => [`Digit${digit}`, digit]);
const functionKeys = (from: number, to: number): Cell[] =>
  Array.from({ length: to - from + 1 }, (_, index) => [`F${from + index}`, `F${from + index}`]);

/** The number row down to the third letter row. The bottom rows differ too much between sizes to share. */
function letterBlock(y: number, european: boolean, first: Cell): Key[] {
  const enter: Key[] = european
    ? [
        { code: "Backslash", label: "\\", x: 12.75, y: y + 2, w: 1, h: 1 },
        { code: "Enter", label: "Enter", x: 13.75, y: y + 1, w: 1.25, h: 2 },
      ]
    : [
        { code: "Backslash", label: "\\", x: 13.5, y: y + 1, w: 1.5, h: 1 },
        { code: "Enter", label: "Enter", x: 12.75, y: y + 2, w: 2.25, h: 1 },
      ];
  return [
    ...row(y, 0, [first, ...digits, ["Minus", "-"], ["Equal", "="], ["Backspace", "Back", 2]]),
    ...row(y + 1, 0, [["Tab", "Tab", 1.5], ...letters("QWERTYUIOP"), ["BracketLeft", "["], ["BracketRight", "]"]]),
    ...row(y + 2, 0, [["CapsLock", "Caps", 1.75], ...letters("ASDFGHJKL"), ["Semicolon", ";"], ["Quote", "'"]]),
    ...enter,
  ];
}

function shiftRow(y: number, european: boolean, rightWidth: number): Key[] {
  const left: Cell[] = european ? [["ShiftLeft", "Shift", 1.25], ["IntlBackslash", "<"]] : [["ShiftLeft", "Shift", 2.25]];
  return row(y, 0, [...left, ...letters("ZXCVBNM"), ["Comma", ","], ["Period", "."], ["Slash", "/"], ["ShiftRight", "Shift", rightWidth]]);
}

const bottomRow = (y: number): Key[] =>
  row(y, 0, [
    ["ControlLeft", "Ctrl", 1.25],
    ["MetaLeft", "Win", 1.25],
    ["AltLeft", "Alt", 1.25],
    ["Space", "Space", 6.25],
    ["AltRight", "Alt", 1.25],
    ["MetaRight", "Win", 1.25],
    ["ContextMenu", "Menu", 1.25],
    ["ControlRight", "Ctrl", 1.25],
  ]);

function mainBlock(european: boolean): Key[] {
  return [
    ...row(0, 0, [["Escape", "Esc"]]),
    ...row(0, 2, functionKeys(1, 4)),
    ...row(0, 6.5, functionKeys(5, 8)),
    ...row(0, 11, functionKeys(9, 12)),
    ...letterBlock(1.25, european, ["Backquote", "`"]),
    ...shiftRow(4.25, european, 2.75),
    ...bottomRow(5.25),
  ];
}

const navigationBlock: Key[] = [
  ...row(0, 15.25, [["PrintScreen", "PrtSc"], ["ScrollLock", "ScrLk"], ["Pause", "Pause"]]),
  ...row(1.25, 15.25, [["Insert", "Ins"], ["Home", "Home"], ["PageUp", "PgUp"]]),
  ...row(2.25, 15.25, [["Delete", "Del"], ["End", "End"], ["PageDown", "PgDn"]]),
  ...row(4.25, 16.25, [["ArrowUp", "↑"]]),
  ...row(5.25, 15.25, [["ArrowLeft", "←"], ["ArrowDown", "↓"], ["ArrowRight", "→"]]),
];

const pad = (numbers: string): Cell[] => [...numbers].map((number) => [`Numpad${number}`, number]);

const numberPad: Key[] = [
  ...row(1.25, 18.5, [["NumLock", "Num"], ["NumpadDivide", "/"], ["NumpadMultiply", "*"], ["NumpadSubtract", "-"]]),
  ...row(2.25, 18.5, pad("789")),
  ...row(3.25, 18.5, pad("456")),
  ...row(4.25, 18.5, pad("123")),
  ...row(5.25, 18.5, [["Numpad0", "0", 2], ["NumpadDecimal", "."]]),
  { code: "NumpadAdd", label: "+", x: 21.5, y: 2.25, w: 1, h: 2 },
  { code: "NumpadEnter", label: "Enter", x: 21.5, y: 4.25, w: 1, h: 2 },
];

function compact(european: boolean): Key[] {
  return [
    ...row(0, 0, [["Escape", "Esc"], ...functionKeys(1, 12), ["PrintScreen", "PrtSc"], ["Pause", "Pause"], ["Delete", "Del"]]),
    ...letterBlock(1, european, ["Backquote", "`"]),
    ...shiftRow(4, european, 1.75),
    ...row(5, 0, [["ControlLeft", "Ctrl", 1.25], ["MetaLeft", "Win", 1.25], ["AltLeft", "Alt", 1.25], ["Space", "Space", 6.25], ["AltRight", "Alt", 1.5], ["ControlRight", "Ctrl", 1.5]]),
    ...row(1, 15, [["Home", "Home"]]),
    ...row(2, 15, [["PageUp", "PgUp"]]),
    ...row(3, 15, [["PageDown", "PgDn"]]),
    ...row(4, 14, [["ArrowUp", "↑"], ["End", "End"]]),
    ...row(5, 13, [["ArrowLeft", "←"], ["ArrowDown", "↓"], ["ArrowRight", "→"]]),
  ];
}

export function keyboardLayout(size: KeyboardSize, european: boolean): Key[] {
  switch (size) {
    case "100":
      return [...mainBlock(european), ...navigationBlock, ...numberPad];
    case "80":
      return [...mainBlock(european), ...navigationBlock];
    case "75":
      return compact(european);
    case "60":
      return [...letterBlock(0, european, ["Escape", "Esc"]), ...shiftRow(3, european, 2.75), ...bottomRow(4)];
  }
}

const STORE = "tuneforge-keyboard";

function loadChoice(): { size: KeyboardSize; european: boolean } {
  try {
    const saved = JSON.parse(localStorage.getItem(STORE) ?? "{}") as { size?: KeyboardSize; european?: boolean };
    return { size: keyboardSizes.some((item) => item.id === saved.size) ? saved.size! : "100", european: saved.european === true };
  } catch {
    return { size: "100", european: false };
  }
}

const add = (code: string) => (current: ReadonlySet<string>) => new Set(current).add(code);

export function KeyboardTest() {
  const [choice, setChoice] = useState(loadChoice);
  const [seen, setSeen] = useState<ReadonlySet<string>>(new Set());
  const [down, setDown] = useState<ReadonlySet<string>>(new Set());
  const [chatter, setChatter] = useState<ReadonlySet<string>>(new Set());
  const [most, setMost] = useState(0);
  const [last, setLast] = useState<string | null>(null);
  const held = useRef(new Set<string>());
  const released = useRef(new Map<string, number>());
  const beforeCtrl = useRef<{ at: number; seen: ReadonlySet<string>; chatter: ReadonlySet<string>; most: number } | null>(null);

  const keys = keyboardLayout(choice.size, choice.european);
  const width = Math.max(...keys.map((key) => key.x + key.w));
  const height = Math.max(...keys.map((key) => key.y + key.h));
  const tested = keys.filter((key) => seen.has(key.code)).length;
  const labels = new Map(keyboardLayout("100", true).map((key) => [key.code, key.code.startsWith("Numpad") ? `Number pad ${key.label}` : key.label]));

  function choose(next: typeof choice) {
    setChoice(next);
    try {
      localStorage.setItem(STORE, JSON.stringify(next));
    } catch {
      // Only remembers the size for next time.
    }
  }

  function press(event: KeyboardEvent) {
    const { code } = event;
    const bounced = performance.now() - (released.current.get(code) ?? Number.NEGATIVE_INFINITY) < KEY_CHATTER_MS;

    // Once Tab is tested it moves on as usual, so nobody gets stuck here without a mouse.
    if (code === "Tab" && seen.has(code) && !event.repeat && !bounced) {
      return;
    }

    event.preventDefault();
    if (event.repeat || !code) {
      return;
    }

    if (code === "ControlLeft") {
      beforeCtrl.current = { at: event.timeStamp, seen, chatter, most };
    } else if (event.key === "AltGraph" && beforeCtrl.current && event.timeStamp - beforeCtrl.current.at < ALTGR_MS) {
      // Nobody pressed that Ctrl, so it's taken back.
      held.current.delete("ControlLeft");
      setSeen(beforeCtrl.current.seen);
      setChatter(beforeCtrl.current.chatter);
      setMost(beforeCtrl.current.most);
    }

    if (bounced) {
      setChatter(add(code));
    }

    setLast(code);
    setSeen(add(code));
    held.current.add(code);
    const count = held.current.size;
    setDown(new Set(held.current));
    setMost((best) => Math.max(best, count));
  }

  function release(event: KeyboardEvent) {
    event.preventDefault();
    const { code } = event;
    released.current.set(code, performance.now());

    // Windows only reports Print Screen when it's let go.
    if (code === "PrintScreen") {
      setLast(code);
      setSeen(add(code));
    }

    held.current.delete(code);
    setDown(new Set(held.current));
  }

  function releaseAll() {
    held.current.clear();
    setDown(new Set());
  }

  function reset() {
    setSeen(new Set());
    releaseAll();
    setChatter(new Set());
    setMost(0);
    setLast(null);
    released.current.clear();
  }

  return (
    <section aria-labelledby="keyboard-title" className="rounded-lg border border-border bg-card p-6">
      <h2 id="keyboard-title" className="text-lg font-semibold">
        Keyboard
      </h2>
      <p className="mt-1 text-muted-foreground">
        Click the keyboard below, then press each key. Press Tab a second time to leave it. {tested} of {keys.length} keys work so far.
      </p>
      <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-2">
        <select
          aria-label="Keyboard size"
          value={choice.size}
          onChange={(event) => choose({ ...choice, size: event.target.value as KeyboardSize })}
          className="min-h-11 rounded-md border border-border bg-card px-3"
        >
          {keyboardSizes.map((size) => (
            <option key={size.id} value={size.id}>
              {size.label}
            </option>
          ))}
        </select>
        <label className="flex min-h-11 cursor-pointer items-center gap-2">
          <input type="checkbox" checked={choice.european} onChange={(event) => choose({ ...choice, european: event.target.checked })} />
          UK or European layout, with a tall Enter key
        </label>
      </div>
      <div
        tabIndex={0}
        role="application"
        aria-label="Keyboard test area"
        onKeyDown={press}
        onKeyUp={release}
        onBlur={releaseAll}
        className="mt-3 cursor-pointer rounded-md border border-border p-3"
      >
        <div className="relative mx-auto w-full" style={{ aspectRatio: `${width} / ${height}`, maxWidth: `${width * 48}px`, containerType: "inline-size" }}>
          {keys.map((key) => (
            <span
              key={key.code}
              data-testid={`key-${key.code}`}
              data-tested={seen.has(key.code)}
              className="absolute p-[1.5px]"
              style={{
                left: `${(key.x / width) * 100}%`,
                top: `${(key.y / height) * 100}%`,
                width: `${(key.w / width) * 100}%`,
                height: `${(key.h / height) * 100}%`,
              }}
            >
              <span
                style={{ fontSize: `min(11px, ${30 / width}cqw)` }}
                className={`flex size-full items-center justify-center overflow-hidden rounded border leading-none transition-colors duration-150 ${
                  chatter.has(key.code) ? "border-warning" : "border-border"
                } ${down.has(key.code) ? "bg-primary text-on-primary" : seen.has(key.code) ? "bg-muted font-semibold" : "text-muted-foreground"}`}
              >
                {key.label}
              </span>
            </span>
          ))}
        </div>
      </div>
      <p className="mt-2 text-sm text-muted-foreground">
        Last key: <b data-testid="last-key">{last ? (labels.get(last) ?? last) : "none yet"}</b>. The Windows key still opens Start, and Fn sends nothing to Windows, so it can't be tested.
      </p>
      {chatter.size > 0 && (
        <p role="status" className="mt-2 font-medium text-warning">
          Pressed twice from one push: {[...chatter].map((code) => labels.get(code) ?? code).join(", ")}. If it keeps happening, that switch is dirty or worn.
        </p>
      )}
      <div className="mt-4 rounded-md border border-border p-4">
        <h3 className="font-semibold">Ghosting</h3>
        <p className="mt-1 text-sm text-muted-foreground">
          Hold down as many keys as you can at once, like W, A, S, D, Shift and Space together. A key that doesn't light up while
          others are held is one your keyboard can't send alongside them.
        </p>
        <p className="mt-2 tabular-nums">
          Held now: <b>{down.size}</b> · Most at once: <b data-testid="most-keys">{most}</b>
        </p>
      </div>
      <button type="button" onClick={reset} className={`${buttonClass} mt-3`}>
        Reset
      </button>
    </section>
  );
}
