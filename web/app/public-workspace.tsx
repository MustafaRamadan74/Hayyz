"use client";

import Link from "next/link";
import dynamic from "next/dynamic";
import type { ReferenceGeometry } from "./lib/api";
import { Brand } from "./workspace-shell";
import { PreferenceControls, usePreferences } from "./preferences";
import SessionPanel from "./sign-in/session-panel";

const ReferenceMap = dynamic(() => import("./reference-map"), { ssr: false });

function PublicHeader({ signIn }: { signIn?: boolean }) {
  const { copy } = usePreferences();
  return (
    <header className="public-header">
      <Brand />
      <div className="ui-actions">
        <PreferenceControls />
        {signIn && <Link href="/sign-in" className="ui-button primary">{copy.signIn}</Link>}
      </div>
    </header>
  );
}

export function SignInFrame({ notice }: {
  reference?: ReferenceGeometry | null; notice?: "noRole" | "passwordChanged";
}) {
  return (
    <div className="public-shell">
      <PublicHeader />
      <main className="auth-solo-stage">
        <SessionPanel notice={notice} />
      </main>
    </div>
  );
}

export function NotFoundView({ signedIn }: { signedIn: boolean }) {
  const { locale, theme } = usePreferences();
  const ar = locale === "ar";
  const href = signedIn ? "/workspace" : "/sign-in";
  const cta = signedIn
    ? (ar ? "العودة للرئيسية" : "Back to Home")
    : (ar ? "الانتقال لتسجيل الدخول" : "Go to Sign In");

  return (
    <div className="public-shell">
      <PublicHeader signIn={!signedIn} />
      <main className="auth-solo-stage">
        <section className="auth-card not-found-card" aria-labelledby="not-found-title">
          <img
            className="auth-official-logo"
            src={theme === "dark" ? "/acud-logo-dark.png" : "/acud-logo-light.png"}
            alt="ACUD"
            width={400}
            height={173}
          />
          <p className="not-found-code" dir="ltr">404</p>
          <h1 id="not-found-title">{ar ? "الصفحة غير موجودة" : "Page Not Found"}</h1>
          <p className="auth-card-subtitle">
            {ar
              ? "تعذّر العثور على الصفحة المطلوبة أو تم نقل مسارها."
              : "The page you requested could not be found or its route has moved."}
          </p>
          <Link href={href} className="ui-button primary">
            {cta}
          </Link>
        </section>
      </main>
    </div>
  );
}

export function PublicReference({ reference, apiOrigin }: { reference: ReferenceGeometry | null; apiOrigin: string }) {
  const { copy, locale } = usePreferences();
  return (
    <div className="public-shell">
      <PublicHeader signIn />
      <main className="reference-page">
        <div className="reference-heading">
          <h1>{copy.referenceTitle}</h1>
          <p className={"connection" + (reference ? "" : " disconnected")}>
            <span aria-hidden="true" />{reference ? copy.connected : copy.disconnected}
          </p>
        </div>
        <section className="reference-sheet" aria-labelledby="reference-title">
          <div className="reference-details">
            <h2 id="reference-title">{copy.zone}</h2>
            <p>{copy.referenceDescription}</p>
            <dl className="data-list">
              <div><dt>{copy.coordinateSystem}</dt><dd dir="ltr">Egypt 1907 / Red Belt</dd></div>
              <div>
                <dt>{copy.projection}</dt>
                <dd><bdi className="technical" dir="ltr">{reference ? "EPSG:" + reference.srid : copy.emptyValue}</bdi></dd>
              </div>
              <div>
                <dt>{copy.calculatedArea}</dt>
                <dd className="reference-area">
                  {reference?.areaSquareMetres.toLocaleString(locale) ?? copy.emptyValue} <small>{locale === "ar" ? "م²" : "m²"}</small>
                </dd>
              </div>
            </dl>
          </div>
          <div className="reference-drawing">
            {reference ? <ReferenceMap reference={reference} /> : <p role="status">{copy.disconnected} <Link href="/">{copy.retry}</Link></p>}
          </div>
        </section>
        <footer className="reference-footer">
          <Link href={apiOrigin + "/api/v1/health"}>API health</Link>
          <Link href={apiOrigin + "/swagger/index.html"}>Swagger UI</Link>
        </footer>
      </main>
    </div>
  );
}
