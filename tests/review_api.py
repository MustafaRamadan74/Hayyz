"""Exercise the review workflow with disposable PostGIS features and account sessions."""
from concurrent.futures import ThreadPoolExecutor
import http.cookiejar
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib.error import HTTPError
from urllib.request import HTTPCookieProcessor, ProxyHandler, Request, build_opener


probe = "--probe" in sys.argv
origin = "http://127.0.0.1:3000" if probe else os.environ["ACUD_PLAYWRIGHT_ORIGIN"]
folder = Path(".local/demo-credentials") if probe else Path(os.environ["ACUD_DEMO_CREDENTIALS_DIR"])
logins = dict(line.split("\t", 1) for line in (folder / "demo-logins.txt").read_text().splitlines())
base = "/review/requests"


class Client:
    def __init__(self, name):
        self.http = build_opener(ProxyHandler({}), HTTPCookieProcessor(http.cookiejar.CookieJar()))
        csrf = self.call("/auth/csrf")["token"]
        self.call("/auth/login", 204, "POST", {"userName": name, "password": logins[name]}, csrf)
        self.csrf = self.call("/auth/csrf")["token"]

    def call(self, path, expected=200, method="GET", body=None, csrf=None):
        headers = {"Content-Type": "application/json", "X-CSRF-Token": csrf or self.csrf} if method != "GET" else {}
        data = json.dumps(body).encode() if body is not None else None
        req = Request(origin + "/api/v1" + path, data, headers, method=method)
        try:
            response = self.http.open(req, timeout=35)
        except HTTPError as error:
            response = error
        with response:
            raw = response.read()
            assert response.code in ((expected,) if isinstance(expected, int) else expected), (
                method, path, expected, response.code, raw[:360])
            return json.loads(raw) if raw else None

    def state(self, request_id):
        return self.call(f"{base}/{request_id}")

    def change(self, request_id, operation, body=None, expected=200):
        return self.call(f"{base}/{request_id}/{operation}", expected, "POST", body)


editor = Client("editor01")
queue = editor.call(base)
assert isinstance(queue, list)
if probe:
    sample = next(request for request in queue if request["status"] == "submitted")
    visible = Client("reviewer01").state(sample["requestId"])
    assert visible["items"][0]["base"]["geometryEwkbHex"]
    Client("clerk01").call(f"{base}/{sample['requestId']}", 404)
    print("Local Compose returned the existing submitted comparison to the reviewer and hid it from the clerk.")
    sys.exit()

database = os.environ["ACUD_AUTH_TEST_DB"]
assert re.fullmatch(r"acud_auth_test_[0-9a-f]{32}", database)


def sql(statement):
    result = subprocess.run(["docker", "compose", "exec", "-T", "test-db", "psql", "-Atq", "-v",
                             "ON_ERROR_STOP=1", "-U", "probe_owner", "-d", database],
                            input=statement, text=True, check=True, stdout=subprocess.PIPE)
    return result.stdout.strip()


reviewer, second_reviewer = Client("reviewer01"), Client("reviewer02")
clerk, hidden = Client("clerk01"), Client("clerk02")
editor2 = Client("editor02")
scope = next(g["scopeId"] for g in editor.call("/me")["grants"] if g["scopeCode"] == "A")
b = next(g["scopeId"] for g in editor2.call("/me")["grants"] if g["scopeCode"] == "B")
a_parcel = editor.call("/features/search?q=MU20")["items"][0]["featureId"]
neighbor = editor.call("/features/search?q=MU21")["items"][0]["featureId"]
b_parcel = next(row["featureId"] for row in editor2.call("/features/search?q=MU20")["items"]
                if row["featureId"] != a_parcel)
geom = "MULTIPOLYGON(((650000 750000,650055 750000,650055 750040,650000 750040,650000 750000)))"


def card(client, feature):
    return client.call(f"/features/{feature}")


def item(feature, project):
    return {"layerId": "cp_parcel", "featureId": feature, "baseVersion": card(editor, feature)["version"],
            "operation": "update", "attributes": {"project_name": project}}


def draft(*items, client=editor, target_scope=scope, status=201):
    return client.call(base, status, "POST", {"scopeId": target_scope, "items": items})


def submit(request):
    return editor.change(request["requestId"], "submit", {"revision": request["revision"]})


initial = card(clerk, a_parcel)
original_sheets = clerk.call(f"/features/{a_parcel}/sheets")
assert original_sheets
changes = item(a_parcel, "Stage 10 draft")
changes.update(geometryWkt=geom, srid=22992, sheetRowIds=[])
test = draft(changes)
key = test["requestId"]
assert test["status"] == "draft" and test["revision"] == 1
assert reviewer.state(key)["items"][0]["proposed"]["attributes"]["project_name"] == "Stage 10 draft"
assert any(r["requestId"] == key for r in reviewer.call(base))
for client in (clerk, hidden, editor2):
    client.call(f"{base}/{key}", 404)
assert card(clerk, a_parcel) == initial and clerk.call(f"/features/{a_parcel}/sheets") == original_sheets
editor.call(base, 403, "POST", {"scopeId": scope, "items": [dict(changes, featureId=b_parcel)]})
draft(changes, client=clerk, status=403)
draft(changes, target_scope=b, status=403)
draft(dict(changes, attributes={"OBJECTID": 97}), status=400)
draft(dict(changes, attributes={"project_name": {"wrong": "type"}}), status=400)
draft(dict(changes, srid=4326), status=400)
draft(dict(changes, geometryWkt="POLYGON((0 0,1 1,0 1,1 0,0 0))"), status=400)

changes["attributes"]["project_name"] = "Stage 10 revised draft"
test = editor.call(f"{base}/{key}", 200, "PUT", {"revision": 1, "items": [changes]})
assert test["revision"] == 2
editor.call(f"{base}/{key}", 409, "PUT", {"revision": 1, "items": [changes]})
assert submit(test)["status"] == "submitted"
editor.call(f"{base}/{key}", 409, "PUT", {"revision": 2, "items": [changes]})
comparison = reviewer.state(key)["items"][0]
assert comparison["base"]["sheetRowIds"] and comparison["proposed"]["sheetRowIds"] == []
assert comparison["base"]["attributes"]["project_name"] == initial["attributes"]["project_name"]
assert comparison["base"]["geometryEwkbHex"] == initial["ewkbHex"]
assert comparison["proposed"]["geometryEwkbHex"] != initial["ewkbHex"]

# Give this proposer both roles and the matching review grant. Self-approval must still fail.
editor_id = editor.call("/me")["id"]
admin = Client("sysadmin01")
admin.call(f"/admin/users/{editor_id}/roles", 204, "PUT", {"roles": ["GIS Editor", "GIS Reviewer"]})
admin.call(f"/admin/grants/{editor_id}/cp_parcel/{scope}/Review", 204, "PUT")
editor.change(key, "approve", expected=403)
reviewer.change(key, "reject", {"reason": " "}, 400)
rejected = reviewer.change(key, "reject", {"reason": "Verify boundary with the source survey."})
assert rejected["status"] == "rejected" and rejected["decisionReason"] == "Verify boundary with the source survey."
assert card(clerk, a_parcel) == initial
new = editor.change(key, "revise", expected=201)
assert new["supersedesRequestId"] == key and new["status"] == "draft" and new["requestId"] != key
assert reviewer.state(key)["decisionReason"] == rejected["decisionReason"]
submit(new)

with ThreadPoolExecutor(max_workers=2) as pool:
    outcomes = [pool.submit(who.change, new["requestId"], "approve", None, (200, 409))
                for who in (reviewer, second_reviewer)]
    results = [result.result() for result in outcomes]
assert sum(result.get("status") == "approved" for result in results) == 1, results
assert sum(result.get("status") == 409 for result in results) == 1, results
approved = reviewer.state(new["requestId"])
winner = reviewer if approved["reviewerId"] == reviewer.call("/me")["id"] else second_reviewer
assert winner.change(new["requestId"], "approve")["status"] == "approved"
current = card(clerk, a_parcel)
assert current["version"] == initial["version"] + 1 and current["ewkbHex"] == comparison["proposed"]["geometryEwkbHex"]
assert current["attributes"]["project_name"] == "Stage 10 revised draft"
assert current["attributes"]["Shape_Area"] == 2200 and current["attributes"]["Shape_Length"] == 190
assert clerk.call(f"/features/{a_parcel}/sheets") == []

# One stale feature must keep every other member of the submitted batch unchanged.
before_neighbor = card(clerk, neighbor)
batch = draft(item(a_parcel, "Stale batch A"), item(neighbor, "Stale batch sibling"))
single = draft(item(a_parcel, "Latest published"))
submit(batch)
submit(single)
assert reviewer.change(single["requestId"], "approve")["status"] == "approved"
conflict = reviewer.change(batch["requestId"], "approve", expected=409)
stale = [changed["featureId"] for changed in conflict["current"]["items"] if changed["stale"]]
assert stale == [a_parcel]
assert reviewer.state(batch["requestId"])["status"] == "submitted"
assert card(clerk, a_parcel)["attributes"]["project_name"] == "Latest published"
assert card(clerk, neighbor) == before_neighbor

# A fresh two-feature submission advances both versions and attaches a layer-matched sheet row.
previous_a = card(clerk, a_parcel)
shared = dict(item(a_parcel, "Approved group A"), sheetRowIds=["a6210000-0000-4000-8000-000000000002"])
fresh = draft(shared, item(neighbor, "Approved group sibling"))
submit(fresh)
assert reviewer.change(fresh["requestId"], "approve")["status"] == "approved"
assert card(clerk, a_parcel)["version"] == previous_a["version"] + 1
assert card(clerk, neighbor)["version"] == before_neighbor["version"] + 1
assert [row["sourceRowKey"] for row in clerk.call(f"/features/{a_parcel}/sheets")] == ["row-2"]

# A create proposal uses the same publication path and enters the requested scope on approval.
creation = draft({"layerId": "cp_parcel", "operation": "create", "attributes": {"parcel_number": "STAGE10-CREATED"},
                  "geometryWkt": geom, "srid": 22992})
assert clerk.call("/features/search?q=STAGE10-CREATED")["total"] == 0
submit(creation)
created = reviewer.change(creation["requestId"], "approve")["items"][0]["publishedFeatureId"]
assert card(clerk, created)["version"] == 1
hidden.call(f"/features/{created}", 404)
archive = dict(item(created, ""), operation="archive", attributes={})
archival = draft(archive)
submit(archival)
assert reviewer.change(archival["requestId"], "approve")["status"] == "submitted"
Client("sysadmin01").call(f"/admin/removals/{archival['requestId']}/decision", 204, "POST",
                         {"approve": True, "reason": "Approve the disposable archive fixture"})
assert reviewer.change(archival["requestId"], "approve")["status"] == "approved"
clerk.call(f"/features/{created}", 404)

assert sql(f"""SELECT count(*) FROM audit.events
WHERE entity='review.change_requests' AND after_values->>'request_id'='{new["requestId"]}'
AND after_values->>'status'='approved' AND actor_id='{approved["reviewerId"]}';""") == "1"
assert sql(f"""SELECT count(*) FROM audit.events
WHERE entity='review.change_requests' AND after_values->>'request_id'='{key}'
AND after_values->>'decision_reason'='Verify boundary with the source survey.';""") == "1"
print("Review workflow passed: visibility, draft revisions, snapshots, rejection history, self-review denial,")
print("concurrent review, whole-batch rollback, creation, archiving and audit attribution.")
