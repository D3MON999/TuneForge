// @vitest-environment happy-dom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { keyboardLayout, keyboardSizes, KeyboardTest } from "./KeyboardTest";

beforeEach(() => localStorage.clear());
afterEach(cleanup);

describe("keyboard layouts", () => {
  it("has every key of a standard board", () => {
    expect(keyboardLayout("100", false)).toHaveLength(104);
    expect(keyboardLayout("100", true)).toHaveLength(105);
    expect(keyboardLayout("80", false)).toHaveLength(87);
    expect(keyboardLayout("60", false)).toHaveLength(61);
  });

  it.each(keyboardSizes.flatMap(({ id }) => [[id, false], [id, true]] as const))("%s (European: %s) has no repeated or overlapping keys", (size, european) => {
    const keys = keyboardLayout(size, european);
    expect(new Set(keys.map((key) => key.code)).size).toBe(keys.length);
    for (const a of keys) {
      for (const b of keys) {
        const overlap = a !== b && a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
        expect(overlap, `${a.code} and ${b.code}`).toBe(false);
      }
    }
  });
});

describe("keyboard test", () => {
  const area = () => screen.getByRole("application", { name: "Keyboard test area" });

  it("lights up the number pad, and Print Screen when it's let go", () => {
    render(<KeyboardTest />);
    fireEvent.keyDown(area(), { code: "Numpad7" });
    fireEvent.keyUp(area(), { code: "PrintScreen" });
    expect(screen.getByTestId("key-Numpad7").getAttribute("data-tested")).toBe("true");
    expect(screen.getByTestId("key-PrintScreen").getAttribute("data-tested")).toBe("true");
    expect(screen.getByText(/2 of 104 keys work/)).toBeTruthy();
  });

  it("flags a key that presses itself twice, but not one held down", () => {
    render(<KeyboardTest />);
    fireEvent.keyDown(area(), { code: "KeyA" });
    fireEvent.keyDown(area(), { code: "KeyA", repeat: true });
    expect(screen.queryByRole("status")).toBeNull();
    fireEvent.keyUp(area(), { code: "KeyA" });
    fireEvent.keyDown(area(), { code: "KeyA" });
    expect(screen.getByRole("status").textContent).toContain("Pressed twice from one push: A");
  });

  it("remembers the keyboard size", async () => {
    const user = userEvent.setup();
    render(<KeyboardTest />);
    await user.selectOptions(screen.getByLabelText("Keyboard size"), "60");
    expect(screen.queryByTestId("key-Numpad7")).toBeNull();
    cleanup();
    render(<KeyboardTest />);
    expect(screen.getByText(/0 of 61 keys/)).toBeTruthy();
  });
});
