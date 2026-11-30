"""Verify attachment bytes, permissions and transactional writes through the local web proxy."""
import base64
from concurrent.futures import ThreadPoolExecutor
import hashlib
import http.cookiejar
import json
import os
from pathlib import Path
import re
import subprocess
from urllib.error import HTTPError
from urllib.request import HTTPCookieProcessor, ProxyHandler, Request, build_opener
from uuid import UUID, uuid4


ORIGIN = os.environ["HAYYIZ_PLAYWRIGHT_ORIGIN"]
DB = os.environ["HAYYIZ_AUTH_TEST_DB"]
assert re.fullmatch(r"hayyiz_auth_test_[0-9a-f]{32}", DB)
scratch = Path(os.environ["HAYYIZ_DEMO_CREDENTIALS_DIR"])
logins = dict(line.split("\t", 1) for line in (scratch / "demo-logins.txt").read_text().splitlines())
fixtures = Path("tests/Hayyiz.IntegrationTests/Fixtures")
pdf1 = (fixtures / "attachment-v1.pdf").read_bytes()
pdf2 = (fixtures / "attachment-v2.pdf").read_bytes()
jpeg = (fixtures / "attachment.jpg").read_bytes()
png = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jV1sAAAAASUVORK5CYII=")


class Client:
    def __init__(self, user):
        self.http = build_opener(ProxyHandler({}), HTTPCookieProcessor(http.cookiejar.CookieJar()))
        csrf = self.json("/auth/csrf")["token"]
        body = json.dumps({"userName": user, "password": logins[user]}).encode()
        self.call("/auth/login", 204, body, {"Content-Type": "application/json", "X-CSRF-Token": csrf})
        self.csrf = self.json("/auth/csrf")["token"]

    def call(self, path, expected=200, body=None, headers=None, origin=ORIGIN):
        request = Request(origin + "/api/v1" + path, data=body, headers=headers or {})
        try:
            response = self.http.open(request, timeout=45)
        except HTTPError as error:
            response = error
        with response:
            if expected == 413 and response.code == 413:
                return b"", response.headers
            payload = response.read()
            assert response.code == expected, (request.get_method(), path, expected, response.code, payload[:320])
            return payload, response.headers

    def json(self, path):
        return json.loads(self.call(path)[0])

    def upload(self, path, name, content, *, key=None, title=None, date=None, expected=201, csrf=True, origin=ORIGIN):
        boundary = str(uuid4())
        fields = {"title": title, "documentDate": date}
        parts = [
            f'--{boundary}\r\nContent-Disposition: form-data; name="{field}"\r\n\r\n{value}\r\n'.encode()
            for field, value in fields.items() if value is not None
        ]
        parts.extend([
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\n'
            'Content-Type: application/octet-stream\r\n\r\n'.encode(),
            content, f"\r\n--{boundary}--\r\n".encode(),
        ])
        headers = {"Content-Type": f"multipart/form-data; boundary={boundary}"}
        if key != "":
            headers["Idempotency-Key"] = str(uuid4() if key is None else key)
        if csrf:
            headers["X-CSRF-Token"] = self.csrf
        raw, response = self.call(path, expected, b"".join(parts), headers, origin)
        if expected == 201:
            metadata = json.loads(raw)
            assert response["Location"] == (
                f"/api/v1{path.split('/versions')[0]}"
                + (f"/{metadata['documentId']}" if title is not None else "")
                + f"/versions/{metadata['versionNo']}"
            )
            assert metadata["sha256Hex"] == hashlib.sha256(content).hexdigest()
            assert metadata["sizeBytes"] == len(content)
            assert metadata["documentDate"] == date
            return metadata


clerk = Client("clerk01")
reader = Client("reviewer01")
clerk_other = Client("clerk02")
matches = Client("editor02").json("/features/search?q=MU20")["items"]
paths = {row["district"][-1]: f"/features/{UUID(row['featureId'])}/documents" for row in matches}
documents = paths["A"]
hidden = paths["B"]
clerk.call(hidden, 404)
reader.upload(documents, "file.pdf", pdf1, title="Forbidden", expected=403)
clerk.upload(hidden, "file.pdf", pdf1, title="Hidden", expected=404)
clerk.upload(documents, "file.pdf", pdf1, title="CSRF rejected", csrf=False, expected=400)
clerk.upload(documents, "file.pdf", pdf1, title="Missing key", key="", expected=400)
clerk.upload(documents, "file.pdf", pdf1, title="Empty key", key=UUID(int=0), expected=400)
clerk.upload(documents, "file.pdf", b"", title="Empty file", expected=400)
clerk.upload(documents, "file.pdf", pdf1, title="Legacy shared upload key",
             key=UUID("a6510000-0000-4000-8000-000000000001"), expected=409)
clerk.upload(documents, "file.pdf", jpeg, title="Mismatched bytes", expected=415)
clerk.upload(documents, "file.txt", pdf1, title="Unsupported extension", expected=415)
clerk.upload(documents, "file.pdf", pdf1.ljust(25 * 1024 * 1024 + 1, b" "),
             title="Oversize file", expected=413)
clerk.upload(documents, "file.pdf", pdf1.ljust(26 * 1024 * 1024, b" "),
             title="Oversize request", expected=413, origin=os.environ["HAYYIZ_AUTH_TEST_ORIGIN"])


def assert_file(client, version, original, content_type, filename):
    for mode in ("preview", "download"):
        body, headers = client.call(f"{version}/{mode}")
        assert body == original
        assert headers["Content-Type"] == content_type
        assert headers["X-Content-Type-Options"] == "nosniff"
        assert headers["Cache-Control"] == "no-store"
        disposition = headers["Content-Disposition"]
        if mode == "preview":
            assert disposition == "inline"
        else:
            assert disposition.startswith("attachment;") and f"filename={filename}" in disposition


other_session = Client("clerk01")
create_key = uuid4()


def upload_pdf(client):
    return client.upload(documents, "file.pdf", pdf1, key=create_key, title="Stage 09 test document", date="2026-11-30")


with ThreadPoolExecutor(max_workers=2) as pool:
    first, duplicate = pool.map(upload_pdf, (clerk, other_session))
assert first == duplicate and first["versionNo"] == 1
doc = UUID(first["documentId"])
versions = f"{documents}/{doc}/versions"
assert reader.json(f"{versions}/1") == first
assert_file(reader, f"{versions}/1", pdf1, "application/pdf", "file.pdf")
clerk.upload(documents, "file.pdf", pdf2, key=create_key, title=first["title"], date=first["documentDate"], expected=409)
clerk.upload(documents, "file.pdf", pdf1, key=create_key, title="Different title", date=first["documentDate"], expected=409)

second_key = uuid4()
second = clerk.upload(versions, "updated.pdf", pdf2, key=second_key)
assert second["versionNo"] == 2 and second["documentId"] == str(doc)
assert clerk.upload(versions, "updated.pdf", pdf2, key=second_key) == second
clerk.upload(versions, "updated.pdf", pdf1, key=second_key, expected=409)
assert_file(reader, f"{versions}/2", pdf2, "application/pdf", "updated.pdf")
assert_file(reader, f"{versions}/1", pdf1, "application/pdf", "file.pdf")
assert [row["versionNo"] for row in reader.json(versions)] == [2, 1]
assert reader.json(versions + "?page=2&pageSize=1") == [first]
assert [row for row in reader.json(documents) if row["documentId"] == str(doc)] == [second]
reader.call(f"{versions}/99/download", 404)
reader.upload(versions, "file.pdf", pdf2, expected=403)
clerk_other.call(documents, 404)
clerk_other.call(versions, 404)
clerk_other.call(f"{versions}/1/preview", 404)
clerk_other.call(f"{versions}/1/download", 404)
clerk_other.upload(versions, "file.pdf", pdf2, expected=404)
clerk_other.call(f"{hidden}/{doc}/versions/1/download", 404)

with ThreadPoolExecutor(max_workers=2) as pool:
    future_jpeg = pool.submit(clerk.upload, versions, "image.jpeg", jpeg)
    future_png = pool.submit(other_session.upload, versions, "image.png", png)
    jpeg_version = future_jpeg.result()["versionNo"]
    png_version = future_png.result()["versionNo"]
assert {jpeg_version, png_version} == {3, 4}
assert_file(reader, f"{versions}/{jpeg_version}", jpeg, "image/jpeg", "image.jpeg")
assert_file(reader, f"{versions}/{png_version}", png, "image/png", "image.png")


def database(statement):
    output = subprocess.run([
        "docker", "compose", "exec", "-T", "test-db", "psql", "-Atq", "-v", "ON_ERROR_STOP=1",
        "-U", "probe_owner", "-d", DB,
    ], input=statement, text=True, check=True, stdout=subprocess.PIPE)
    return output.stdout.strip()


database("""
CREATE FUNCTION docs.reject_stage09_link() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT FROM docs.documents WHERE document_id=NEW.document_id AND title='Stage 09 link failure') THEN
        RAISE EXCEPTION 'Synthetic link failure' USING ERRCODE='23503';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER reject_stage09_link BEFORE INSERT ON docs.feature_documents FOR EACH ROW
    EXECUTE FUNCTION docs.reject_stage09_link();
""")
counts = """
SELECT (SELECT count(*) FROM docs.documents), (SELECT count(*) FROM docs.feature_documents),
       (SELECT count(*) FROM docs.document_versions);
"""
before = database(counts)
rollback_key = uuid4()
clerk.upload(documents, "file.pdf", pdf1, title="Stage 09 link failure", key=rollback_key, expected=500)
assert database(counts) == before
assert database("SELECT count(*) FROM docs.documents WHERE title='Stage 09 link failure';") == "0"
database("DROP TRIGGER reject_stage09_link ON docs.feature_documents; DROP FUNCTION docs.reject_stage09_link();")
assert clerk.upload(documents, "file.pdf", pdf1, title="Stage 09 link failure", key=rollback_key)["versionNo"] == 1


log = (scratch / "api.log").read_text(encoding="utf-8-sig")
projections = []
for match in re.finditer(r"(SELECT v\.document_id AS .*?)\n\s+WHERE v\.feature_id=", log, re.DOTALL):
    sql = match.group(1)
    if "FROM docs.feature_document_versions" in sql:
        projections.append(sql)
        assert not re.search(r"\bcontent\b|SELECT\s+\*|v\.\*", sql, re.IGNORECASE), sql
        assert '"SizeBytes"' in sql and '"Sha256Hex"' in sql
assert len(projections) >= 3, "Expected actual SQL for list, versions and version metadata."
print("Attachment acceptance passed through the local web proxy, including byte equality, permission checks,")
print("idempotent creation and append, concurrent versions, PDF/JPEG/PNG, limits and link rollback.")
print(f"Checked {len(projections)} executed metadata projections. None selected the bytea column.")
