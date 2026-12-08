"""Exercise PostGIS spatial editing, scope and atomic approval on disposable fixtures."""
import http.cookiejar
import json
import math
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
passwords = dict(line.split("\t", 1) for line in (folder / "demo-logins.txt").read_text().splitlines())


class Client:
    def __init__(self, name):
        self.http = build_opener(ProxyHandler({}), HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.csrf = self.call("/auth/csrf")["token"]
        self.call("/auth/login", 204, {"userName": name, "password": passwords[name]})
        self.csrf = self.call("/auth/csrf")["token"]

    def call(self, path, status=200, data=None, method=None, raw=False):
        method = method or ("POST" if data is not None else "GET")
        req = Request(origin + "/api/v1" + path, json.dumps(data).encode() if data is not None else None,
                      {"Content-Type": "application/json", "X-CSRF-Token": self.csrf} if method != "GET" else {},
                      method=method)
        try:
            response = self.http.open(req, timeout=35)
        except HTTPError as error:
            response = error
        with response:
            body = response.read()
            assert response.status == status, (path, status, response.status, body[:400])
            return body if raw else json.loads(body) if body else None


editor = Client("editor01")
scope = next(grant["scopeId"] for grant in editor.call("/me")["grants"] if grant["scopeCode"] == "A")
layer = "cp_parcel"


def card(client, feature, status=200):
    return client.call(f"/features/{feature}", status)


def find(label):
    return editor.call("/features/search?q=" + label)["items"][0]["featureId"]


def source(feature, version=None):
    return {"featureId": feature, "baseVersion": version if version is not None else card(editor, feature)["version"]}


def command(operation, *features, **options):
    return {"layerId": layer, "scopeId": scope, "srid": 22992, "operation": operation,
            "sources": list(features), **options}


def preview(payload, status=200):
    return editor.call("/spatial/preview", status, payload)


def draft(payload, status=201):
    return editor.call("/spatial/drafts", status, payload)


parcel = find("MU20")
first = source(parcel)
move = command("move", first, deltaX=5, deltaY=0)
result = preview(move)
assert result["beforeAreaSquareMetres"] == result["afterAreaSquareMetres"] == 2400
assert result["results"][0]["featureId"] == parcel
assert result["results"][0]["geometry"]["coordinates"][0][0][0][0] == 650005
if probe:
    print("Local spatial preview translated the approved demonstration parcel by 5 m without changing its 2400 m² area.")
    sys.exit()

db = os.environ["ACUD_AUTH_TEST_DB"]
assert re.fullmatch(r"acud_auth_test_[0-9a-f]{32}", db)


def sql(statement):
    response = subprocess.run(["docker", "compose", "exec", "-T", "test-db", "psql", "-Atq", "-v",
                               "ON_ERROR_STOP=1", "-U", "probe_owner", "-d", db],
                              input=statement, text=True, check=True, stdout=subprocess.PIPE)
    return response.stdout.strip()


clerk, reviewer = Client("clerk01"), Client("reviewer01")
administrator = Client("sysadmin01")
review = "/review/requests"
neighbor = find("MU21")
courtyard = find("MU24")
east = next(row["featureId"] for row in Client("editor02").call("/features/search?q=MU20")["items"]
            if row["featureId"] != parcel)


def submit(request):
    return editor.call(f"{review}/{request['requestId']}/submit", 200, {"revision": request["revision"]})


def approve(request, status=200):
    if status == 200 and any(item["operation"] == "archive" for item in request["items"]):
        pending = reviewer.call(f"{review}/{request['requestId']}/approve", 200, method="POST")
        assert pending["status"] == "submitted"
        administrator.call(f"/admin/removals/{request['requestId']}/decision", 204,
                           {"approve": True, "reason": "Approve removal for spatial fixtures"})
    return reviewer.call(f"{review}/{request['requestId']}/approve", status, method="POST")


def publish(payload):
    request = draft(payload)
    submit(request)
    return approve(request)


def check_message(result, code):
    assert any(message["code"] == code for message in result["messages"]), result


original = card(clerk, parcel)
assert card(clerk, parcel) == original
preview(command("move", source(east, 1), deltaX=5, deltaY=0), 404)
clerk.call("/spatial/preview", 403, move)
rotation = preview(command("rotate", first, angleDegrees=90, pivotX=650000, pivotY=750000))
assert math.isclose(rotation["afterAreaSquareMetres"], 2400, abs_tol=1e-6)
preview(command("rotate", first, angleDegrees=90), 400)
assert preview(command("attributes", first, attributes={"project_name": "Preview"}))["results"][0]["attributes"]["project_name"] == "Preview"

snap = editor.call("/spatial/snap", 200, {"scopeId": scope, "referenceFeatureId": parcel,
                                        "srid": 22992, "mode": "edge", "x": 650020, "y": 749999.999,
                                        "toleranceMetres": 0.01})
assert snap["target"]["y"] == 750000 and snap["referenceFeatureId"] == parcel
assert math.isclose(snap["distanceMetres"], 0.001, rel_tol=1e-5)
editor.call("/spatial/snap", 404, {"scopeId": scope, "referenceFeatureId": east,
                                  "srid": 22992, "mode": "vertex", "x": 0, "y": 0})

opened = preview(command("reshape", first, toolWkt="LINESTRING(650000 750000,650030 749995,650060 750000)",
                         pathToReplace="reverse", toleranceMetres=0.01))
assert opened["results"][0]["featureId"] == parcel and len(opened["snaps"]) == 2
assert opened["afterAreaSquareMetres"] == 2550
coverage = "POLYGON((650000 750000,650060 750000,650060 750040,650000 750040,650000 750000))"
check_message(preview(command("move", first, deltaX=5, deltaY=0, coverageWkt=coverage)), "coverageGap")
check_message(result, "overlap")
bad = preview(command("replace", first, geometryWkt="POLYGON((0 0,2 2,0 2,2 0,0 0))"), 400)
assert "Self-intersection" in bad["detail"]
preview(command("draw", srid=4326, geometryWkt=coverage), 400)
no_cut = preview(command("split", first, toolWkt="LINESTRING(649900 749990,649950 749990)"), 400)
assert "split" in no_cut["detail"].lower()
changed_vertex = preview(command("vertices", first, vertex={"part": 0, "ring": 0, "index": 0,
                                                             "action": "move", "x": 649999, "y": 750000}))
assert changed_vertex["results"][0]["featureId"] == parcel
moved_hole = preview(command("move", source(courtyard), deltaX=5, deltaY=0))
assert moved_hole["results"][0]["holeCount"] == 1
assert moved_hole["beforeAreaSquareMetres"] == moved_hole["afterAreaSquareMetres"]
hole_edit = preview(command("holes", source(courtyard), geometryWkt=(
    "POLYGON((650080 750150,650140 750150,650140 750190,650080 750190,650080 750150),"
    "(650095 750160,650095 750170,650105 750170,650105 750160,650095 750160))")))
assert hole_edit["results"][0]["holeCount"] == 1 and hole_edit["afterAreaSquareMetres"] == 2300

# Existing identity and the attachment bytes survive replacement and reshape.
docs_path = f"/features/{parcel}/documents"
doc = clerk.call(docs_path)[0]
file_path = docs_path + f"/{doc['documentId']}/versions/{doc['versionNo']}/download"
before_file = clerk.call(file_path, raw=True)
replace = command("replace", first, geometryWkt=coverage)
published = publish(replace)
assert published["items"][0]["featureId"] == parcel
assert clerk.call(file_path, raw=True) == before_file
reshape = command("reshape", source(parcel), toolWkt="LINESTRING(650000 750000,650030 749995,650060 750000)",
                  pathToReplace="forward")
# After replacement the supplied exterior ring runs along the bottom edge first.
assert publish(reshape)["items"][0]["featureId"] == parcel
assert clerk.call(file_path, raw=True) == before_file
assert len(clerk.call(f"/features/{parcel}/sheets")) == 1

# Split the unaffected 60 m x 40 m neighbor into measured halves.
split = command("split", source(neighbor), toolWkt="LINESTRING(650090 749990,650090 750050)")
halves = preview(split)
assert [item["areaSquareMetres"] for item in halves["results"]] == [1200, 1200]
assert len({item["suggestedBusinessId"] for item in halves["results"]}) == 2
split["resultAttributes"] = [{"parcel_number": "S11 LEFT"}, {"parcel_number": "S11 RIGHT"}]
split_request = publish(split)
children = [item["publishedFeatureId"] for item in split_request["items"] if item["operation"] == "create"]
assert len(children) == 2 and len(split_request["spatialDecision"]["lineage"]) == 2
assert split_request["spatialDecision"]["details"]["afterAreaSquareMetres"] == 2400
card(clerk, neighbor, 404)

# Merge requires the business attribute decision and locks both parent versions for publication.
args = [source(feature) for feature in children]
merge = command("merge", *args)
proposed_merge = preview(merge)
assert not proposed_merge["canCreateDraft"] and "parcel_number" in proposed_merge["attributeConflicts"]
draft(merge, 400)
merge["attributes"] = {"parcel_number": "S11 MERGED"}
stale = draft(merge)
submit(stale)
publish(command("attributes", source(children[1]), attributes={"project_name": "Neighbor changed"}))
before_left = card(clerk, children[0])
approve(stale, 409)
assert card(clerk, children[0]) == before_left
assert clerk.call("/features/search?q=S11MERGED")["total"] == 0
merge = command("merge", *(source(feature) for feature in children),
                attributes={"parcel_number": "S11 MERGED", "project_name": "Chosen description"})
merged = publish(merge)
new_id = next(item["publishedFeatureId"] for item in merged["items"] if item["operation"] == "create")
assert {row["parentFeatureId"] for row in merged["spatialDecision"]["lineage"]} == set(children)
assert all(row["childFeatureId"] == new_id for row in merged["spatialDecision"]["lineage"])
assert card(clerk, new_id)["attributes"]["Shape_Area"] == 2400
assert sql(f"SELECT count(*) FROM audit.events WHERE entity='review.feature_lineage' AND after_values->>'request_id'='{merged['requestId']}';") == "2"

# Register temporary non-polygon layers to exercise the geometry contract without changing Basemap.
assert sql("""
BEGIN;
SELECT set_config('hayyiz.actor_id','a6000000-0000-4000-8000-000000000007',true);
CREATE TABLE gis.stage11_point (
    "OBJECTID" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "Shape" geometry(Point,22992),
    feature_id uuid NOT NULL UNIQUE, layer_id text NOT NULL DEFAULT 'stage11_point',
    FOREIGN KEY (layer_id,"OBJECTID",feature_id) REFERENCES gis.feature_registry (layer_id,object_id,feature_id)
);
CREATE TABLE gis.stage11_line (
    "OBJECTID" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "Shape" geometry(LineString,22992),
    feature_id uuid NOT NULL UNIQUE, layer_id text NOT NULL DEFAULT 'stage11_line',
    FOREIGN KEY (layer_id,"OBJECTID",feature_id) REFERENCES gis.feature_registry (layer_id,object_id,feature_id)
);
CREATE TRIGGER feature_identity BEFORE INSERT OR UPDATE ON gis.stage11_point
    FOR EACH ROW EXECUTE FUNCTION gis.assign_feature_identity('stage11_point');
CREATE TRIGGER feature_identity BEFORE INSERT OR UPDATE ON gis.stage11_line
    FOR EACH ROW EXECUTE FUNCTION gis.assign_feature_identity('stage11_line');
INSERT INTO catalog.layers VALUES
    ('stage11_point','basemap','stage11_point','Temporary point','Point',22992,'{}'),
    ('stage11_line','basemap','stage11_line','Temporary line','LineString',22992,'{}');
INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
SELECT actor::uuid,layer_id,'a6100000-0000-4000-8000-000000000001',action,
       'a6000000-0000-4000-8000-000000000007'
FROM catalog.layers CROSS JOIN (VALUES ('a6000000-0000-4000-8000-000000000003','View'),
    ('a6000000-0000-4000-8000-000000000003','ProposeEdit'),('a6000000-0000-4000-8000-000000000005','View'),
    ('a6000000-0000-4000-8000-000000000005','Review')) grants(actor,action)
WHERE layer_id IN ('stage11_point','stage11_line');
COMMIT;
SELECT 1;
""").endswith("1")
point_command = dict(command("draw", geometryWkt="POINT(650020 750020)"), layerId="stage11_point")
line_command = dict(command("draw", geometryWkt="LINESTRING(650020 750020,650025 750020)"), layerId="stage11_line")
point = preview(point_command)
line = preview(line_command)
assert point["results"][0]["geometry"]["type"] == "Point"
assert line["results"][0]["geometry"]["type"] == "LineString" and line["results"][0]["lengthMetres"] == 5
preview(dict(command("draw", geometryWkt=coverage), layerId="stage11_point"), 400)
assert publish(point_command)["items"][0]["publishedFeatureId"]
assert publish(line_command)["items"][0]["publishedFeatureId"]
assert sql('SELECT GeometryType("Shape") FROM gis.stage11_point;') == "POINT"
assert sql('SELECT ST_Length("Shape") FROM gis.stage11_line;') == "5"

print("Spatial acceptance passed: split 1200 + 1200 square metres, merge lineage, move 5 m, rotation, vertices, reshape,")
print("replacement with attachments, scoped snapping, topology warnings, point/line drawing, holes and atomic conflict.")
