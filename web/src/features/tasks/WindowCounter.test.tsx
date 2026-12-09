import { describe, expect, it } from "vitest";
import { left } from "./WindowCounter";

describe("WindowCounter (v1.119)", () => {
  it("says the time left in hours and minutes", () => {
    expect(left((5 * 60 + 12) * 60_000)).toBe("5 س 12 د");
    expect(left(45 * 60_000)).toBe("45 د");
    expect(left(30_000)).toBe("أقل من دقيقة");
  });
});
