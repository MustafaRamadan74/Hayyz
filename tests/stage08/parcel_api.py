"""Exercise scoped search, exports and sheet review against disposable fixtures."""
import csv
import http.cookiejar
import io
import json
import os
from pathlib import Path
import re
import subprocess
import urllib.error
import urllib.request
from uuid import uuid4


ORIGIN = os.environ["HAYYIZ_EXPORT_TEST_ORIGIN"]
DB = os.environ["HAYYIZ_AUTH_TEST_DB"]
assert re.fullmatch(r"hayyiz_auth_test_[0-9a-f]{32}", DB)
credentials = Path(os.environ["HAYYIZ_DEMO_CREDENTIALS_DIR"]) / "demo-logins.txt"
logins = dict(line.split("\t", 1) for line in credentials.read_text().splitlines())


def as_database_owner(statement):
    subprocess.run(
        ["docker", "compose", "exec", "-T", "test-db", "psql", "-v", "ON_ERROR_STOP=1", "-q", "-U", "probe_owner", "-d", DB],
        input=statement, text=True, encoding="utf-8", check=True,
    )


# The disposable demo database is seeded independently of the Stage 02 reference loader.
baseline = json.loads(Path("src/Hayyiz.Data/Schema/baseline-v1.json").read_text(encoding="utf-8-sig"))
for domain in ("primary_use", "secondary_use"):
    records = io.StringIO(newline="")
    csv.writer(records, lineterminator="\n").writerows(baseline["coded_domains"][domain]["values"])
    as_database_owner(f"COPY ref.{domain} (code,label) FROM STDIN WITH (FORMAT csv, ENCODING 'UTF8');\n"
                      + records.getvalue() + "\\.\n")


class Client:
    def __init__(self, name):
        self.http = urllib.request.build_opener(
            urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        token = self.json("/auth/csrf")["token"]
        self.call("/auth/login", 204, "POST", json.dumps({"userName": name, "password": logins[name]}).encode(),
                  {"Content-Type": "application/json", "X-CSRF-Token": token})

    def call(self, path, expected=200, method="GET", body=None, headers=None):
        request = urllib.request.Request(ORIGIN + "/api/v1" + path, method=method, data=body, headers=headers or {})
        try:
            response = self.http.open(request, timeout=28)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            data = response.read()
            assert response.code == expected, (method, path, expected, response.code, data[:240])
            return data, response.headers

    def json(self, path):
        return json.loads(self.call(path)[0])

    def stage(self, filename, scope, expected=201):
        file = Path("src/Hayyiz.Seed/Samples") / filename
        key = str(uuid4())
        fields = {"LayerId": "cp_parcel", "ScopeId": scope, "SourceKey": "legacy_sheet_id", "CandidateField": "ID_sheets"}
        parts = []
        for name, value in fields.items():
            parts.append(f'--{key}\r\nContent-Disposition: form-data; name="{name}"\r\n\r\n{value}\r\n'.encode())
        parts.append(f'--{key}\r\nContent-Disposition: form-data; name="File"; filename="{filename}"\r\n'
                     'Content-Type: application/octet-stream\r\n\r\n'.encode())
        parts.extend([file.read_bytes(), f"\r\n--{key}--\r\n".encode()])
        csrf = self.json("/auth/csrf")["token"]
        raw, _ = self.call("/sheets/staging", expected, "POST", b"".join(parts),
                           {"Content-Type": f"multipart/form-data; boundary={key}", "X-CSRF-Token": csrf})
        return json.loads(raw)["importId"] if expected == 201 else None


clerk, editor, reviewer = Client("clerk01"), Client("editor02"), Client("reviewer01")
for spelling in ("MU20", "MU-20", "MU%2020"):
    limited = clerk.json("/features/search?q=" + spelling)
    expanded = editor.json("/features/search?q=" + spelling + "&pageSize=1")
    assert limited["total"] == 1 and len(limited["items"]) == 1
    assert expanded["total"] == 2 and len(expanded["items"]) == 1
all_hits = editor.json("/features/search?q=MU20")["items"]
feature_a = next(row["featureId"] for row in all_hits if row["district"].endswith("A"))
feature_b = next(row["featureId"] for row in all_hits if row["district"].endswith("B"))
page = editor.json("/features/search?q=MU20&page=4")
assert page["total"] == 2 and page["items"] == []
bbox = editor.json("/layers/cp_parcel/features?bbox=649999,749999,650059,750039")
assert bbox["srid"] == 22992 and {row["featureId"] for row in bbox["items"]} == {feature_a}
assert editor.json("/layers/cp_parcel/features?bbox=650999,750999,651059,751039")["items"][0]["featureId"] == feature_b
assert clerk.json("/layers/cp_parcel/features?bbox=650999,750999,651059,751039")["items"] == []
assert len(clerk.json("/layers")) == 5
dictionary = clerk.json("/layers/cp_parcel/dictionary")
assert len(dictionary["fields"]) == 59 and len(dictionary["domains"]) == 449

card = clerk.json(f"/features/{feature_a}")
assert card["label"] == "MU 20" and card["attributes"]["ID_sheets"] == "DEMO-A" and card["ewkbHex"]
assert card["srid"] == 22992 and card["geometry"]["type"] == "MultiPolygon"
assert len(clerk.json(f"/features/{feature_a}/sheets")) == 1
clerk.call(f"/features/{feature_b}", 404)
clerk.call(f"/features/{feature_b}/sheets", 404)
clerk.call(f"/exports?featureId={feature_b}&format=csv", 404)
reviewer.call(f"/exports?featureId={feature_a}&format=csv", 403)

csv_bytes, _ = clerk.call(f"/exports?featureId={feature_a}&format=csv")
values = next(csv.DictReader(io.StringIO(csv_bytes.decode("utf-8-sig"))))
assert values["parcel_number"] == "MU 20" and values["project"] == "District A قطعة MU 20"
data = clerk.json(f"/exports?featureId={feature_a}&format=geojson")
assert "crs" not in data and "crs" not in data["geometry"] and data["properties"] == values
x, y = data["geometry"]["coordinates"][0][0][0]
assert 28 < x < 34 and 27 < y < 33, (x, y)
pdf, headers = clerk.call(f"/exports?featureId={feature_a}&format=pdf")
assert headers["Content-Type"] == "application/pdf" and pdf.startswith(b"%PDF-")
artifacts = Path(".local/stage08-review")
artifacts.mkdir(exist_ok=True)
(artifacts / "parcel.pdf").write_bytes(pdf)
(artifacts / "parcel.csv").write_bytes(csv_bytes)
(artifacts / "parcel.geojson").write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")

assert re.fullmatch(r"[0-9a-f-]{36}", feature_a)
as_database_owner(f"UPDATE gis.cp_parcel SET project_name='  =1+1' WHERE feature_id='{feature_a}';")
attempt, _ = clerk.call(f"/exports?featureId={feature_a}&format=csv")
assert next(csv.DictReader(io.StringIO(attempt.decode("utf-8-sig"))))["project"] == "'  =1+1"

scopes = {grant["scopeCode"]: grant["scopeId"] for grant in editor.json("/me")["grants"]}
for file in ("allocation.csv", "allocation.xlsx"):
    job = editor.stage(file, scopes["A"])
    result = editor.json(f"/sheets/staging/{job}")
    assert result["import"]["total"] == 3
    assert [row["candidateCount"] for row in result["rows"]] == [2, 2, 0]
    assert result["rows"][0]["values"]["note"] == "قطعة تجريبية"
    clerk.call(f"/sheets/staging/{job}", 404)
job = editor.stage("allocation.xlsx", scopes["B"])
assert all(row["candidateCount"] == 0 for row in editor.json(f"/sheets/staging/{job}")["rows"])
clerk.stage("allocation.csv", scopes["A"], expected=403)
print("Scoped search/counts/cards/BBOX/sheets, CSV protection, WGS84 GeoJSON, Chromium PDF and CSV/XLSX staging passed.")
