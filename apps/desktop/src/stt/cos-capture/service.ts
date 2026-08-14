import { documentDir, join } from "@tauri-apps/api/path";
import { Command, type Child } from "@tauri-apps/plugin-shell";
import { useSyncExternalStore } from "react";

import {
  type CaptureHello,
  CaptureProtocolClient,
  type CaptureSessionSnapshot,
} from "./client";

export type CallCaptureState = {
  status: "idle" | "starting" | "recording" | "paused" | "stopping" | "error";
  ownerSessionId: string | null;
  recordingDirectory: string | null;
  error: string | null;
};

const initialState: CallCaptureState = {
  status: "idle",
  ownerSessionId: null,
  recordingDirectory: null,
  error: null,
};

class CallCaptureService {
  private state = initialState;
  private readonly listeners = new Set<() => void>();
  private client: CaptureProtocolClient | null = null;
  private child: Child | null = null;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = () => this.state;

  async start(ownerSessionId: string) {
    if (this.state.status !== "idle" && this.state.status !== "error") return;
    this.setState({
      status: "starting",
      ownerSessionId,
      recordingDirectory: null,
      error: null,
    });

    try {
      const command = Command.sidecar("binaries/cos-capture", ["--serve"]);
      let spawnedChild: Child | null = null;
      const protocol = new CaptureProtocolClient((line) => {
        if (!spawnedChild) {
          throw new Error("Call capture has not finished starting.");
        }
        return spawnedChild.write(line);
      });
      command.stdout.on("data", (data) => protocol.receive(data));
      command.stderr.on("data", (data) =>
        console.error("[cos-capture]", data),
      );
      command.on("close", ({ code }) => {
        protocol.close(`Call capture exited with code ${code ?? "unknown"}.`);
        if (this.state.status !== "idle") {
          this.setState({ ...this.state, status: "error", error: "Call capture stopped unexpectedly." });
        }
      });
      spawnedChild = await command.spawn();
      this.child = spawnedChild;
      this.client = protocol;

      const hello = await protocol.request<CaptureHello>("hello");
      if (hello.protocolVersion !== 1) {
        throw new Error(`Unsupported capture protocol ${hello.protocolVersion}.`);
      }
      const recordingsRoot = await join(
        await documentDir(),
        "Ai notetaker",
        "recordings",
        "calls",
        ownerSessionId,
      );
      const result = await protocol.request<CaptureSessionSnapshot>("start", {
        recordingsRoot,
        mode: "call",
        source: "mic",
      });
      this.setState({
        status: "recording",
        ownerSessionId,
        recordingDirectory: result.sessionDirectory,
        error: null,
      });
    } catch (error) {
      await this.forceClose();
      this.setState({
        status: "error",
        ownerSessionId,
        recordingDirectory: null,
        error: error instanceof Error ? error.message : String(error),
      });
    }
  }

  async stop() {
    if (!this.client || this.state.status === "stopping") return;
    this.setState({ ...this.state, status: "stopping", error: null });
    try {
      const result = await this.client.request<CaptureSessionSnapshot>("stop");
      void this.client.request("shutdown").catch(() => undefined);
      this.client.close();
      this.client = null;
      this.child = null;
      this.setState({
        status: "idle",
        ownerSessionId: null,
        recordingDirectory: result.sessionDirectory,
        error: null,
      });
    } catch (error) {
      await this.forceClose();
      this.setState({
        ...this.state,
        status: "error",
        error: error instanceof Error ? error.message : String(error),
      });
    }
  }

  async pause() {
    if (!this.client || this.state.status !== "recording") return;
    await this.client.request("pause");
    this.setState({ ...this.state, status: "paused" });
  }

  async resume() {
    if (!this.client || this.state.status !== "paused") return;
    await this.client.request("resume");
    this.setState({ ...this.state, status: "recording" });
  }

  private async forceClose() {
    this.client?.close();
    this.client = null;
    const child = this.child;
    this.child = null;
    if (child) await child.kill().catch(() => undefined);
  }

  private setState(state: CallCaptureState) {
    this.state = state;
    for (const listener of this.listeners) listener();
  }
}

export const callCaptureService = new CallCaptureService();

export function useCallCapture() {
  return useSyncExternalStore(
    callCaptureService.subscribe,
    callCaptureService.getSnapshot,
    callCaptureService.getSnapshot,
  );
}
