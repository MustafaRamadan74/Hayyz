import Link from "next/link";
import SessionPanel from "./session-panel";

export default function SignInPage() {
  return <main>
    <header>
      <Link href="/" className="brand">Hayyiz <span lang="ar" dir="rtl">حيّز</span></Link>
    </header>
    <section className="session-card" aria-labelledby="session-title">
      <SessionPanel />
    </section>
  </main>;
}
