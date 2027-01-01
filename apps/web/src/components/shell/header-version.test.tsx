import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { HeaderVersion } from "./header-version";

let readiness: { version?: string } | undefined;
vi.mock("../../lib/system/readiness-queries", () => ({
  useSystemReadinessQuery: () => ({ data: readiness }),
}));

function show() {
  render(
    <MemoryRouter>
      <HeaderVersion />
    </MemoryRouter>,
  );
}

describe("the version beside the main page's title", () => {
  beforeEach(() => {
    readiness = undefined;
  });

  it("is the one that is running, and leads to About", () => {
    readiness = { version: "1.0.0" };
    show();

    const link = screen.getByRole("link", {
      name: "Weir version 1.0.0. Open About",
    });
    expect(link).toHaveTextContent("v1.0.0");
    expect(link).toHaveAttribute("href", "/system?tab=about");
  });

  it("is not there until Weir has said which it is", () => {
    show();

    expect(screen.queryByRole("link")).toBeNull();
  });
});
