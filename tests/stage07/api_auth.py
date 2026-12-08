"""HTTP acceptance tests on disposable seeded PostgreSQL and an isolated API process."""

import http.cookiejar
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import urllib.error
import urllib.request


BASE = os.environ["ACUD_AUTH_TEST_ORIGIN"].rstrip("/") + "/api/v1"
DATABASE = os.environ["ACUD_AUTH_TEST_DB"]
assert re.fullmatch(r"acud_auth_test_[0-9a-f]{32}", DATABASE)


def sql(command):
    return subprocess.run(
        ["docker", "compose", "exec", "-T", "test-db", "psql", "-v", "ON_ERROR_STOP=1",
         "-qAt", "-U", "probe_owner", "-d", DATABASE],
        input=command, text=True, check=True, capture_output=True,
    ).stdout.strip()


class Client:
    def __init__(self):
        self.cookies = http.cookiejar.CookieJar()
        self.http = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(self.cookies))

    def call(self, path, status, method="GET", body=None, csrf=True, cookie=None):
        headers = {}
        if body is not None:
            headers["Content-Type"] = "application/json"
        if method != "GET" and csrf:
            _, form, _ = self.call("/auth/csrf", 200)
            headers["X-CSRF-Token"] = form["token"]
        if cookie is not None:
            headers["Cookie"] = "acud_session=" + cookie
        request = urllib.request.Request(BASE + path, data=None if body is None else json.dumps(body).encode(),
                                         method=method, headers=headers)
        try:
            response = self.http.open(request, timeout=15)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            code = response.status
            data = response.read()
            response_headers = response.headers
        assert code == status, f"{method} {path}: expected {status}, got {code}"
        parsed = json.loads(data) if data and "json" in response_headers.get("Content-Type", "") else None
        return code, parsed, response_headers

    def login(self, name, password, code=204, csrf=True):
        return self.call("/auth/login", code, "POST", {"userName": name, "password": password}, csrf=csrf)

    def session(self):
        return next(cookie.value for cookie in self.cookies if cookie.name == "acud_session")


directory = Path(os.environ["ACUD_DEMO_CREDENTIALS_DIR"])
logins = dict(line.split("\t", 1) for line in (directory / "demo-logins.txt").read_text().splitlines())
assert len(logins) == 12
anonymous = Client()
anonymous.call("/me", 401)
anonymous.login("clerk01", logins["clerk01"], 400, csrf=False)
anonymous.login("clerk01", "WrongPassword!1", 401)
anonymous.login("unknown-account", "WrongPassword!1", 401)

feature_a, feature_b = sql("SELECT feature_id FROM demo.feature_keys WHERE fixture_key IN ('parcel-a-20','parcel-b-20') ORDER BY fixture_key;").splitlines()
scope_a, scope_b = sql("SELECT scope_id FROM auth.scopes ORDER BY code;").splitlines()
roles = {
    "clerk": "Administrative Officer",
    "editor": "GIS Editor",
    "reviewer": "GIS Reviewer",
    "sysadmin": "System Administrator",
    "planning": "Planning Sector Engineer",
    "board": "Board Member",
}
allowed = {
    "clerk01": ({"A"}, {"View", "Export", "UploadDocument"}),
    "clerk02": ({"B"}, {"View", "Export", "UploadDocument"}),
    "editor01": ({"A"}, {"View", "Export", "ProposeEdit", "ReadSource", "ClaimTask"}),
    "editor02": ({"A", "B"}, {"View", "Export", "ProposeEdit", "ReadSource", "ClaimTask"}),
    "reviewer01": ({"A"}, {"View", "Review"}),
    "reviewer02": ({"A", "B"}, {"View", "Review"}),
    "sysadmin01": ({"A", "B"}, {"View", "ManageUsers"}),
    "sysadmin02": ({"A", "B"}, {"View", "ManageUsers"}),
    "planning01": ({"A"}, {"View", "UploadPlanningSource"}),
    "planning02": ({"B"}, {"View", "UploadPlanningSource"}),
    "board01": ({"A"}, {"View"}),
    "board02": ({"B"}, {"View"}),
}
actions = ("View", "Export", "UploadDocument", "ProposeEdit", "Review", "ManageUsers",
           "UploadPlanningSource", "ReadSource", "ClaimTask")
clients = {}
profiles = {}
for name, (visible, permitted) in allowed.items():
    client = clients[name] = Client()
    _, _, headers = client.login(name, logins[name])
    cookie_header = next(c for c in headers.get_all("Set-Cookie") if c.startswith("acud_session=")).lower()
    assert "httponly" in cookie_header and "samesite=strict" in cookie_header
    _, profile, headers = client.call("/me", 200)
    assert profile["userName"] == name and profile["roles"] == [roles[name[:-2]]]
    assert "no-store" in headers["Cache-Control"]
    profiles[name] = profile
    for scope, feature in (("A", feature_a), ("B", feature_b)):
        for action in actions:
            expected = 404 if scope not in visible else 204 if action in permitted else 403
            client.call(f"/access/features/{feature}/{action}", expected)
    client.call("/admin/users", 200 if name.startswith("sysadmin") else 403)

clients["reviewer02"].call(f"/access/layers/cp_parcel/scopes/{scope_a}/PublishLayer", 204)
clients["reviewer02"].call(f"/access/layers/cp_parcel/scopes/{scope_b}/PublishLayer", 403)
clients["reviewer01"].call(f"/access/layers/cp_parcel/scopes/{scope_a}/PublishLayer", 403)
clerk = clients["clerk01"]
saved = clerk.session()
clerk.call("/auth/logout", 400, "POST", csrf=False)
clerk.call("/me", 200)
clerk.call("/auth/logout", 204, "POST")
clerk.call("/me", 401)
Client().call("/me", 401, cookie=saved)

admin = clients["sysadmin01"]
subject = profiles["clerk02"]["id"]
active_path = f"/admin/users/{subject}/active"
clerk_b = clients["clerk02"]
admin.call(active_path, 400, "PUT", {"active": False}, csrf=False)
admin.call(active_path, 204, "PUT", {"active": False})
clerk_b.call("/me", 401)
Client().login("clerk02", logins["clerk02"], 401)
admin.call(active_path, 204, "PUT", {"active": True})
clerk_b.call("/me", 401)
clerk_b.login("clerk02", logins["clerk02"])

expired = clients["editor01"]
editor_id = profiles["editor01"]["id"]
assert re.fullmatch(r"[0-9a-f-]{36}", editor_id)
sql(f"UPDATE auth.sessions SET created_at=clock_timestamp()-interval '2 hours', "
    f"expires_at=clock_timestamp()-interval '1 hour' WHERE user_id='{editor_id}';")
expired.call("/me", 401)

grant = f"/admin/grants/{subject}/cp_parcel/{scope_b}/UploadDocument"
admin.call(grant, 204, "DELETE")
clerk_b.call(f"/access/features/{feature_b}/UploadDocument", 403)
admin.call(grant, 204, "PUT")
clerk_b.call(f"/access/features/{feature_b}/UploadDocument", 204)
admin.call(f"/admin/grants/{subject}/cp_parcel/{scope_b}/ProposeEdit", 204, "PUT")
clerk_b.call(f"/access/features/{feature_b}/ProposeEdit", 403)

def password():
    return "Aa1!" + secrets.token_hex(24)


original, changed, reset = password(), password(), password()
_, account, _ = admin.call("/admin/users", 201, "POST", {
    "userName": "stage07-new", "password": original, "role": "GIS Editor",
})
created = account["id"]
new_account = Client()
new_account.login("stage07-new", original)
new_account.call("/auth/password", 204, "POST", {"currentPassword": original, "newPassword": changed})
new_account.call("/me", 401)
Client().login("stage07-new", original, 401)
new_account.login("stage07-new", changed)
admin.call(f"/admin/users/{created}/reset-password", 204, "POST", {"newPassword": reset})
new_account.call("/me", 401)
for _ in range(5):
    new_account.login("stage07-new", changed, 401)
new_account.login("stage07-new", reset, 401)
admin.call(f"/admin/users/{created}/reset-password", 204, "POST", {"newPassword": reset})
new_account.login("stage07-new", reset)
admin.call(f"/admin/users/{created}/roles", 204, "PUT", {"roles": ["Administrative Officer"]})
assert new_account.call("/me", 200)[1]["roles"] == ["Administrative Officer"]
assert sql("SELECT NOT has_table_privilege('hayyiz_api','gis.cp_parcel','UPDATE');") == "t"
assert int(sql("SELECT count(*) FROM audit.events WHERE entity='auth.users' AND action IN ('set_active','password_changed') AND actor_id IS NOT NULL;")) >= 4
print(f"HTTP auth: {len(allowed)} accounts, {len(allowed) * 2 * len(actions)} scope/action checks, "
      "role ceiling, CSRF, lockout, session expiry, account administration and grant revocation verified.")
