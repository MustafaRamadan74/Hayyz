"use client";

import { type FormEvent, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { toast } from "sonner";
import type { Profile } from "../lib/workspace";
import type { Copy } from "../lib/copy";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { RoleName } from "../workspace-shell";
import { sessionPost } from "../lib/session-client";

export default function SessionPanel({ notice }: { notice?: "noRole" | "passwordChanged" }) {
  const { copy, locale, theme } = usePreferences();
  const [pending, setPending] = useState(false);
  const [showPassword, setShowPassword] = useState(false);
  const [message, setMessage] = useState<keyof Copy | null>(null);
  const abortRef = useRef<AbortController | null>(null);

  useEffect(() => () => { abortRef.current?.abort(); }, []);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setPending(true);
    setMessage(null);
    abortRef.current?.abort();
    const controller = new AbortController();
    abortRef.current = controller;
    let timedOut = false;
    const coldStartTimer = setTimeout(() => {
      setMessage("wakingServer");
      toast.info(copy.wakingServer);
    }, 6000);
    const hardTimeoutTimer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, 45000);
    try {
      const result = await sessionPost("auth/login", {
        userName: form.get("username"),
        password: form.get("password"),
      }, "POST", controller.signal);
      if (result.ok) {
        window.location.replace("/workspace");
        return;
      }
      const nextMsg: keyof Copy = result.status === 429 ? "rateLimit" : result.status === 401 ? "authFailure" : "signInError";
      setMessage(nextMsg);
      if (result.status >= 500) toast.error(copy.signInError);
    } catch {
      const errMsg: keyof Copy = timedOut ? "signInTimeout" : "authUnavailable";
      setMessage(errMsg);
      toast.error(copy[errMsg]);
    } finally {
      clearTimeout(coldStartTimer);
      clearTimeout(hardTimeoutTimer);
      if (abortRef.current === controller) abortRef.current = null;
      setPending(false);
    }
  }

  return (
    <section className="auth-card" aria-labelledby="session-title">
      <img
        className="auth-official-logo"
        src={theme === "dark" ? "/acud-logo-dark.png" : "/acud-logo-light.png"}
        alt="ACUD — Administrative Capital for Urban Development"
        width={245}
        height={173}
      />
      <h1 id="session-title">{copy.signInTitle}</h1>
      <p className="auth-card-subtitle">{copy.signInHint}</p>
      <form className="ui-form" onSubmit={signIn} aria-busy={pending}>
        <label htmlFor="sign-in-username">{copy.username}</label>
        <input id="sign-in-username" name="username" dir="ltr" autoComplete="username" required maxLength={256} />
        <label htmlFor="sign-in-password">{copy.password}</label>
        <div className="password-field-wrap">
          <input
            id="sign-in-password"
            type={showPassword ? "text" : "password"}
            name="password"
            dir="ltr"
            autoComplete="current-password"
            required
            maxLength={128}
          />
          <button
            type="button"
            className="password-toggle-btn"
            aria-label={showPassword ? (locale === "ar" ? "إخفاء كلمة المرور" : "Hide password") : (locale === "ar" ? "إظهار كلمة المرور" : "Show password")}
            title={showPassword ? (locale === "ar" ? "إخفاء كلمة المرور" : "Hide password") : (locale === "ar" ? "إظهار كلمة المرور" : "Show password")}
            aria-pressed={showPassword}
            onClick={() => setShowPassword(v => !v)}
          >
            <Icon name={showPassword ? "eyeOff" : "eye"} size={18} />
          </button>
        </div>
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
