import { describe, expect, it, vi } from "vitest";

import { CaptureProtocolClient } from "./client";

describe("CaptureProtocolClient", () => {
  it("buffers partial JSON lines and resolves matching requests", async () => {
    const writes: string[] = [];
    const client = new CaptureProtocolClient(async (line) => {
      writes.push(line);
    });

    const response = client.request<{ protocolVersion: number }>("hello");
    await vi.waitFor(() => expect(writes).toHaveLength(1));
    const id = JSON.parse(writes[0]!).id as string;

    client.receive(`{\"id\":\"${id}\",\"ok\":true,`);
    client.receive(`\"result\":{\"protocolVersion\":1}}\n`);

    await expect(response).resolves.toEqual({ protocolVersion: 1 });
  });

  it("rejects structured sidecar errors", async () => {
    let requestId = "";
    const client = new CaptureProtocolClient(async (line) => {
      requestId = (JSON.parse(line) as { id: string }).id;
    });

    const response = client.request("pause");
    await vi.waitFor(() => expect(requestId).not.toBe(""));
    client.receive(
      `${JSON.stringify({
        id: requestId,
        ok: false,
        error: { code: "not_recording", message: "No session" },
      })}\n`,
    );

    await expect(response).rejects.toThrow("No session (not_recording)");
  });

  it("rejects pending work when the process closes", async () => {
    const client = new CaptureProtocolClient(async () => undefined);
    const response = client.request("status");

    client.close("sidecar stopped");

    await expect(response).rejects.toThrow("sidecar stopped");
  });
});
