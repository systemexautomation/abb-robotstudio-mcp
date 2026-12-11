/**
 * ABB RobotStudio MCP Server — SDK Bridge Client
 * v3.0.0 — HTTP client to ClaudeBridge Add-In (port 58080)
 */

import { AsyncLocalStorage } from "node:async_hooks";
import { BRIDGE_URL } from "./config.js";
import { callInstance } from "./instances.js";

// Add-in of the RobotStudio instance chosen for this call; ABB_BRIDGE_URL when no instance file exists.
export function bridgeUrl(): string {
  return callInstance()?.url ?? BRIDGE_URL;
}

// Controller targeted by the current tool call (station with several controllers).
// The add-in reads it from the `controller` query parameter; absent = first controller.
const _controller = new AsyncLocalStorage<string | undefined>();

export function runWithController<T>(name: string | undefined, fn: () => T): T {
  return _controller.run(name, fn);
}

export class BridgeError extends Error {
  statusCode: number;
  context: string;
  constructor(message: string, statusCode: number, context: string) {
    super(message);
    this.name = "BridgeError";
    this.statusCode = statusCode;
    this.context = context;
  }
}

// Asked when a request times out: the add-in lists RobotStudio's open dialogs without using the
// UI thread (a dialog waiting for an answer blocks every tool). Claude never answers them.
async function blockingDialogs(): Promise<string> {
  try {
    const res = await fetch(`${bridgeUrl()}/ui/dialogs`, { signal: AbortSignal.timeout(3000) });
    const j = (await res.json()) as { dialogs?: string[] };
    if (j.dialogs?.length)
      return `A dialog is waiting for an answer in RobotStudio: ${j.dialogs.join(" | ")}. ` +
        "Ask the user to answer it in RobotStudio (never answer it yourself), then retry. " +
        "The add-in has cancelled the request: it will not run later.";
  } catch { /* older add-in or no answer */ }
  return "The RobotStudio UI thread may be busy (long operation or an open dialog).";
}

export async function bridge<T = any>(
  path: string,
  method: "GET" | "POST" = "GET",
  body?: object,
  timeoutMs: number = 15000,
  retries: number = 0
): Promise<T> {
  let lastError: Error | undefined;

  for (let attempt = 0; attempt <= retries; attempt++) {
    if (attempt > 0) {
      // 1-second backoff for retries
      await new Promise((resolve) => setTimeout(resolve, 1000));
    }

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeoutMs);

    try {
      const target = _controller.getStore();
      // _timeout: the add-in cancels the request a little before this client gives up
      const fullPath = path + (path.includes("?") ? "&" : "?") + `_timeout=${timeoutMs}` +
        (target ? "&controller=" + encodeURIComponent(target) : "");
      const res = await fetch(`${bridgeUrl()}${fullPath}`, {
        method,
        headers: body ? { "Content-Type": "application/json" } : {},
        body: body ? JSON.stringify(body) : null,
        signal: controller.signal,
      });
      const json = (await res.json()) as Record<string, unknown>;
      if (json.error) throw new BridgeError(String(json.error), res.status, path);
      return json as T;
    } catch (e: any) {
      lastError = e;
      if (e instanceof BridgeError) throw e; // don't retry bridge errors
      if (e.name === "AbortError") {
        throw new Error(
          `Request to ClaudeBridge timed out after ${timeoutMs}ms. ` + (await blockingDialogs())
        );
      }
      if (e.cause?.code === "ECONNREFUSED" || e.message?.includes("ECONNREFUSED")) {
        throw new Error(
          `Cannot connect to ClaudeBridge at ${bridgeUrl()}. Is RobotStudio running with the Add-In loaded?`
        );
      }
      // Only retry on transient fetch errors (not timeout, not connection refused)
      if (attempt >= retries) throw e;
    } finally {
      clearTimeout(timer);
    }
  }
  throw lastError ?? new Error("Bridge request failed");
}
