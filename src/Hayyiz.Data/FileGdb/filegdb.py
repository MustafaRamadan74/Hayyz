"""Read-only FileGDB inspection and transactional baseline import."""
import argparse
import hashlib
import json
from collections import Counter
from datetime import datetime, timedelta
from itertools import batched
from pathlib import Path

from osgeo import gdal, ogr, osr
import psycopg
from psycopg import sql
from psycopg.types.json import Jsonb


SPEC = json.loads(Path("/schema/baseline-v1.json").read_text())
TABLES = {t["name"]: t for t in SPEC["tables"]}
DOMAINS = {name: dict(data["values"]) for name, data in SPEC["coded_domains"].items()}
ID = sql.Identifier


def target(t):
    return ID("gis" if t["shape"] else "ref", t["name"])


def fingerprint(path):
    digest = hashlib.sha256()
    for file in sorted(path.iterdir()):
        if not file.is_file() or file.name.endswith(".lock"):
            continue
        digest.update(file.name.encode() + b"\0")
        with file.open("rb") as stream:
            digest.update(hashlib.file_digest(stream, "sha256").digest())
    return digest.hexdigest()


def fields(layer):
    definition = layer.GetLayerDefn()
    return [definition.GetFieldDefn(i) for i in range(definition.GetFieldCount())]


def layout_error(layer, t):
    cols = {f.GetName(): f for f in fields(layer)}
    expected = {f[0]: f for f in t["fields"] if f[0] not in ("OBJECTID", "Shape")}
    if set(cols) != set(expected) or layer.GetFIDColumn() != "OBJECTID":
        return "Field names or OBJECTID differ from the source contract"
    for name, f in cols.items():
        meta = expected[name]
        kind = {ogr.OFTString: "esriFieldTypeString", ogr.OFTReal: "esriFieldTypeDouble",
                ogr.OFTDateTime: "esriFieldTypeDate", ogr.OFTInteger: "esriFieldTypeInteger"}.get(f.GetType())
        if f.GetSubType() == ogr.OFSTInt16:
            kind = "esriFieldTypeSmallInteger"
        if (kind != meta[1] or bool(f.IsNullable()) != meta[3]
                or (f.GetDomainName() or None) != meta[5]
                or (kind == "esriFieldTypeString" and f.GetWidth() != meta[4])):
            return f"Source definition differs for {name}"
    if t["shape"]:
        expected_crs = osr.SpatialReference()
        expected_crs.ImportFromEPSG(22992)
        crs = layer.GetSpatialRef()
        if (not crs or not crs.IsSame(expected_crs) or layer.GetGeomType() != ogr.wkbMultiPolygon
                or layer.GetGeometryColumn() != "Shape"):
            return "Expected a two-dimensional MultiPolygon layer in EPSG:22992"
    elif layer.GetGeomType() != ogr.wkbNone:
        return "Unexpected geometry on a lookup table"
    return None


def read_row(feature):
    row = {"OBJECTID": feature.GetFID()}
    for index in range(feature.GetFieldCount()):
        f = feature.GetFieldDefnRef(index)
        value = feature.GetField(index)
        if value is not None and f.GetType() == ogr.OFTDateTime:
            y, m, d, h, minute, sec, _ = feature.GetFieldAsDateTime(index)
            value = (datetime(y, m, d, h, minute) + timedelta(seconds=sec)).isoformat()
            if "." in value:
                value = value.rstrip("0")
        if isinstance(value, (bytes, bytearray)):
            value = value.hex()
        row[f.GetName()] = value
    geometry = feature.GetGeometryRef()
    if geometry is not None:
        row["Shape"] = bytes(geometry.ExportToIsoWkb(ogr.wkbNDR)).hex()
    return row


def expected_rows(t):
    if not t["shape"]:
        return [dict(zip(t["reference_columns"], row)) for row in t["reference_rows"]]
    result = []
    for entry in t["baseline_spatial_records"]:
        row = dict.fromkeys(f[0] for f in t["fields"])
        row.update(entry["non_null_attributes"], OBJECTID=entry["OBJECTID"])
        if entry["wkt"]:
            row["Shape"] = bytes(ogr.CreateGeometryFromWkt(entry["wkt"]).ExportToIsoWkb(ogr.wkbNDR)).hex()
        result.append(row)
    return result


def stored(db, t, ids=None):
    shape = sql.SQL(" || jsonb_build_object('Shape',encode(ST_AsBinary(t.\"Shape\",'NDR'),'hex'))") if t["shape"] else sql.SQL("")
    query = sql.SQL("SELECT (to_jsonb(t) - 'feature_id' - 'layer_id'){} FROM {} t").format(shape, target(t))
    if ids is not None:
        query += sql.SQL(' WHERE "OBJECTID" = ANY(%s)')
    rows = db.execute(query, (ids,) if ids is not None else ()).fetchall()
    return {r["OBJECTID"]: r for (r,) in rows}


def save_rows(db, t, rows):
    if not rows:
        return
    names = [f[0] for f in t["fields"]]
    # Decode the source WKB in PostGIS using the verified layer CRS.
    expressions = [sql.SQL("ST_GeomFromWKB(decode(item->>'Shape','hex'),22992)") if n == "Shape"
                   else sql.SQL("rec.{}").format(ID(n)) for n in names]
    query = sql.SQL("INSERT INTO {} ({}) SELECT {} FROM jsonb_array_elements(%s) item "
                    "CROSS JOIN LATERAL jsonb_populate_record(NULL::{},item-'Shape') rec").format(
                        target(t), sql.SQL(",").join(map(ID, names)), sql.SQL(",").join(expressions), target(t))
    db.execute(query, (Jsonb(rows),))


def quarantine(db, source, name, row, reason):
    key = hashlib.sha256(json.dumps(row, ensure_ascii=False, sort_keys=True).encode()).hexdigest()
    db.execute("INSERT INTO imports.source_discrepancies "
               "(source_hash,layer_name,source_oid,row_hash,payload,reason) VALUES (%s,%s,%s,%s,%s,%s) "
               "ON CONFLICT DO NOTHING", (source, name, row["OBJECTID"], key, Jsonb(row), reason))


def check_catalog(db):
    report = {"missing": [], "changed": [], "added": [], "matched": 0}
    for t in TABLES.values():
        schema = "gis" if t["shape"] else "ref"
        rows = db.execute("""
            SELECT a.attname,format_type(a.atttypid,a.atttypmod),NOT a.attnotnull,a.attidentity,
              (SELECT dest.relname FROM pg_constraint fk JOIN pg_class dest ON dest.oid=fk.confrelid
               WHERE fk.conrelid=c.oid AND fk.contype='f' AND fk.conkey=ARRAY[a.attnum])
            FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid
            JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=%s AND c.relname=%s
            AND a.attnum>0 AND NOT a.attisdropped""", (schema, t["name"])).fetchall()
        actual = {name: (kind, nullable, identity, domain) for name, kind, nullable, identity, domain in rows}
        for field in t["fields"]:
            name, _, kind, nullable, _, domain = field[:6]
            expected = (kind.replace("varchar(", "character varying(").replace(" identity by default", ""),
                        nullable, "d" if name == "OBJECTID" else "", domain)
            key = f"{schema}.{t['name']}.{name}"
            if name not in actual:
                report["missing"].append(key)
            elif actual.pop(name) != expected:
                report["changed"].append(key)
            else:
                report["matched"] += 1
        report["added"].extend(f"{schema}.{t['name']}.{name}" for name in actual
                               if not (t["shape"] and name in ("feature_id", "layer_id")))
    return report


def verify(db):
    report = check_catalog(db)
    if report["matched"] != 208 or any(report[k] for k in ("missing", "changed", "added")):
        raise ValueError(report)
    for name, values in DOMAINS.items():
        if dict(db.execute(sql.SQL("SELECT code,label FROM {}").format(ID("ref", name)))) != values:
            raise ValueError(f"Domain values differ in {name}")
    for t in TABLES.values():
        rows = {r["OBJECTID"]: r for r in expected_rows(t)}
        if stored(db, t) != rows:
            raise ValueError(f"Baseline values differ in {t['name']}")
    print(json.dumps(report), flush=True)


def remember_source(db, namespace, stamp):
    db.execute("INSERT INTO catalog.source_datasets VALUES (%s) ON CONFLICT DO NOTHING", (namespace,))
    db.execute("INSERT INTO catalog.source_versions (namespace,fingerprint) VALUES (%s,%s) ON CONFLICT DO NOTHING",
               (namespace, stamp))


def remember_keys(db, namespace, stamp, layer, ids):
    if not ids:
        return
    db.execute("""
        INSERT INTO gis.source_feature_keys (namespace,layer_id,source_oid,feature_id,first_fingerprint)
        SELECT %s,layer_id,object_id,feature_id,%s FROM gis.feature_registry
        WHERE layer_id=%s AND object_id=ANY(%s)
        ON CONFLICT (namespace,layer_id,source_oid) DO NOTHING
        """, (namespace, stamp, layer, ids))


def run(db, args):
    if args.mode == "verify":
        return verify(db)
    source = Path(args.source)
    stamp = fingerprint(source)
    print("Source SHA256", stamp, flush=True)
    dataset = gdal.OpenEx(str(source), gdal.OF_VECTOR | gdal.OF_READONLY, allowed_drivers=["OpenFileGDB"])
    names = {layer.GetName() for layer in dataset}
    if set(TABLES) - names:
        raise ValueError(f"Missing source layers: {sorted(set(TABLES)-names)}")
    for name, values in DOMAINS.items():
        domain = dataset.GetFieldDomain(name)
        if not domain or {int(k): v for k,v in domain.GetEnumeration().items()} != values:
            message = f"Source domain {name} differs from the approved dictionary"
            if args.mode == "load":
                raise ValueError(message)
            print(message, flush=True)
    apply = args.mode == "load"
    catalog = db.execute("SELECT to_regclass('gis.source_feature_keys') IS NOT NULL").fetchone()[0]
    trusted = "51442d518fbe3d0bad118ec60fa62b411a39b765aaa84d44a46a349844ad145b"
    namespace = getattr(args, "namespace", None) or ("acud-basemap" if stamp == trusted else None)
    if catalog and not namespace:
        raise ValueError("Supply --namespace with the permanent source dataset name.")
    if apply and args.confirm != stamp:
        raise ValueError("Review the dry run and supply its SHA256 with --confirm before loading.")
    if args.mode != "dry-run":
        db.execute("SELECT pg_advisory_xact_lock(22992, 2)")
        if catalog:
            remember_source(db, namespace, stamp)
    if apply:
        for name, values in DOMAINS.items():
            with db.cursor() as cursor:
                cursor.executemany(sql.SQL("INSERT INTO {} (code,label) VALUES (%s,%s) ON CONFLICT DO NOTHING")
                                   .format(ID("ref", name)), values.items())
            if dict(db.execute(sql.SQL("SELECT code,label FROM {}").format(ID("ref", name)))) != values:
                raise ValueError(f"Existing domain {name} differs")
        # Serialize baseline initialization with other writers; existing land is never overwritten.
        for t in TABLES.values():
            db.execute(sql.SQL("LOCK TABLE {} IN SHARE ROW EXCLUSIVE MODE").format(target(t)))
    occupied = any(db.execute(sql.SQL("SELECT EXISTS(SELECT FROM {} LIMIT 1)").format(target(t))).fetchone()[0]
                   for t in TABLES.values())
    for name in sorted(names):
        layer = dataset.GetLayerByName(name)
        t = TABLES.get(name)
        problem = layout_error(layer, t) if t else "Unexpected source layer"
        counts = Counter(read=0, ready=0, unchanged=0, conflicting=0, rejected=0)
        reasons = Counter()
        for batch in batched(map(read_row, layer), args.batch_size):
            existing = stored(db, t, [r["OBJECTID"] for r in batch]) if t else {}
            accepted = []
            linked = []
            known = set()
            if catalog and t and t["shape"]:
                known = {oid for (oid,) in db.execute("""
                    SELECT source_oid FROM gis.source_feature_keys
                    WHERE namespace=%s AND layer_id=%s AND source_oid=ANY(%s)
                    """, (namespace, name, list(existing)))}
            for row in batch:
                counts["read"] += 1
                reason = problem
                comparable = row
                if t and t["shape"]:
                    row.setdefault("Shape", None)
                    if row["Shape"] is not None:
                        geometry = ogr.CreateGeometryFromWkb(bytes.fromhex(row["Shape"]))
                        if geometry.GetGeometryType() == ogr.wkbMultiPolygon and geometry.IsEmpty():
                            empty = ogr.Geometry(ogr.wkbMultiPolygon)
                            comparable = dict(row, Shape=bytes(empty.ExportToIsoWkb(ogr.wkbNDR)).hex())
                        if geometry.GetGeometryType() != ogr.wkbMultiPolygon or not geometry.IsValid():
                            reason = reason or "Unexpected geometry type, dimensions or invalid polygon"
                if not reason and t:
                    for f in t["fields"]:
                        value = row.get(f[0])
                        if f[5] and value is not None and value not in DOMAINS[f[5]]:
                            reason = f"Unknown {f[5]} code in {f[0]}"
                            break
                prior = existing.get(row["OBJECTID"])
                if reason:
                    kind = "rejected"
                elif prior is not None and prior != comparable:
                    kind, reason = "conflicting", "Existing OBJECTID has different values"
                elif prior is not None and catalog and t["shape"] and row["OBJECTID"] not in known and not (
                    stamp == trusted and namespace == "acud-basemap"
                ):
                    kind, reason = "conflicting", "Existing feature is not bound to this source namespace"
                elif prior is not None:
                    kind = "unchanged"
                    linked.append(row["OBJECTID"])
                elif occupied:
                    kind, reason = "conflicting", "New record in an initialized database requires review"
                else:
                    kind = "ready"
                    accepted.append(row)
                counts[kind] += 1
                if reason:
                    reasons[reason] += 1
                    if args.mode != "dry-run":
                        quarantine(db, stamp, name, row, reason)
            if apply and t:
                save_rows(db, t, accepted)
                if catalog and t["shape"]:
                    remember_keys(db, namespace, stamp, name, linked + [r["OBJECTID"] for r in accepted])
        if apply and t and counts["ready"]:
            db.execute(sql.SQL("""SELECT setval(pg_get_serial_sequence(%s,'OBJECTID'),MAX("OBJECTID"),true) FROM {}""")
                       .format(target(t)), (str(target(t).as_string(db)),))
        print(json.dumps({"layer": name, **counts, "schema_error": problem, "reasons": reasons}), flush=True)
    if args.mode != "dry-run" and fingerprint(source) != stamp:
        raise ValueError("Source changed during import")


if __name__ == "__main__":
    gdal.UseExceptions()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["dry-run", "review", "load", "verify"])
    parser.add_argument("--source", default="/source/data.gdb")
    parser.add_argument("--confirm")
    parser.add_argument("--namespace", help="Permanent source dataset name across revisions.")
    parser.add_argument("--batch-size", type=int, default=256)
    args = parser.parse_args()
    if not 1 <= args.batch_size <= 10000:
        parser.error("Batch size must be between 1 and 10000")
    with psycopg.connect() as db:
        if args.mode in ("dry-run", "verify"):
            db.execute("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY")
        run(db, args)
