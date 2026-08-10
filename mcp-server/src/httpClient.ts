export interface WorldBoxClientOptions {
  baseUrl?: string;
  timeoutMs?: number;
}

export class WorldBoxUnavailableError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "WorldBoxUnavailableError";
  }
}

export class WorldBoxRequestError extends Error {
  status: number;
  reason: string;
  constructor(message: string, status: number, reason: string) {
    super(message);
    this.name = "WorldBoxRequestError";
    this.status = status;
    this.reason = reason;
  }
}

export class WorldBoxClient {
  private baseUrl: string;
  private timeoutMs: number;

  constructor(options: WorldBoxClientOptions = {}) {
    this.baseUrl = options.baseUrl ?? "http://127.0.0.1:8765";
    this.timeoutMs = options.timeoutMs ?? 8000;
  }

  async get(path: string): Promise<unknown> {
    return this.request("GET", path);
  }

  async post(path: string, body: unknown): Promise<unknown> {
    return this.request("POST", path, body);
  }

  private async request(method: string, path: string, body?: unknown): Promise<unknown> {
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), this.timeoutMs);
    let response: Response;
    try {
      response = await fetch(`${this.baseUrl}${path}`, {
        method,
        headers: body !== undefined ? { "Content-Type": "application/json" } : undefined,
        body: body !== undefined ? JSON.stringify(body) : undefined,
        signal: controller.signal,
      });
    } catch (err) {
      if (err instanceof Error && err.name === "AbortError") {
        throw new WorldBoxUnavailableError(
          "WorldBox no respondió a tiempo (el comando puede haberse ejecutado igual)"
        );
      }
      throw new WorldBoxUnavailableError(
        "WorldBox no está corriendo o el mod no cargó (no se pudo conectar a 127.0.0.1:8765)"
      );
    } finally {
      clearTimeout(timeout);
    }

    const payload = (await response.json().catch(() => ({}))) as { reason?: string };
    if (!response.ok) {
      throw new WorldBoxRequestError(
        `WorldBox rechazó el comando: ${payload.reason ?? response.statusText}`,
        response.status,
        payload.reason ?? response.statusText
      );
    }
    return payload;
  }
}
