"""Verify populated FileGDB input against a disposable database."""
import contextlib
import io
import json
import shutil
import sys
import tempfile
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, "/tools")
import filegdb
from filegdb import TABLES, fingerprint, gdal, ogr, psycopg, run, target, sql


with tempfile.TemporaryDirectory() as temp, psycopg.connect() as db:
    if not db.info.dbname.startswith("hayyiz_schema_"):
        raise RuntimeError("This test requires a disposable stage 02 database")
    path = Path(temp) / "filled.gdb"
    shutil.copytree("/source/data.gdb", path)
    dataset = gdal.OpenEx(str(path), gdal.OF_VECTOR | gdal.OF_UPDATE, allowed_drivers=["OpenFileGDB"])
    layer = dataset.GetLayerByName("cp_parcel")
    for code in (1, 999999):
        feature = ogr.Feature(layer.GetLayerDefn())
        feature.SetField("landuse_type_id", code)
        feature.SetField("parcel_number", f"fixture-{code}")
        feature.SetGeometry(ogr.CreateGeometryFromWkt("MULTIPOLYGON (((650000 750000,650060 750000,650060 750040,650000 750040,650000 750000)))"))
        assert layer.CreateFeature(feature) == 0
    feature = layer = dataset = None
    if db.execute("SELECT to_regclass('gis.source_feature_keys') IS NOT NULL").fetchone()[0]:
        db.execute("DELETE FROM gis.source_feature_keys")
    for table in TABLES.values():
        db.execute(sql.SQL("DELETE FROM {}").format(target(table)))
    args = SimpleNamespace(source=path, batch_size=1, confirm=fingerprint(path), mode="dry-run", namespace="filled-fixture")
    save_rows = filegdb.save_rows

    def interrupt_after_first_parcel(db, table, rows):
        save_rows(db, table, rows)
        if table["name"] == "cp_parcel" and rows:
            raise InterruptedError("Simulated interruption immediately after writing a parcel batch")

    try:
        filegdb.save_rows = interrupt_after_first_parcel
        args.mode = "load"
        try:
            with db.transaction(), contextlib.redirect_stdout(io.StringIO()):
                run(db, args)
        except InterruptedError:
            pass
        else:
            raise AssertionError("The interruption was not reached")
    finally:
        filegdb.save_rows = save_rows
    assert db.execute("SELECT count(*) FROM gis.cp_parcel").fetchone() == (0,)
    for mode in ("dry-run", "load", "load"):
        args.mode = mode
        with contextlib.redirect_stdout(io.StringIO()) as output:
            run(db, args)
        report = next(r for r in (json.loads(s) for s in output.getvalue().splitlines() if s.startswith("{"))
                      if r["layer"] == "cp_parcel")
        assert report["read"] == 2 and report["rejected"] == 1 and report["conflicting"] == 0, report
        if mode == "dry-run":
            assert report["ready"] == 1 and db.execute("SELECT count(*) FROM gis.cp_parcel").fetchone() == (0,)
        if mode == "load":
            identity = db.execute("SELECT feature_id FROM gis.cp_parcel").fetchone()
            if report["unchanged"]:
                assert identity == initial_identity
            else:
                initial_identity = identity
    assert report["unchanged"] == 1
    assert db.execute('SELECT ST_Area("Shape"),ST_SRID("Shape") FROM gis.cp_parcel').fetchone() == (2400,22992)
    rows = db.execute("SELECT payload FROM imports.source_discrepancies WHERE source_hash=%s AND layer_name='cp_parcel'",
                      (args.confirm,)).fetchall()
    assert len(rows) == 1 and rows[0][0]["landuse_type_id"] == 999999 and rows[0][0]["Shape"]
    assert db.execute("SELECT feature_id FROM gis.source_feature_keys WHERE namespace='filled-fixture' AND layer_id='cp_parcel'").fetchall() == [identity]
    assert db.execute("SELECT count(*) FROM catalog.source_versions WHERE namespace='filled-fixture'").fetchone() == (1,)
    assert db.execute('SELECT encode(ST_AsBinary("Shape",\'NDR\'),\'hex\') FROM gis.cp_parcel').fetchone()[0] == rows[0][0]["Shape"]
    dataset = gdal.OpenEx(str(path), gdal.OF_VECTOR | gdal.OF_UPDATE, allowed_drivers=["OpenFileGDB"])
    layer = dataset.GetLayerByName("cp_parcel")
    feature = layer.GetNextFeature()
    feature.SetField("parcel_number", "revised-source")
    assert layer.SetFeature(feature) == 0
    feature = layer = dataset = None
    new_fingerprint = fingerprint(path)
    assert new_fingerprint != args.confirm
    args.mode = "review"
    with contextlib.redirect_stdout(io.StringIO()) as output:
        run(db, args)
    assert any(r["layer"] == "cp_parcel" and r["conflicting"] == 1
               for r in (json.loads(line) for line in output.getvalue().splitlines() if line.startswith("{")))
    assert db.execute("SELECT feature_id, parcel_number FROM gis.cp_parcel").fetchone() == (*identity, "fixture-1")
    assert db.execute("SELECT count(*) FROM catalog.source_versions WHERE namespace='filled-fixture'").fetchone() == (2,)
    db.rollback()
    print("Filled source verified: rollback, stable UUID, exact WKB, repeated import and revised-source conflict.")
