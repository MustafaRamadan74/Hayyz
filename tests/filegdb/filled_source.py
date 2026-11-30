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
    for table in TABLES.values():
        db.execute(sql.SQL("DELETE FROM {}").format(target(table)))
    args = SimpleNamespace(source=path, batch_size=1, confirm=fingerprint(path), mode="dry-run")
    for mode in ("dry-run", "load", "load"):
        args.mode = mode
        with contextlib.redirect_stdout(io.StringIO()) as output:
            run(db, args)
        report = next(r for r in (json.loads(s) for s in output.getvalue().splitlines() if s.startswith("{"))
                      if r["layer"] == "cp_parcel")
        assert report["read"] == 2 and report["rejected"] == 1 and report["conflicting"] == 0, report
        if mode == "dry-run":
            assert report["ready"] == 1 and db.execute("SELECT count(*) FROM gis.cp_parcel").fetchone() == (0,)
    assert report["unchanged"] == 1
    assert db.execute('SELECT ST_Area("Shape"),ST_SRID("Shape") FROM gis.cp_parcel').fetchone() == (2400,22992)
    rows = db.execute("SELECT payload FROM imports.source_discrepancies WHERE source_hash=%s AND layer_name='cp_parcel'",
                      (args.confirm,)).fetchall()
    assert len(rows) == 1 and rows[0][0]["landuse_type_id"] == 999999 and rows[0][0]["Shape"]
    db.rollback()
    print("Filled source verified: polygon, legacy code, original WKB and repeat import.")
