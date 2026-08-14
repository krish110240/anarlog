export interface CaptureResponse<T> {
  id: string;
  ok: boolean;
  result?: T;
  error?: { code: string; message: string };
}

export interface CaptureSessionSnapshot {
  state: "recording" | "paused" | "stopped" | "idle";
  sessionId?: string;
  sessionDirectory: string | null;
  streams?: Array<{
    id: string;
    sampleRate: number;
    channels: number;
    bitsPerSample: number;
  }>;
  dropouts?: number;
}

export interface CaptureHello {
  protocolVersion: number;
  capabilities: string[];
}

type PendingRequest = {
  resolve: (value: unknown) => void;
  reject: (reason: Error) => void;
  timeout: ReturnType<typeof setTimeout>;
};

export class CaptureProtocolClient {
  private buffer = "";
  private sequence = 0;
  private closed = false;
  private readonly pending = new Map<string, PendingRequest>();

  constructor(private readonly writeLine: (line: string) => Promise<void>) {}

  receive(chunk: string) {
    this.buffer += chunk;
    const lines = this.buffer.split(/\r?\n/);
    this.buffer = lines.pop() ?? "";
    for (const line of lines) {
      if (!line.trim()) continue;
      this.receiveLine(line);
    }
  }

  request<T>(method: string, params?: Record<string, unknown>): Promise<T> {
    if (this.closed) {
      return Promise.reject(new Error("The call capture process is closed."));
    }

    const id = `capture-${++this.sequence}`;
    return new Promise<T>((resolve, reject) => {
      const timeout = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`Call capture '${method}' timed out.`));
      }, 15_000);
      this.pending.set(id, {
        resolve: resolve as (value: unknown) => void,
        reject,
        timeout,
      });
      void this.writeLine(`${JSON.stringify({ id, method, params })}\n`).catch(
        (error) => {
          clearTimeout(timeout);
          this.pending.delete(id);
          reject(error instanceof Error ? error : new Error(String(error)));
        },
      );
    });
  }

  close(reason = "The call capture process exited.") {
    this.closed = true;
    for (const request of this.pending.values()) {
      clearTimeout(request.timeout);
      request.reject(new Error(reason));
    }
    this.pending.clear();
  }

  private receiveLine(line: string) {
    let message: CaptureResponse<unknown> | { event: string };
    try {
      message = JSON.parse(line) as CaptureResponse<unknown> | { event: string };
    } catch {
      console.warn("[cos-capture] ignored invalid protocol output", line);
      return;
    }
    if (!("id" in message) || typeof message.id !== "string") return;

    const request = this.pending.get(message.id);
    if (!request) return;
    clearTimeout(request.timeout);
    this.pending.delete(message.id);
    if (message.ok) {
      request.resolve(message.result);
    } else {
      const code = message.error?.code ?? "unknown_error";
      request.reject(
        new Error(`${message.error?.message ?? "Call capture failed."} (${code})`),
      );
    }
  }
}
