"use client";

import Link from "next/link";
import dynamic from "next/dynamic";
import type { ReferenceGeometry } from "./lib/api";
import { Brand } from "./workspace-shell";
import { Icon } from "./icons";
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

export function SignInFrame({ reference, notice }: {
  reference: ReferenceGeometry | null; notice?: "noRole" | "passwordChanged";
}) {
  const { copy, locale } = usePreferences();
  return (
    <div className="public-shell">
      <PublicHeader />
      <main className="auth-split">
        <aside className="auth-map-stage" aria-labelledby="auth-map-title">
          <div className="auth-map-overlay">
            {reference ? (
              <ReferenceMap reference={reference} />
            ) : (
              <div className="map-surface" style={{ blockSize: "100%", inlineSize: "100%" }} />
            )}
            <div className="auth-map-badge">
              <div className="auth-map-badge-row" id="auth-map-title">
                <Icon name="layers" size={16} />
                <span>{copy.zone} · <bdi className="technical" dir="ltr">EPSG:{reference?.srid ?? 22992}</bdi></span>
              </div>
              <div className="auth-map-badge-sub">
                {locale === "ar"
                  ? "العاصمة الإدارية للتنمية العمرانية — منصة الحوكمة العقارية والمساحية"
                  : "Administrative Capital for Urban Development · Enterprise GIS"}
              </div>
            </div>
          </div>
        </aside>
        <section className="auth-form-stage">
          <SessionPanel notice={notice} />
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
