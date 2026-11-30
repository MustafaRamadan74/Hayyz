"use client";

import { type FormEvent, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import type { Profile } from "../lib/workspace";
import type { Copy } from "../lib/copy";
import { usePreferences } from "../preferences";
import { RoleName } from "../workspace-shell";
import { sessionPost } from "../lib/session-client";

export default function SessionPanel({ notice }: { notice?: "noRole" | "passwordChanged" }) {
  const { copy } = usePreferences();
  const router = useRouter();
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState<keyof Copy | null>(null);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage(null);
    try {
      const result = await sessionPost("auth/login", { userName: form.get("username"), password: form.get("password") });
      if (result.ok) {
        router.replace("/workspace");
        router.refresh();
        return;
      }
      setMessage(result.status === 429 ? "rateLimit" : result.status === 401 ? "authFailure" : "signInError");
    } catch {
      setMessage("authUnavailable");
    }
    setPending(false);
  }

  return <section className="auth-card" aria-labelledby="session-title">
    <h1 id="session-title">{copy.signInTitle}</h1>
    <p>{copy.signInHint}</p>
    <form className="ui-form" onSubmit={signIn} aria-busy={pending}>
      <label htmlFor="sign-in-username">{copy.username}</label>
      <input id="sign-in-username" name="username" dir="ltr" autoComplete="username" required maxLength={256} />
      <label htmlFor="sign-in-password">{copy.password}</label>
      <input id="sign-in-password" type="password" name="password" dir="ltr" autoComplete="current-password" required maxLength={128} />
      <button type="submit" className="ui-button primary" disabled={pending}>{pending ? copy.signingIn : copy.signIn}</button>
    </form>
    {message ? <p role="alert" className="inline-status">{copy[message]}</p>
      : notice && <p role="status" className="inline-status">{copy[notice]}</p>}
  </section>;
}

export function AccountPanel({ profile }: { profile: Profile }) {
  const { copy } = usePreferences();
  const router = useRouter();
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState<keyof Copy | null>(null);

  async function changePassword(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage(null);
    try {
      const response = await sessionPost("auth/password", {
        currentPassword: form.get("current"), newPassword: form.get("new"),
      });
      if (response.ok || response.status === 401) {
        router.replace(response.ok ? "/sign-in?reason=password" : "/sign-in");
        router.refresh();
        return;
      }
      setMessage("passwordError");
    } catch {
      setMessage("authUnavailable");
    }
    setPending(false);
  }
  return <section className="panel-page" aria-labelledby="account-title">
    <h1 id="account-title">{copy.session}</h1>
    <p className="session-identity"><bdi dir="ltr">{profile.userName}</bdi>
      {profile.roles.map(role => <span key={role}><RoleName name={role} /></span>)}</p>
    <form className="ui-form" onSubmit={changePassword} aria-busy={pending}>
      <label htmlFor="account-current">{copy.currentPassword}</label>
      <input id="account-current" type="password" name="current" dir="ltr" autoComplete="current-password" required maxLength={128} />
      <label htmlFor="account-new">{copy.newPassword}</label>
      <input id="account-new" type="password" name="new" dir="ltr" autoComplete="new-password" required minLength={12} maxLength={128} />
      <button className="ui-button primary" disabled={pending}>{copy.changePassword}</button>
    </form>
    {message && <p className="inline-status" role="alert">{copy[message]}</p>}
    <Link href="/workspace" className="ui-button secondary">{copy.returnWorkspace}</Link>
  </section>;
}
