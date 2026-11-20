let csrf: Promise<string> | undefined;
export function resetCsrf() { csrf = undefined; }

export async function apiFetch(input: string, init: RequestInit = {}): Promise<Response> {
  const method = (init.method ?? "GET").toUpperCase();
  const headers = new Headers(init.headers);
  if (!["GET", "HEAD", "OPTIONS"].includes(method)) {
    csrf ??= fetch("/api/auth/csrf", { credentials: "same-origin" }).then(async response => {
      if (!response.ok) throw new Error("Không khởi tạo được phiên xác thực yêu cầu.");
      return (await response.json() as { token: string }).token;
    }).catch(error => { resetCsrf(); throw error; });
    headers.set("X-CSRF-TOKEN", await csrf);
  }
  const response = await fetch(input, { ...init, headers, credentials: "same-origin" });
  if (response.status === 401 && input !== "/api/auth/login") {
    resetCsrf();
    window.dispatchEvent(new Event("ioc-session-expired"));
  }
  return response;
}
