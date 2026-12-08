"use client";

import { type FormEvent, useState } from "react";
import Link from "next/link";
import type { Profile } from "../lib/workspace";
import type { Copy } from "../lib/copy";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { RoleName } from "../workspace-shell";
import { sessionPost } from "../lib/session-client";

export default function SessionPanel({ notice }: { notice?: "noRole" | "passwordChanged" }) {
  const { copy } = usePreferences();
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState<keyof Copy | null>(null);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage(null);
    try {
      const result = await sessionPost("auth/login", {
        userName: form.get("username"),
        password: form.get("password"),
      });
      if (result.ok) {
        window.location.replace("/workspace");
        return;
      }
      setMessage(result.status === 429 ? "rateLimit" : result.status === 401 ? "authFailure" : "signInError");
    } catch {
      setMessage("authUnavailable");
    }
    setPending(false);
  }

  return (
    <section className="auth-card" aria-labelledby="session-title">
      <div className="auth-card-logo">
        <Icon name="logo" size={24} />
      </div>
      <h1 id="session-title">{copy.signInTitle}</h1>
      <p className="auth-card-subtitle">{copy.signInHint}</p>
      <form className="ui-form" onSubmit={signIn} aria-busy={pending}>
        <label htmlFor="sign-in-username">{copy.username}</label>
        <input id="sign-in-username" name="username" dir="ltr" autoComplete="username" required maxLength={256} />
        <label htmlFor="sign-in-password">{copy.password}</label>
        <input id="sign-in-password" type="password" name="password" dir="ltr" autoComplete="current-password" required maxLength={128} />
        <button type="submit" className="ui-button primary" disabled={pending}>
          {pending ? copy.signingIn : copy.signIn}
        </button>
      </form>
      {message ? (
        <p role="alert" className="inline-status">{copy[message]}</p>
      ) : (
        notice && <p role="status" className="inline-status">{copy[notice]}</p>
      )}
      <div className="auth-card-footer">{copy.signInSupport}</div>
    </section>
  );
}

export function AccountPanel({ profile }: { profile: Profile }) {
  const { copy, locale } = usePreferences();
  const scopes = Array.from(new Set(profile.grants.map(g => g.scopeCode).filter(Boolean)));
  const actions = Array.from(new Set(profile.grants.map(g => g.action).filter(Boolean)));

  return (
    <section className="panel-page" aria-labelledby="account-title">
      <h1 id="account-title">{copy.session}</h1>
      <p className="session-identity">
        <bdi dir="ltr">{profile.userName}</bdi>
        {profile.roles.map(role => (
          <span key={role} className="record-state active-state">
            <RoleName name={role} />
          </span>
        ))}
      </p>

      <dl className="data-list">
        <div>
          <dt>{locale === "ar" ? "النطاقات المصرح بها" : "Authorized scopes"}</dt>
          <dd>
            {scopes.length ? (
              <div style={{ display: "flex", flexWrap: "wrap", gap: "6px", marginTop: "4px" }}>
                {scopes.map(code => (
                  <span key={code} className="record-state">
                    {locale === "ar" ? "نطاق " : "Scope "}{code}
                  </span>
                ))}
              </div>
            ) : copy.emptyValue}
          </dd>
        </div>
        <div>
          <dt>{locale === "ar" ? "الصلاحيات المفعلة" : "Active grants"}</dt>
          <dd>
            {actions.length ? (
              <div style={{ display: "flex", flexWrap: "wrap", gap: "6px", marginTop: "4px" }}>
                {actions.map(action => (
                  <span key={action} className="record-state">{action}</span>
                ))}
              </div>
            ) : copy.emptyValue}
          </dd>
        </div>
      </dl>

      <p className="inline-status" style={{ marginBlockStart: "18px" }}>
        <Icon name="shield" size={16} />{" "}
        {copy.adminPasswordNote}
      </p>

      <div style={{ marginBlockStart: "16px" }}>
        <Link href="/workspace" className="ui-button secondary">{copy.returnWorkspace}</Link>
      </div>
    </section>
  );
}
