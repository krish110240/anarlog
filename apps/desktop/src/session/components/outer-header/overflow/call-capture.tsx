import { PhoneCall, Stop } from "@phosphor-icons/react";

import { DropdownMenuItem } from "@anlg/ui/components/ui/dropdown-menu";

import {
  callCaptureService,
  useCallCapture,
} from "~/stt/cos-capture/service";

export function CallCapture({ sessionId }: { sessionId: string }) {
  const state = useCallCapture();
  const active = state.status !== "idle" && state.status !== "error";
  const belongsToSession = state.ownerSessionId === sessionId;
  const busy = state.status === "starting" || state.status === "stopping";

  const handleClick = () => {
    if (active && belongsToSession) {
      void callCaptureService.stop();
    } else {
      void callCaptureService.start(sessionId);
    }
  };

  const label = busy
    ? state.status === "starting"
      ? "Starting call capture…"
      : "Stopping call capture…"
    : active && belongsToSession
      ? "Stop call capture"
      : "Start call capture";

  return (
    <DropdownMenuItem
      className="cursor-pointer"
      onClick={handleClick}
      disabled={busy || (active && !belongsToSession)}
      title={state.error ?? undefined}
    >
      {active && belongsToSession ? <Stop /> : <PhoneCall />}
      <span>{label}</span>
    </DropdownMenuItem>
  );
}
