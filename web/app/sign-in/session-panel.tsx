"use client";

import { type FormEvent, useEffect, useState } from "react";

type Profile = { userName: string; roles: string[] };

async function readProfile() {
  const response = await fetch("/api/v1/me", { cache: "no-store" });
  if (response.status === 401) return null;
  if (!response.ok) throw new Error("service unavailable");
  return await response.json() as Profile;
}

async function post(path: string, body?: object) {
  const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
  if (!csrf.ok) throw new Error("request token unavailable");
  const { token } = await csrf.json() as { token: string };
  return fetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-Token": token },
    body: body ? JSON.stringify(body) : undefined,
  });
}

export default function SessionPanel() {
  const [profile, setProfile] = useState<Profile | null>(null);
  const [ready, setReady] = useState(false);
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState("");

  useEffect(() => {
    let mounted = true;
    readProfile()
      .then(account => { if (mounted) setProfile(account); })
      .catch(() => { if (mounted) setMessage("Could not reach the sign-in service."); })
      .finally(() => { if (mounted) setReady(true); });
    return () => { mounted = false; };
  }, []);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage("");
    try {
      const response = await post("/api/v1/auth/login", { userName: form.get("username"), password: form.get("password") });
      if (response.ok) setProfile(await readProfile());
      else setMessage(response.status === 429 ? "Too many attempts. Try again shortly." :
        response.status === 401 ? "The username or password could not be verified." : "Could not sign in. Try again.");
    } catch { setMessage("Could not reach the sign-in service."); }
    finally { setPending(false); }
  }

  async function signOut() {
    setPending(true);
    setMessage("");
    try {
      const response = await post("/api/v1/auth/logout");
      if (response.ok || response.status === 401) setProfile(null);
      else setMessage("Could not sign out. Try again.");
    } catch { setMessage("Could not reach the sign-in service."); }
    finally { setPending(false); }
  }

  async function changePassword(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage("");
    try {
      const response = await post("/api/v1/auth/password", {
        currentPassword: form.get("current"), newPassword: form.get("new"),
      });
      if (response.ok) {
        setProfile(null);
        setMessage("Password changed. Sign in with your new password.");
      } else if (response.status === 401) {
        setProfile(null);
        setMessage("Your session expired. Sign in again.");
      } else setMessage("Check the current password and use at least 12 characters, including upper and lower case, a digit and a symbol.");
    } catch { setMessage("Could not reach the sign-in service."); }
    finally { setPending(false); }
  }

  if (!ready) return <p role="status">Checking your session…</p>;
  return <>
    <h1 id="session-title">{profile ? "Your session" : "Sign in to Hayyiz"}</h1>
    {profile ? <>
      <p>{profile.userName} · {profile.roles.join(", ")}</p>
      <button type="button" onClick={signOut} disabled={pending}>Sign out</button>
      <form onSubmit={changePassword}>
        <label>Current password<input type="password" name="current" autoComplete="current-password" required maxLength={128} /></label>
        <label>New password<input type="password" name="new" autoComplete="new-password" required minLength={12} maxLength={128} /></label>
        <button disabled={pending}>Change password</button>
      </form>
    </> : <form onSubmit={signIn}>
      <label>Username<input name="username" autoComplete="username" required maxLength={256} /></label>
      <label>Password<input type="password" name="password" autoComplete="current-password" required maxLength={128} /></label>
      <button disabled={pending}>{pending ? "Signing in…" : "Sign in"}</button>
    </form>}
    {message && <p role="status">{message}</p>}
  </>;
}
