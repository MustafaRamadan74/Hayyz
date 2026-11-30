import ReferenceMap from "./reference-map";
import Link from "next/link";
import { readReference } from "./lib/api";

export const dynamic = "force-dynamic";

export default async function Home() {
  const reference = await readReference();
  const apiOrigin = process.env.HAYYIZ_PUBLIC_API_ORIGIN ?? "http://127.0.0.1:5080";
  return <main>
    <header><a className="brand" href="/" aria-label="Hayyiz home"><span className="mark" aria-hidden="true">◈</span> Hayyiz <span lang="ar" dir="rtl">حيّز</span></a><Link className="local" href="/sign-in">Sign in</Link></header>
    <section className="intro"><div><p className="kicker">Land &amp; assets</p><h1>Spatial workspace</h1></div>
      <span className={"status" + (reference ? "" : " unavailable")}><i />{reference ? "Database connected" : "Connection unavailable"}</span>
    </section>
    <section className="sheet" aria-labelledby="reference-title">
      <div className="details"><p className="kicker">Reference geometry</p><h2 id="reference-title">Red Belt</h2>
        <p className="description">A local survey rectangle used to check map coordinates and area.</p>
        <dl><div><dt>Coordinate system</dt><dd>Egypt 1907 / Red Belt</dd></div><div><dt>Projection</dt><dd className="mono">{reference ? "EPSG:" + reference.srid : "Unavailable"}</dd></div><div><dt>Calculated area</dt><dd className="area">{reference ? reference.areaSquareMetres.toLocaleString("en-US") : "—"} <small>m²</small></dd></div></dl>
      </div>
      <div className="drawing">{reference ? <ReferenceMap reference={reference} /> : <div className="empty" role="status">The reference geometry could not be loaded. <a href="/">Retry connection</a></div>}</div>
    </section>
    <footer><span>Hayyiz / Development</span><nav aria-label="Developer tools"><a href={apiOrigin + "/api/v1/health"}>API health ↗</a><a href={apiOrigin + "/swagger/index.html"}>Swagger UI ↗</a></nav></footer>
  </main>;
}
