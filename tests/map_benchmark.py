"""Measure the disposable Stage 19 HTTP stack, including response transfer."""
import http.cookiejar
import json
import math
import os
from pathlib import Path
import statistics
import sys
import time
from urllib.request import build_opener, HTTPCookieProcessor, ProxyHandler, Request


profile = sys.argv[1]
origin = os.environ["HAYYIZ_AUTH_TEST_ORIGIN"]
credentials = Path(os.environ["HAYYIZ_AUTH_BROWSER_FIXTURES"]) / "demo-logins.txt"
passwords = dict(line.split("\t", 1) for line in credentials.read_text().splitlines() if "\t" in line)
http = build_opener(ProxyHandler({}), HTTPCookieProcessor(http.cookiejar.CookieJar()))


def request(path, payload=None, token=None):
    headers = {"Content-Type": "application/json", "X-CSRF-Token": token} if token else {}
    with http.open(Request(origin + "/api/v1/" + path, data=payload, headers=headers), timeout=25) as response:
        return response.read(), response.headers


token = json.loads(request("auth/csrf")[0])["token"]
request("auth/login", json.dumps({"userName": "clerk01", "password": passwords["clerk01"]}).encode(), token)


def collect(name, paths, expected_cache=None, warm=True):
    if warm:
        request(paths[0])
        request(paths[0])
    durations = []
    sizes = []
    for path in paths:
        start = time.perf_counter()
        data, headers = request(path)
        durations.append((time.perf_counter() - start) * 1000)
        sizes.append(len(data))
        if expected_cache:
            assert expected_cache in headers["Server-Timing"], (name, path, headers["Server-Timing"])
    print(json.dumps({"profile": profile, "case": name, "requests": len(paths),
                      "p50Ms": round(statistics.median(durations), 2),
                      "p95Ms": round(sorted(durations)[math.ceil(len(paths) * .95)-1], 2),
                      "medianBytes": statistics.median(sizes)}))


def tile(z, x, y):
    width = 4194304 / 2 ** z
    return f"layers/cp_parcel/tiles/{z}/{int((x+2097152)//width)}/{int((2097152-y)//width)}.pbf"


search, _ = request("features/search?q=PERF%20997")
assert json.loads(search)["total"] > 0
bounds = "layers/cp_parcel/features?bbox=652000,752000,654750,752700&limit=500"
assert len(json.loads(request(bounds)[0])["items"]) > 0
collect("search", ["features/search?q=PERF%20997"] * 30)
collect("bbox", [bounds] * 30)
collect("warm_mvt", [tile(11, 653000, 752120)] * 30, "hit")
coordinates = [tile(14 if profile == "medium" else 13, x, y)
               for y in ([752020] if profile == "medium" else [752020, 752540, 753060])
               for x in range(652100, 658200, 270 if profile == "medium" else 530)]
# Confirm cache misses independently at each profile because the seed updates the database revision.
collect("cold_mvt_grid", list(dict.fromkeys(coordinates)), "miss", warm=False)
