"""Private Chromium worker for server-generated parcel cards."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from os import environ
from pathlib import Path
from subprocess import DEVNULL, SubprocessError, run
from tempfile import TemporaryDirectory
from threading import BoundedSemaphore

slots = BoundedSemaphore(int(environ.get("ACUD_PDF_SLOTS", "2")))


class Renderer(BaseHTTPRequestHandler):
    def do_POST(self):
        if self.path != "/render":
            self.send_error(404)
            return
        try:
            size = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            self.send_error(400)
            return
        if not 0 < size <= 256_000:
            self.send_error(413)
            return
        if not slots.acquire(blocking=False):
            self.send_error(503)
            return
        try:
            self.connection.settimeout(5)
            with TemporaryDirectory() as directory:
                folder = Path(directory)
                source = folder / "card.html"
                output = folder / "card.pdf"
                source.write_bytes(self.rfile.read(size))
                run(["chromium-headless-shell", "--no-sandbox", "--disable-gpu",
                     "--disable-background-networking", "--disable-javascript", "--no-pdf-header-footer",
                     f"--user-data-dir={folder/'profile'}", f"--print-to-pdf={output}", source.as_uri()],
                    check=True, timeout=15, stdout=DEVNULL, stderr=DEVNULL)
                pdf = output.read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "application/pdf")
            self.send_header("Content-Length", str(len(pdf)))
            self.end_headers()
            self.wfile.write(pdf)
        except (OSError, SubprocessError):
            self.send_error(503)
        finally:
            slots.release()


ThreadingHTTPServer((environ.get("ACUD_WORKER_HOST", "0.0.0.0"), 8090), Renderer).serve_forever()
