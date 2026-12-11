"""Private Chromium worker for server-generated parcel cards, analytics reports, and chunked multi-page PDFs."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from gzip import GzipFile
from io import BytesIO
import json
from os import environ
from pathlib import Path
from shutil import copyfileobj
from subprocess import DEVNULL, SubprocessError, run
from tempfile import TemporaryDirectory
from threading import BoundedSemaphore

MAX_BODY_BYTES = 5 * 1024 * 1024  # 5 MiB ceiling per Section 8 Phase 04
MAX_DOCUMENT_BYTES = 32 * 1024 * 1024
slots = BoundedSemaphore(int(environ.get("ACUD_PDF_SLOTS", "2")))


def _render_html_to_pdf(html_bytes: bytes, timeout_seconds: int = 35) -> bytes:
    browser_override = environ.get("ACUD_CHROMIUM_BIN", "").strip()
    browser = browser_override or "chromium-headless-shell"
    with TemporaryDirectory() as directory:
        folder = Path(directory)
        source = folder / "card.html"
        output = folder / "card.pdf"
        source.write_bytes(html_bytes)
        cmd = [browser]
        if browser_override:
            cmd.append("--headless=new")
        cmd.extend([
            "--no-sandbox",
            "--no-zygote",
            "--single-process",
            "--disable-dev-shm-usage",
            "--disable-gpu",
            "--disable-background-networking",
            "--disable-javascript",
            "--no-pdf-header-footer",
            f"--user-data-dir={folder / 'profile'}",
            f"--print-to-pdf={output}",
            source.as_uri(),
        ])
        run(
            cmd,
            check=True,
            timeout=timeout_seconds,
            stdout=DEVNULL,
            stderr=DEVNULL,
        )
        return output.read_bytes()


def _merge_pdf_chunks(parts: list[Path], output: Path) -> None:
    from pypdf import PdfReader, PdfWriter

    writer = PdfWriter()
    for part in parts:
        with part.open("rb") as source:
            reader = PdfReader(source)
            for page in reader.pages:
                writer.add_page(page)
            writer.reset_translation(reader)
    with output.open("wb") as merged:
        writer.write(merged)


class Renderer(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/health":
            payload = b'{"status":"ok","maxBytes":5242880}'
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)
            return
        self.send_error(404)

    def do_POST(self):
        if self.path not in ("/render", "/render-chunked"):
            self.send_error(404)
            return
        try:
            size = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            self.send_error(400)
            return
        if not 0 < size <= MAX_BODY_BYTES:
            self.send_error(413)
            return
        encoding = self.headers.get("Content-Encoding", "identity").lower()
        if encoding != "identity" and (encoding != "gzip" or self.path != "/render-chunked"):
            self.send_error(415)
            return
        if not slots.acquire(blocking=False):
            self.send_error(503)
            return
        try:
            self.connection.settimeout(30)
            raw = self.rfile.read(size)
            if self.path == "/render":
                pdf = _render_html_to_pdf(raw, timeout_seconds=35)
            else:
                if encoding == "gzip":
                    try:
                        with GzipFile(fileobj=BytesIO(raw)) as document:
                            raw = document.read(MAX_DOCUMENT_BYTES + 1)
                    except (EOFError, OSError):
                        self.send_error(400)
                        return
                    if len(raw) > MAX_DOCUMENT_BYTES:
                        self.send_error(413)
                        return
                body = json.loads(raw.decode("utf-8"))
                del raw
                chunks = body.get("chunks") if isinstance(body, dict) else None
                if not isinstance(chunks, list) or not chunks:
                    self.send_error(400)
                    return
                if len(chunks) == 1:
                    pdf = _render_html_to_pdf(str(chunks[0]).encode("utf-8"), timeout_seconds=35)
                else:
                    self.write_chunked_pdf(chunks)
                    return
            self.send_response(200)
            self.send_header("Content-Type", "application/pdf")
            self.send_header("Content-Length", str(len(pdf)))
            self.end_headers()
            self.wfile.write(pdf)
        except (OSError, SubprocessError, ValueError, json.JSONDecodeError):
            self.send_error(503)
        finally:
            slots.release()

    def write_chunked_pdf(self, chunks: list[str]) -> None:
        # Finish Chromium before constructing the merged document in memory.
        with TemporaryDirectory() as directory:
            folder = Path(directory)
            parts = []
            for number, html in enumerate(chunks):
                part = folder / f"chunk-{number}.pdf"
                part.write_bytes(_render_html_to_pdf(str(html).encode("utf-8")))
                parts.append(part)
            output = folder / "report.pdf"
            _merge_pdf_chunks(parts, output)
            self.send_response(200)
            self.send_header("Content-Type", "application/pdf")
            self.send_header("Content-Length", str(output.stat().st_size))
            self.end_headers()
            with output.open("rb") as pdf:
                copyfileobj(pdf, self.wfile, length=64 * 1024)


ThreadingHTTPServer((environ.get("ACUD_WORKER_HOST", "0.0.0.0"), 8090), Renderer).serve_forever()
