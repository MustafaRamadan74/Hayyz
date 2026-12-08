"""Exercise official intake, the persisted queue and scoped decisions through the local web proxy."""

from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
from http.cookiejar import CookieJar
from io import BytesIO
import json
import os
from pathlib import Path
from time import monotonic, sleep
from urllib.error import HTTPError
from urllib.request import HTTPCookieProcessor, ProxyHandler, Request, build_opener
from uuid import uuid4
from zipfile import ZipFile

origin = os.environ["ACUD_PLAYWRIGHT_ORIGIN"] + "/api/v1"
scratch = Path(os.environ["ACUD_DEMO_CREDENTIALS_DIR"])
logins = dict(line.split("\t", 1) for line in (scratch / "demo-logins.txt").read_text().splitlines())
share = Path(os.environ["ACUD_TEST_MIRROR_ROOT"])
samples = Path("src/ACUD.Seed/Samples")


class Session:
    def __init__(self, user):
        self.browser = build_opener(ProxyHandler({}), HTTPCookieProcessor(CookieJar()))
        self.csrf = self.get("/auth/csrf")["token"]
        self.post("/auth/login", {"userName": user, "password": logins[user]}, 204)
        self.csrf = self.get("/auth/csrf")["token"]

    def request(self, path, status, method="GET", data=None, headers=None):
        try:
            response = self.browser.open(Request(origin + path, data=data, headers=headers or {}, method=method), timeout=20)
        except HTTPError as error:
            response = error
        with response:
            payload = response.read()
            assert response.status in (status if isinstance(status, tuple) else (status,)), (
                path, status, response.status, payload[:500])
            return payload

    def get(self, path):
        return json.loads(self.request(path, 200))

    def post(self, path, data, status):
        return self.request(path, status, "POST", json.dumps(data).encode(),
                            {"Content-Type": "application/json", "X-CSRF-Token": self.csrf})

    def upload(self, path, name, content, fields, key=None, status=201):
        boundary = str(uuid4())
        parts = [f'--{boundary}\r\nContent-Disposition: form-data; name="{field}"\r\n\r\n{value}\r\n'.encode()
                 for field, value in fields.items()]
        parts.extend([f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\n'
                      'Content-Type: application/octet-stream\r\n\r\n'.encode(),
                      content, f"\r\n--{boundary}--\r\n".encode()])
        return json.loads(self.request(path, status, "POST", b"".join(parts), {
            "Content-Type": "multipart/form-data; boundary=" + boundary,
            "Idempotency-Key": str(key or uuid4()),
            "X-CSRF-Token": self.csrf
        }))


def verify_mirror(session, ticket, payload, version=1):
    expires = monotonic() + 20
    while True:
        detail = session.get("/tickets/" + ticket)
        source = next(row for row in detail["sources"] if row["versionNo"] == version)
        if source["mirrorStatus"] == "Verified":
            break
        assert monotonic() < expires, (ticket, source)
        sleep(0.4)
    path = share / source["relativePath"]
    assert path.read_bytes() == payload
    assert source["sha256Hex"] == sha256(payload).hexdigest()
    source_url = f"/tickets/{ticket}/sources/{source['documentId']}/versions/{version}"
    assert session.request(source_url + "/download", 200) == payload
    with ZipFile(BytesIO(session.request(source_url + "/zip", 200))) as archive:
        assert archive.namelist() == ["ACUD-Downloads/" + source["relativePath"]]
        assert archive.read(archive.namelist()[0]) == payload
    return source_url


clerk, editor, other_editor, reviewer, board = map(Session, ("clerk01", "editor01", "editor02", "reviewer01", "board01"))
planning = Session("planning01")
parcel = clerk.get("/features/search?q=MU20")["items"][0]
feature = parcel["featureId"]
scope = "a6100000-0000-4000-8000-000000000001"
pdf = (samples / "allocation.pdf").read_bytes()
workbook = (samples / "allocation.xlsx").read_bytes()
cad = (samples / "survey.dxf").read_bytes()
document_path = f"/features/{feature}/documents"
upload_key = uuid4()
metadata = clerk.upload(document_path, "allocation.xlsx", workbook, {"title": "Operational workbook", "reason": "Verify intake"}, upload_key)
ticket = metadata["ticketId"]
assert clerk.upload(document_path, "allocation.xlsx", workbook,
                    {"title": "Operational workbook", "reason": "Verify intake"}, upload_key)["ticketId"] == ticket
clerk.upload(document_path, "allocation.xlsx", workbook, {"title": "Another title", "reason": "Verify intake"}, upload_key, 409)
assert board.get(document_path) == []
clerk.upload(document_path, "invalid.xlsx", pdf, {"title": "Invalid workbook"}, status=415)
route = verify_mirror(clerk, ticket, workbook)
board.request(route + "/zip", 404)

def attempt(session, expected):
    return session.post("/tickets/" + ticket + "/claim", {}, expected)

attempt(editor, 204)
attempt(other_editor, 409)
detail = editor.get("/tickets/" + ticket)
assert detail["ticket"]["assignedTo"] == "editor01"
editor.post("/tickets/" + ticket + "/submit-document", {
    "revision": detail["ticket"]["revision"], "documentId": metadata["documentId"],
    "versionNo": 1, "reason": "Document-only acceptance"
}, 204)
submitted = reviewer.get("/tickets/" + ticket)
reviewer.post("/tickets/" + ticket + "/decide-document",
              {"revision": submitted["ticket"]["revision"], "approve": True}, 204)
assert clerk.get("/tickets/" + ticket)["ticket"]["status"] == "Approved"
assert board.get(document_path)[0]["documentId"] == metadata["documentId"]

marker = share / ".acud-root"
backup = share / ".paused-root"
marker.rename(backup)
try:
    drawing = planning.upload("/planning/sources", "survey.dxf", cad,
                              {"title": "CAD intake", "reason": "Planning test",
                               "layerId": "cp_parcel", "scopeId": scope, "featureIds": feature})
    cad_ticket = drawing["ticketId"]
    latest = planning.get("/tickets/" + cad_ticket)["sources"][0]
    assert latest["mirrorStatus"] in ("Pending", "Retrying")
    stored = f"/tickets/{cad_ticket}/sources/{drawing['documentId']}/versions/1/download"
    assert planning.request(stored, 200) == cad
    board.request(stored, 404)
finally:
    backup.rename(marker)
verify_mirror(editor, cad_ticket, cad)

update_path = "/planning/sources/" + drawing["documentId"] + "/versions"
payload = {"reason": "Updated planning drawing", "layerId": "cp_parcel", "scopeId": scope,
           "featureIds": feature, "expectedVersion": 1}
updated = planning.upload(update_path, "survey-updated.dxf", cad, payload)
assert updated["ticketId"] == cad_ticket and updated["versionNo"] == 2
planning.upload(update_path, "survey-third.dxf", cad, payload, status=409)
verify_mirror(editor, cad_ticket, cad, version=2)
print("Official XLSX and DXF intake, exact downloads and ZIP, deduplication, scope checks, document decision,")
print("validated mirror hashes, recovery after a missing root, and version conflicts passed.")

def json_request(session, path, status, payload, method="POST"):
    data = session.request(path, status, method, json.dumps(payload).encode(), {
        "Content-Type": "application/json", "X-CSRF-Token": session.csrf,
    })
    return json.loads(data) if data else None

reviews = "/review/requests"
card = editor.get("/features/" + feature)
editor.post("/tickets/" + cad_ticket + "/claim", {}, 204)
cad_plan = {"layerId": "cp_parcel", "scopeId": scope, "srid": 22992, "operation": "attributes",
            "sources": [{"featureId": feature, "baseVersion": card["version"]}],
            "attributes": {"project_name": "Linked CAD proposal"}}
cad_draft_path = f"/spatial/drafts?ticketId={cad_ticket}&sourceDocument={drawing['documentId']}&sourceVersion="
json_request(editor, cad_draft_path + "1", 409, cad_plan)
alignment = {"documentId": drawing["documentId"], "versionNo": 2, "method": "local", "units": "m",
             "cadPoints": [650000,750000,650060,750000], "gridPoints": [650000,750000,650060,750000],
             "layers": ["DEMO_BOUNDARY"]}
cad_plan["cadAlignment"] = alignment
cad_draft = json_request(editor, cad_draft_path + "2", 201, cad_plan)
assert cad_draft["ticketId"] == cad_ticket
cad_evidence = editor.get(reviews + "/" + cad_draft["requestId"] + "/evidence")
assert cad_evidence["officialSources"][0]["versionNo"] == 2
loaded_again = Session("editor01").get(reviews + "/" + cad_draft["requestId"])
assert loaded_again["spatialDecision"]["details"]["command"]["cadAlignment"]["gridPoints"] == alignment["gridPoints"]
if os.environ.get("ACUD_TEST_STORED_CAD") == "1":
    preview_path = f"/tickets/{cad_ticket}/sources/{drawing['documentId']}/versions/2/cad-preview"
    preview = json_request(editor,preview_path,200,{})
    assert preview["format"]=="ASCII DXF" and any(layer["name"]=="DEMO_BOUNDARY" for layer in preview["layers"])
    board.post(preview_path,{},404)
    print("Decoded the pinned, stored CAD version through the local GDAL service.")
item = {"featureId": feature, "layerId": "cp_parcel", "baseVersion": card["version"], "operation": "update",
        "attributes": {"project_name": "Initial saved operation"}}
draft = json_request(editor, reviews, 201, {"scopeId": scope, "items": [item]})
draft_url = reviews + "/" + draft["requestId"]
second = json_request(editor, draft_url, 200, {
    "revision": draft["revision"], "items": [dict(item, attributes={"project_name": "Second saved operation"})]
}, "PUT")
assert second["canUndo"]
other_device = Session("editor01")
assert other_device.get(draft_url)["canUndo"]
undone = json_request(other_device, draft_url + "/undo", 200, {"revision": second["revision"]})
assert undone["canRedo"] and "Initial saved operation" in json.dumps(undone["items"])
editor.post(draft_url + "/redo", {"revision": second["revision"]}, 409)
redone = json_request(other_device, draft_url + "/redo", 200, {"revision": undone["revision"]})
assert "Second saved operation" in json.dumps(redone["items"])

admin = Session("sysadmin01")
legacy = admin.get("/storage/legacy-backfill?rootId=local-development")
assert legacy["versions"] == 5 and legacy["bytes"] > 0
assert json_request(admin, "/storage/legacy-backfill", 200,
                    {"rootId": "local-development", "confirm": True})["enqueued"] == legacy["versions"]
assert admin.get("/storage/legacy-backfill?rootId=local-development") == {"versions": 0, "bytes": 0}
assert clerk.get(document_path)[0]["documentId"] == metadata["documentId"]

archive_parcel = editor.get("/features/search?q=MU22")["items"][0]["featureId"]
archive_card = editor.get("/features/" + archive_parcel)
removal = json_request(editor, reviews, 201, {"scopeId": scope, "items": [{
    "featureId": archive_parcel, "layerId": "cp_parcel", "baseVersion": archive_card["version"],
    "operation": "archive", "attributes": {},
}]})
removed_url = reviews + "/" + removal["requestId"]
json_request(editor, removed_url + "/submit", 200, {"revision": removal["revision"]})
assert json_request(reviewer, removed_url + "/approve", 200, {})["status"] == "submitted"
assert editor.get("/features/" + archive_parcel)["version"] == archive_card["version"]
admin_route = "/admin/removals/" + removal["requestId"]
editor.post(admin_route + "/decision", {"approve": True, "reason": "Outside role"}, 404)
admin.post(admin_route + "/decision", {"approve": True, "reason": "Approved fixture removal"}, 204)
assert json_request(reviewer, removed_url + "/approve", 200, {})["status"] == "approved"
editor.request("/features/" + archive_parcel, 404)
admin.post(admin_route + "/restore", {"reason": "Restore the fixture"}, 204)
assert editor.get("/features/" + archive_parcel)["version"] == archive_card["version"] + 2

layout = json_request(editor, "/layouts", 201, {"featureId": feature, "scopeId": scope, "title": "Parcel layout"})
layout_path = "/layouts/" + layout["layoutId"]
board.request(layout_path, 404)
editor.post(layout_path + "/publish", {"confirm": True, "version": 1}, 409)
reviewer.post(layout_path + "/publish", {"confirm": True, "version": 1}, 204)
assert board.get(layout_path)["version"] == 1
layout = json_request(editor, layout_path, 200, {"featureId": feature, "scopeId": scope,
    "title": "Revised draft layout", "expectedVersion": 1}, "PUT")
assert layout["version"] == 2 and board.get(layout_path)["version"] == 1
ambiguous = json_request(other_editor, "/assistant/ask", 200, {"parcel": "MU20", "question": "What is the allocation?"})
assert ambiguous["status"] == "ChooseParcel" and len(ambiguous["matches"]) == 2
isolated = json_request(editor, "/assistant/ask", 200, {"parcel": "MU20", "question": "What is the allocation?"})
assert isolated["status"] == "NeedsConfiguration" and isolated["sources"][0]["featureId"] == feature
print("Saved undo and redo, version conflict, removal gates and restore, layout publication, and scoped evidence passed.")

# Mirror conflict is simulated on the verifier's own destination. The worker must never replace it.
marker.rename(backup)
try:
    conflict_upload = clerk.upload(document_path, "allocation.xlsx", workbook, {
        "title": "Mirror conflict fixture", "reason": "Verify that a conflicting file is retained"
    })
    conflict_ticket = conflict_upload["ticketId"]
    relative = clerk.get("/tickets/" + conflict_ticket)["sources"][0]["relativePath"]
    conflicting_path = (share / relative).resolve()
    assert conflicting_path.is_relative_to(share.resolve())
    conflicting_path.parent.mkdir(parents=True, exist_ok=True)
    conflicting_path.write_bytes(b"Intentionally distinct test content")
finally:
    backup.rename(marker)
deadline = monotonic() + 20
while clerk.get("/tickets/" + conflict_ticket)["sources"][0]["mirrorStatus"] != "Conflict":
    assert monotonic() < deadline
    sleep(0.4)
assert conflicting_path.read_bytes() == b"Intentionally distinct test content"
assert any(row["ticketId"]==conflict_ticket and row["status"]=="Conflict" for row in admin.get("/storage/copy-issues"))

versions = document_path + "/" + conflict_upload["documentId"] + "/versions"
concurrent_fields = {"expectedVersion": 1, "reason": "Concurrent version fixture"}
clerk_again = Session("clerk01")

def racing_upload(client, filename):
    return client.upload(versions, filename, workbook, concurrent_fields, status=(201,409))

with ThreadPoolExecutor(max_workers=2) as pool:
    futures = [pool.submit(racing_upload,clerk,"first.xlsx"),pool.submit(racing_upload,clerk_again,"second.xlsx")]
    outcomes = [future.result() for future in futures]
assert [result.get("versionNo") for result in outcomes].count(2) == 1
assert [result.get("status") for result in outcomes].count(409) == 1
assert metadata["documentId"] != conflict_upload["documentId"]

cad_path = "/tickets/" + cad_ticket
notice = next(row for row in Session("editor02").get("/work/notifications") if row["ticketId"]==cad_ticket)
assert notice["readAt"] is None
other_editor.post(f"/work/notifications/{notice['eventId']}/read",{},204)
assert next(row for row in other_editor.get("/work/notifications") if row["eventId"]==notice["eventId"])["readAt"]
editor.post(cad_path + "/discussion",{"body":"Confirm the drawing boundary","clarification":True},204)
assert any(row["action"]=="ClarificationRequested" for row in planning.get(cad_path)["events"])
assert not any(row["action"]=="ClarificationRequested" for row in other_editor.get(cad_path)["events"])

queue_row = next(row for row in admin.get("/tickets/assignment-queue") if row["ticketId"]==cad_ticket)
other_id = next(person["id"] for person in queue_row["eligibleEditors"] if person["name"]=="editor02")
assert not other_editor.get("/tickets/assignment-queue")
admin.post(cad_path + "/assignment",{"revision":queue_row["revision"],"editorId":other_id,
                                    "reason":"Transfer CAD to another scoped editor"},204)
assert other_editor.get(cad_path)["ticket"]["assignedTo"]=="editor02"
transferred = json_request(other_editor,cad_draft_path + "2",201,cad_plan)
assert transferred["ticketId"]==cad_ticket and transferred["requestId"]!=cad_draft["requestId"]
admin.request(f"/admin/grants/{other_id}/cp_parcel/{scope}/ClaimTask",204,"DELETE",
              headers={"X-CSRF-Token":admin.csrf})
assert planning.get(cad_path)["ticket"]["assignedTo"] is None
assert any(row["action"]=="TaskReleased" for row in planning.get(cad_path)["events"])
editor_id = editor.get("/me")["id"]
admin.request(f"/admin/grants/{editor_id}/cp_parcel/{scope}/ClaimTask",204,"DELETE",
              headers={"X-CSRF-Token":admin.csrf})
assert next(row for row in admin.get("/tickets/assignment-queue") if row["ticketId"]==cad_ticket)["eligibleEditors"]==[]
print("Preserved a conflicting mirror, serialized concurrent expected-version updates, and verified offline work notifications,")
print("scoped discussion, administrative transfer, grant-based requeue and empty-team escalation.")

document_request = f"/document-removals/documents/{metadata['documentId']}"
removal = json_request(clerk,document_request,201,{"versionNo":1,"expectedVersion":1,"reason":"Archive this verified workbook"})
removal_path = "/document-removals/" + removal["removalId"]
assert clerk.request(route + "/download",200)==workbook
board.post(document_request,{"versionNo":1,"expectedVersion":1,"reason":"Outside upload rights"},404)
clerk.post(removal_path + "/decision",{"approve":True,"reason":"Cannot decide the same request"},404)
admin.post(removal_path + "/decision",{"approve":True,"reason":"Authorize the workbook archive"},204)
clerk.request(route + "/download",404)
board.request(document_path + f"/{metadata['documentId']}/versions/1/download",404)
row = next(item for item in admin.get("/document-removals/queue") if item["removalId"]==removal["removalId"])
assert row["externalStatus"]=="RestrictionPending"
admin.post(removal_path + "/restore",{"reason":"Restore the unchanged workbook"},204)
assert clerk.request(route + "/download",200)==workbook

cad_request = f"/document-removals/documents/{drawing['documentId']}"
alternate = json_request(planning,cad_request,201,{"versionNo":1,"expectedVersion":2,"reason":"Remove the older CAD version"})
admin.post("/document-removals/" + alternate["removalId"] + "/decision",{"approve":True,"reason":"Archive one CAD version"},204)
planning.request(stored,404)
assert planning.get(cad_path)["sources"][0]["versionNo"]==2
print("Document and CAD archives required a separate administrator; restored originals retained their bytes.")
