"""Internal, bounded Spatial Archive & Vector decoder (.zip, .rar, .gdb, .shp, .dwg, .dxf, .geojson, .gpkg, .kml, .kmz)."""
import io
import json
import math
from os import environ
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import struct
import subprocess
import sys
from functools import cache
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from tempfile import TemporaryDirectory
from threading import BoundedSemaphore
from urllib.parse import parse_qs, urlsplit
from zipfile import BadZipFile, ZipFile

from cad import DWG_VERSIONS, MAX_CAD_UPLOAD, UNIT_METRES, convert_dwg_to_dxf
from document_reader import MAX_DOCUMENT_BYTES, extract_document

MAX_UPLOAD = 250 * 1024 * 1024
MAX_EXPANDED = 768 * 1024 * 1024
MAX_RESPONSE = 64 * 1024 * 1024
MAX_MEMBERS = 25_000
MAX_ROWS = 10_000
MAX_FIELDS = 64
REQUIRED = {".shp", ".shx", ".dbf"}
OPTIONAL = {".prj", ".cpg", ".sbn", ".sbx", ".qix", ".xml"}
SINGLE_GIS_EXTS = {".dwg", ".dxf", ".geojson", ".json", ".gpkg", ".kml", ".kmz"}
ENCODINGS = {
    "UTF-8": "UTF-8", "UTF8": "UTF-8", "65001": "UTF-8",
    "CP1256": "CP1256", "1256": "CP1256", "WINDOWS-1256": "CP1256", "ANSI 1256": "CP1256",
    "CP1252": "CP1252", "1252": "CP1252", "WINDOWS-1252": "CP1252", "ANSI 1252": "CP1252",
    "ISO-8859-6": "ISO-8859-6", "8859-6": "ISO-8859-6", "CP437": "CP437", "437": "CP437",
}
GEOMETRIES = {
    1: "Point", 3: "MultiLineString", 5: "MultiPolygon", 8: "MultiPoint",
    11: "Point", 13: "MultiLineString", 15: "MultiPolygon", 18: "MultiPoint",
    21: "Point", 23: "MultiLineString", 25: "MultiPolygon", 28: "MultiPoint",
}
SLOTS = BoundedSemaphore(2)
CAD_SLOTS = BoundedSemaphore(2)


@cache
def vector_modules():
    from osgeo import gdal, ogr

    gdal.UseExceptions()
    gdal.SetConfigOption("SHAPE_RESTORE_SHX", "NO")
    gdal.SetConfigOption("OGR_ORGANIZE_POLYGONS", "ONLY_CCW")
    return gdal, ogr, {
        ogr.OFTInteger: "integer",
        ogr.OFTInteger64: "integer",
        ogr.OFTReal: "number",
        ogr.OFTDate: "date",
        ogr.OFTDateTime: "date",
        ogr.OFTString: "text",
    }


def is_ignored_member(raw: str) -> bool:
    segments = [seg for seg in raw.replace("\\", "/").strip("/").split("/") if seg]
    if not segments:
        return True
    name = segments[-1].casefold()
    if segments[0] == "__MACOSX" or name in {".ds_store", "thumbs.db"} or name.startswith("._"):
        return True
    if name.endswith(".lock"):
        return True
    return False


def validate_zip_entries(members):
    if not 1 <= len(members) <= MAX_MEMBERS or sum(item.file_size for item in members) > MAX_EXPANDED:
        raise ValueError(f"The ZIP exceeds the limit ({MAX_MEMBERS} members or {MAX_EXPANDED // (1024 * 1024)} MiB expanded).")
    usable = []
    for item in members:
        raw = item.orig_filename
        segments = raw.rstrip("/").split("/")
        mode = (item.external_attr >> 16) & 0xffff
        if (len(raw) > 240 or any(ord(c) < 32 or c in "\\:" for c in raw)
            or any(segment in ("", ".", "..") for segment in segments) or len(segments) > 6
            or stat.S_IFMT(mode) not in (0, stat.S_IFREG, stat.S_IFDIR) or item.flag_bits & 1):
            raise ValueError("The ZIP contains an unsafe, malformed, or encrypted member.")
        if item.is_dir() or is_ignored_member(raw):
            continue
        usable.append((item, PurePosixPath(raw)))
    if not usable:
        raise ValueError("The ZIP contains no readable spatial files.")
    return usable


def copy_member(archive: ZipFile, item, dest: Path):
    dest.parent.mkdir(parents=True, exist_ok=True)
    with archive.open(item) as source, dest.open("wb") as target:
        count = 0
        while chunk := source.read(64 * 1024):
            count += len(chunk)
            if count > item.file_size or count > MAX_EXPANDED:
                raise ValueError("A ZIP member exceeds its declared size.")
            target.write(chunk)
        if count != item.file_size:
            raise ValueError("A ZIP member is incomplete.")


def detect_gdb_root(usable):
    gdb_dirs = []
    for _, path in usable:
        for i, part in enumerate(path.parts):
            if part.casefold().endswith(".gdb") and i < len(path.parts) - 1:
                gdb_dirs.append("/".join(path.parts[: i + 1]))
                break
    if gdb_dirs:
        return gdb_dirs[0]
    if any(path.name.casefold() == "gdb" or path.suffix.casefold() in {".gdbtable", ".gdbtablx"} for _, path in usable):
        return ""
    return None


def extract_rar(payload: bytes | Path, folder: Path) -> Path:
    archive_path = payload if isinstance(payload, Path) else folder / "archive.rar"
    extract_dir = folder / "rar_extracted"
    extract_dir.mkdir(parents=True, exist_ok=True)
    if isinstance(payload, bytes):
        archive_path.write_bytes(payload)

    extracted = False
    unar = shutil.which("unar")
    bsdtar = shutil.which("bsdtar")
    if unar:
        res = subprocess.run(
            [unar, "-force-overwrite", "-o", str(extract_dir), str(archive_path)],
            stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=45, check=False,
        )
        extracted = res.returncode == 0
    if not extracted and bsdtar:
        res = subprocess.run(
            [bsdtar, "-xf", str(archive_path), "-C", str(extract_dir)],
            stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=45, check=False,
        )
        extracted = res.returncode == 0
    if not extracted:
        raise ValueError("The RAR archive could not be extracted. Verify it is an unencrypted RAR archive.")

    total_size = 0
    file_count = 0
    root_resolved = extract_dir.resolve()
    for p in extract_dir.rglob("*"):
        if p.is_symlink():
            raise ValueError("The RAR archive contains unsupported symbolic links.")
        if not p.resolve().is_relative_to(root_resolved):
            raise ValueError("The RAR archive contains an unsafe member path.")
        if p.is_file():
            file_count += 1
            total_size += p.stat().st_size
            if file_count > MAX_MEMBERS or total_size > MAX_EXPANDED:
                raise ValueError(f"The RAR archive exceeds the limit ({MAX_MEMBERS} members or {MAX_EXPANDED // (1024 * 1024)} MiB).")
    return extract_dir


def resolve_extracted_tree(extract_dir: Path, folder: Path):
    all_files = [
        p for p in extract_dir.rglob("*")
        if p.is_file() and not is_ignored_member(str(p.relative_to(extract_dir)))
    ]
    if not all_files:
        raise ValueError("The archive contains no readable spatial files.")

    # 1. FileGeodatabase (.gdb directory or .gdbtable files)
    gdb_dirs = [p for p in extract_dir.rglob("*") if p.is_dir() and p.name.casefold().endswith(".gdb")]
    if gdb_dirs:
        return "gdb", gdb_dirs[0]
    if any(p.name.casefold() == "gdb" or p.suffix.casefold() == ".gdbtable" for p in all_files):
        target_gdb = folder / "source.gdb"
        target_gdb.mkdir(parents=True, exist_ok=True)
        for p in all_files:
            shutil.copy2(p, target_gdb / p.name)
        return "gdb", target_gdb

    # 2. Shapefile triplet
    shp_files = [p for p in all_files if p.suffix.casefold() == ".shp"]
    if shp_files:
        base_dir = shp_files[0].parent
        stem = shp_files[0].stem.casefold()
        found_exts = set()
        for p in base_dir.iterdir():
            if not p.is_file():
                continue
            ext = p.suffix.casefold()
            p_stem = p.stem[:-4].casefold() if ext == ".xml" and p.stem.casefold().endswith(".shp") else p.stem.casefold()
            if p_stem == stem and ext in REQUIRED | {".prj", ".cpg"}:
                shutil.copy2(p, folder / ("source" + ext))
                found_exts.add(ext)
        if REQUIRED <= found_exts:
            return "shp", folder / "source.shp"
        raise ValueError("The shapefile inside the archive needs matching .shp, .shx, and .dbf files.")

    # 3. Single vector GIS/CAD file
    for p in all_files:
        ext = p.suffix.casefold()
        if ext in SINGLE_GIS_EXTS:
            dest = folder / ("source" + ext)
            shutil.copy2(p, dest)
            return ext.lstrip("."), dest

    raise ValueError("Archive does not contain a supported spatial dataset (.gdb, .shp, .dwg, .dxf, .geojson, .gpkg, .kml).")


def unpack(payload: bytes | Path, folder: Path, filename: str = ""):
    ext = Path(filename).suffix.casefold() if filename else ""
    if isinstance(payload, Path):
        with payload.open("rb") as upload:
            signature = upload.read(4)
    else:
        signature = payload[:4]
    if ext == ".rar" or signature == b"Rar!":
        extract_dir = extract_rar(payload, folder)
        return resolve_extracted_tree(extract_dir, folder)

    if ext in {".dwg", ".dxf", ".geojson", ".json", ".gpkg", ".kml"} and signature[:2] != b"PK":
        target = folder / ("source" + ext)
        if isinstance(payload, Path):
            shutil.copyfile(payload, target)
        else:
            target.write_bytes(payload)
        return ext.lstrip("."), target

    try:
        with ZipFile(payload if isinstance(payload, Path) else io.BytesIO(payload)) as archive:
            usable = validate_zip_entries(archive.infolist())
            if ext == ".kmz" or (not detect_gdb_root(usable) and any(p.suffix.casefold() == ".kml" for _, p in usable)):
                kml_item = next((pair for pair in usable if pair[1].suffix.casefold() == ".kml"), None)
                if kml_item is None:
                    raise ValueError("The KMZ archive contains no .kml vector file.")
                target = folder / "source.kml"
                copy_member(archive, kml_item[0], target)
                return "kml", target

            gdb_root = detect_gdb_root(usable)
            if gdb_root is not None:
                target_gdb = folder / "source.gdb"
                target_gdb.mkdir(parents=True, exist_ok=True)
                prefix = gdb_root + "/" if gdb_root else ""
                extracted = 0
                for item, path in usable:
                    raw_path = str(path)
                    if prefix and not raw_path.startswith(prefix):
                        continue
                    rel = raw_path[len(prefix):] if prefix else path.name
                    if "/" in rel:
                        continue
                    copy_member(archive, item, target_gdb / rel)
                    extracted += 1
                if extracted == 0 or not ((target_gdb / "gdb").exists() or any(target_gdb.glob("*.gdbtable"))):
                    raise ValueError("The .gdb ZIP does not contain readable FileGeodatabase tables.")
                return "gdb", target_gdb

            single_gis = [pair for pair in usable if pair[1].suffix.casefold() in SINGLE_GIS_EXTS - {".kmz"}]
            if len(single_gis) == 1 and not any(p.suffix.casefold() in REQUIRED for _, p in usable):
                item, path = single_gis[0]
                s_ext = path.suffix.casefold()
                target = folder / ("source" + s_ext)
                copy_member(archive, item, target)
                return s_ext.lstrip("."), target

            stem = None
            parts = set()
            for item, path in usable:
                suffix = path.suffix.lower()
                name = str(path.with_suffix("")).casefold()
                if suffix == ".xml" and name.endswith(".shp"):
                    name = name[:-4]
                if suffix not in REQUIRED | OPTIONAL or stem not in (None, name) or suffix in parts:
                    raise ValueError("Include one Shapefile, FileGeodatabase (.gdb), CAD (.dwg/.dxf), GeoJSON, GeoPackage, or KML/KMZ.")
                stem = name
                parts.add(suffix)
                if suffix not in REQUIRED | {".prj", ".cpg"}:
                    continue
                if suffix in {".prj", ".cpg"} and item.file_size > 16_384:
                    raise ValueError("The projection or encoding declaration exceeds its size limit.")
                copy_member(archive, item, folder / ("source" + suffix))
            if not REQUIRED <= parts:
                raise ValueError("The ZIP needs matching .shp, .shx and .dbf files (or a .gdb directory).")
            return "shp", folder / "source.shp"
    except ValueError:
        raise
    except (BadZipFile, NotImplementedError, RuntimeError, OSError) as error:
        raise ValueError("The spatial archive could not be opened or verified.") from error


def headers(folder):
    shp, shx, dbf = (folder / ("source." + ext) for ext in ("shp", "shx", "dbf"))
    sizes = [shp.stat().st_size, shx.stat().st_size, dbf.stat().st_size]
    if min(sizes[:2]) < 100 or sizes[2] < 33 or (sizes[1] - 100) % 8 != 0:
        raise ValueError("The shapefile headers or index are incomplete.")
    with shp.open("rb") as shapes, shx.open("rb") as index, dbf.open("rb") as table:
        shp_header, shx_header, dbf_header = shapes.read(100), index.read(100), table.read(32)
        shape_type = struct.unpack_from("<i", shp_header, 32)[0]
        for header, size in zip((shp_header, shx_header), sizes):
            if (struct.unpack_from(">i", header)[0] != 9994
                or struct.unpack_from(">i", header, 24)[0] * 2 != size
                or struct.unpack_from("<ii", header, 28) != (1000, shape_type)):
                raise ValueError("The SHP and SHX headers must agree.")
        rows, head_size, row_size = struct.unpack_from("<IHH", dbf_header, 4)
        if not 1 <= rows <= MAX_ROWS:
            raise ValueError(f"An import must contain between 1 and {MAX_ROWS} source rows.")
        if (rows != (sizes[1] - 100) // 8 or head_size < 33 or row_size == 0
            or head_size + rows * row_size > sizes[2]):
            raise ValueError("The DBF row count and SHX index must agree.")
        end = 100
        for _ in range(rows):
            offset, words = struct.unpack(">ii", index.read(8))
            if offset * 2 != end or words < 2 or end + 8 + words * 2 > sizes[0]:
                raise ValueError("A shapefile index offset or record length is invalid.")
            shapes.seek(end)
            if struct.unpack(">ii", shapes.read(8))[1] != words:
                raise ValueError("An SHX length differs from the corresponding SHP record.")
            end += 8 + words * 2
        if end != sizes[0] or shape_type not in GEOMETRIES:
            raise ValueError("Use a complete point, multipoint, polyline or polygon shapefile.")
        return rows, shape_type


def read_encoding(folder, override):
    if override:
        return ENCODINGS.get(override.strip().upper())
    cpg = folder / "source.cpg"
    return ENCODINGS.get(cpg.read_text(encoding="utf-8-sig", errors="replace").strip().upper()) if cpg.exists() else None


def epsg_of(layer):
    srs = layer.GetSpatialRef()
    if srs is None:
        return None
    code = srs.GetAuthorityCode(None)
    if srs.GetAuthorityName(None) == "EPSG" and code and code.isdigit():
        return int(code)
    matches = {int(match.GetAuthorityCode(None)) for match, confidence in srs.FindMatches()
               if confidence >= 90 and match.GetAuthorityName(None) == "EPSG" and match.GetAuthorityCode(None)}
    return next(iter(matches)) if len(matches) == 1 else None


def ogr_geom_kind(geom_type):
    _, ogr, _ = vector_modules()
    flat = ogr.GT_Flatten(geom_type)
    dropped = bool(ogr.GT_HasZ(geom_type) or ogr.GT_HasM(geom_type))
    if flat == ogr.wkbPoint:
        return "Point", dropped
    if flat == ogr.wkbMultiPoint:
        return "MultiPoint", dropped
    if flat in (ogr.wkbLineString, ogr.wkbMultiLineString, ogr.wkbCircularString, ogr.wkbCompoundCurve):
        return "MultiLineString", dropped
    if flat in (ogr.wkbPolygon, ogr.wkbMultiPolygon, ogr.wkbCurvePolygon, ogr.wkbMultiSurface):
        return "MultiPolygon", dropped
    return None, dropped


def infer_geom_kind(layer):
    kind, dropped = ogr_geom_kind(layer.GetGeomType())
    if kind is not None:
        return kind, dropped
    layer.ResetReading()
    for _ in range(min(50, max(1, layer.GetFeatureCount()))):
        f = layer.GetNextFeature()
        if f is None:
            break
        g = f.GetGeometryRef()
        if g is not None and not g.IsEmpty():
            k, d = ogr_geom_kind(g.GetGeometryType())
            if k is not None:
                layer.ResetReading()
                return k, d
    layer.ResetReading()
    return None, dropped


def format_field_value(feature, position: int, ftype: str):
    if ftype == "date":
        raw = feature.GetField(position)
        if raw is None:
            return None
        try:
            y, m, d, *_ = feature.GetFieldAsDateTime(position)
            if y > 0:
                return f"{y:04d}-{m:02d}-{d:02d}"
        except (RuntimeError, TypeError, ValueError):
            pass
        if isinstance(raw, str):
            raw.encode("utf-8", errors="strict")
            return raw.replace("/", "-")[:10]
        return None
    value = feature.GetField(position)
    if isinstance(value, float) and not math.isfinite(value):
        raise ValueError("Non-finite numeric value.")
    if isinstance(value, (bytes, bytearray)):
        value = value.hex()
    if isinstance(value, str):
        value.encode("utf-8", errors="strict")
    return value


def extract_features_from_layer(layer, result, count_limit=MAX_ROWS):
    _, ogr, field_types = vector_modules()
    definition = layer.GetLayerDefn()
    if definition.GetFieldCount() > MAX_FIELDS:
        raise ValueError(f"Use a layer with at most {MAX_FIELDS} attribute fields.")
    names = set()
    for index in range(definition.GetFieldCount()):
        field = definition.GetFieldDefn(index)
        raw_name = (field.GetName() or f"field_{index + 1}").strip()[:63]
        candidate = raw_name
        suffix = 1
        while candidate.casefold() in names:
            suffix += 1
            candidate = f"{raw_name[:58]}_{suffix}"
        names.add(candidate.casefold())
        result["fields"].append({"name": candidate, "type": field_types.get(field.GetType(), "text"), "pos": index})

    used = 0
    layer.ResetReading()
    while True:
        feature = layer.GetNextFeature()
        if feature is None:
            break
        if len(result["rows"]) >= count_limit:
            raise ValueError(f"An import must contain at most {count_limit} source rows.")
        row = {"rowNo": len(result["rows"]) + 1, "values": {}, "geometry": None, "issue": None}
        try:
            for field in result["fields"]:
                row["values"][field["name"]] = format_field_value(feature, field["pos"], field["type"])
            shape = feature.GetGeometryRef()
            if shape is None or shape.IsEmpty():
                row["issue"] = "Source geometry is missing."
            elif shape.WkbSize() > 320_000:
                row["issue"] = "Source geometry exceeds the per-row size limit."
            else:
                linear = shape.GetLinearGeometry(4.0) if ogr.GT_IsNonLinear(shape.GetGeometryType()) else shape
                linear.FlattenTo2D()
                row["geometry"] = linear.ExportToWkt()
        except (RuntimeError, ValueError, UnicodeError):
            row["values"] = {}
            row["issue"] = "Source record contains invalid geometry or attribute values."
        used += len(json.dumps(row, ensure_ascii=False).encode("utf-8"))
        if used > MAX_RESPONSE - 65_536:
            raise ValueError("The decoded spatial file exceeds the preview payload limit.")
        result["rows"].append(row)

    for f in result["fields"]:
        f.pop("pos", None)


def decode_cad_import(kind: str, target_path: Path, folder: Path, override_srid, override_encoding):
    gdal, ogr, _ = vector_modules()
    raw_bytes = target_path.read_bytes()
    if len(raw_bytes) > MAX_CAD_UPLOAD:
        raise ValueError(f"Upload a CAD drawing of at most {MAX_CAD_UPLOAD // (1024 * 1024)} MiB.")
    driver = "DXF"
    read_path = target_path
    if kind == "dwg":
        sig = raw_bytes[:6]
        if sig not in DWG_VERSIONS:
            raise ValueError("Use AutoCAD DWG (AC1015–AC1032) or ASCII DXF.")
        if sig == b"AC1015":
            driver = "CAD"
        else:
            dxf_out = folder / "converted.dxf"
            convert_dwg_to_dxf(target_path, dxf_out, str(folder))
            read_path = dxf_out
            driver = "DXF"
    elif raw_bytes.startswith(b"AutoCAD Binary DXF"):
        raise ValueError("Binary DXF is unsupported. Export ASCII DXF.")

    gdal.SetConfigOption("DXF_FEATURE_LIMIT_PER_BLOCK", "500")
    dataset = gdal.OpenEx(str(read_path), gdal.OF_VECTOR | gdal.OF_READONLY, allowed_drivers=[driver])
    if dataset is None and kind == "dwg" and driver == "CAD":
        dxf_out = folder / "converted.dxf"
        convert_dwg_to_dxf(target_path, dxf_out, str(folder))
        read_path = dxf_out
        driver = "DXF"
        dataset = gdal.OpenEx(str(read_path), gdal.OF_VECTOR | gdal.OF_READONLY, allowed_drivers=["DXF"])
    if dataset is None:
        raise ValueError("GDAL could not open the CAD drawing.")

    encoding = (ENCODINGS.get(override_encoding.strip().upper()) if override_encoding else "UTF-8") or "UTF-8"
    rows_raw = []
    geom_counts = {"MultiPolygon": 0, "MultiLineString": 0, "Point": 0, "MultiPoint": 0}
    within_egypt = True
    has_any_coords = False
    for layer in dataset:
        for feature in layer:
            if driver == "DXF" and (feature.GetField("PaperSpace") or (feature.GetStyleString() or "").startswith("LABEL(")):
                continue
            geom = feature.GetGeometryRef()
            if geom is None or geom.IsEmpty():
                continue
            linear = geom.GetLinearGeometry(4.0)
            linear.FlattenTo2D()
            # Closed polyline in DXF may come as LineString with start == end; promote closed 4+ vertex ring to Polygon
            flat = ogr.GT_Flatten(linear.GetGeometryType())
            if flat == ogr.wkbLineString and linear.GetPointCount() >= 4:
                p0, p1 = linear.GetPoint(0), linear.GetPoint(linear.GetPointCount() - 1)
                if math.hypot(p0[0] - p1[0], p0[1] - p1[1]) < 1e-4:
                    ring = ogr.Geometry(ogr.wkbLinearRing)
                    for i in range(linear.GetPointCount()):
                        pt = linear.GetPoint(i)
                        ring.AddPoint_2D(pt[0], pt[1])
                    ring.CloseRings()
                    poly = ogr.Geometry(ogr.wkbPolygon)
                    poly.AddGeometry(ring)
                    if poly.IsValid() and poly.GetArea() > 1e-4:
                        linear = poly
            k, _ = ogr_geom_kind(linear.GetGeometryType())
            if k is None:
                continue
            env = linear.GetEnvelope()
            has_any_coords = True
            if not (450_000 <= env[0] <= 950_000 and 500_000 <= env[2] <= 1_200_000):
                within_egypt = False
            geom_counts[k] = geom_counts.get(k, 0) + 1
            layer_name = (feature.GetField("Layer") if driver == "DXF" else layer.GetName()) or "0"
            handle = str(feature.GetField("EntityHandle") if driver == "DXF" else "")
            rows_raw.append((k, {"cad_layer": str(layer_name)[:80], "entity_handle": handle[:40]}, linear.ExportToWkt()))
            if len(rows_raw) > MAX_ROWS:
                raise ValueError(f"CAD import exceeds {MAX_ROWS} vector entities.")

    if not rows_raw:
        raise ValueError("The CAD drawing contains no supported spatial geometries.")

    dominant = max(geom_counts.items(), key=lambda kv: kv[1])[0]
    srid = override_srid or (22992 if has_any_coords and within_egypt else None)
    rows = []
    for idx, (k, vals, wkt_str) in enumerate(rows_raw, start=1):
        issue = None if k == dominant else f"Skipped {k} while layer targets {dominant}."
        rows.append({"rowNo": idx, "values": vals, "geometry": wkt_str if issue is None else None, "issue": issue})

    result = {
        "sourceSrid": srid,
        "encoding": encoding,
        "geometryType": dominant,
        "droppedDimensions": False,
        "total": len(rows),
        "fields": [{"name": "cad_layer", "type": "text"}, {"name": "entity_handle", "type": "text"}],
        "rows": rows if (srid and encoding) else [],
    }
    return result


def decode(payload, override_srid, override_encoding, requested_layer="", filename=""):
    gdal, ogr, _ = vector_modules()
    with TemporaryDirectory(prefix="acud-shape-") as scratch:
        folder = Path(scratch)
        kind, target_path = unpack(payload, folder, filename)

        if kind in ("dwg", "dxf"):
            return decode_cad_import(kind, target_path, folder, override_srid, override_encoding)

        if kind == "gdb":
            dataset = gdal.OpenEx(
                str(target_path),
                gdal.OF_VECTOR | gdal.OF_READONLY,
                allowed_drivers=["OpenFileGDB", "FileGDB"],
            )
            if dataset is None:
                raise ValueError("GDAL OpenFileGDB could not open the FileGeodatabase archive.")
            spatial_layers = []
            for idx in range(dataset.GetLayerCount()):
                cand = dataset.GetLayer(idx)
                if cand is None or cand.GetGeomType() == ogr.wkbNone:
                    continue
                gkind, _ = infer_geom_kind(cand)
                if gkind is not None:
                    spatial_layers.append(cand)
            if not spatial_layers:
                raise ValueError("The FileGeodatabase contains no vector Point, Line, or Polygon feature classes.")
            if requested_layer:
                layer = next((l for l in spatial_layers if l.GetName() == requested_layer), None)
                if layer is None:
                    names = ", ".join(l.GetName() for l in spatial_layers)
                    raise ValueError(f"Layer '{requested_layer}' was not found. Available spatial layers: {names}.")
            else:
                layer = next((l for l in spatial_layers if l.GetFeatureCount() > 0), spatial_layers[0])
            count = layer.GetFeatureCount()
            if not 1 <= count <= MAX_ROWS:
                raise ValueError(f"Layer '{layer.GetName()}' has {count} rows; allowed range is 1 to {MAX_ROWS}.")
            geom_kind, dropped_dims = infer_geom_kind(layer)
            if not geom_kind:
                raise ValueError("Unsupported FileGeodatabase geometry type.")
            encoding = (ENCODINGS.get(override_encoding.strip().upper()) if override_encoding else "UTF-8") or "UTF-8"
            srid = override_srid or epsg_of(layer)
        elif kind == "shp":
            count, shape_type = headers(folder)
            encoding = read_encoding(folder, override_encoding)
            if override_encoding and not encoding:
                raise ValueError("The selected DBF encoding is unsupported.")
            dataset = gdal.OpenEx(
                str(target_path),
                gdal.OF_VECTOR | gdal.OF_READONLY,
                allowed_drivers=["ESRI Shapefile"],
                open_options=["ENCODING=" + (encoding or "")],
            )
            if dataset is None:
                raise ValueError("GDAL could not read the shapefile.")
            layer = dataset.GetLayer(0)
            srid = override_srid or epsg_of(layer)
            geom_kind = GEOMETRIES[shape_type]
            dropped_dims = shape_type > 10
        elif kind in ("geojson", "json", "gpkg", "kml"):
            drivers = ["GPKG"] if kind == "gpkg" else ["GeoJSON", "GeoJSONSeq"] if kind in ("geojson", "json") else ["LIBKML", "KML"]
            dataset = gdal.OpenEx(str(target_path), gdal.OF_VECTOR | gdal.OF_READONLY, allowed_drivers=drivers)
            if dataset is None:
                raise ValueError(f"GDAL could not read the {kind.upper()} file.")
            spatial_layers = []
            for idx in range(dataset.GetLayerCount()):
                cand = dataset.GetLayer(idx)
                if cand is None or cand.GetGeomType() == ogr.wkbNone:
                    continue
                gkind, _ = infer_geom_kind(cand)
                if gkind is not None:
                    spatial_layers.append(cand)
            if not spatial_layers:
                raise ValueError(f"The {kind.upper()} file contains no Point, Line, or Polygon features.")
            if requested_layer:
                layer = next((l for l in spatial_layers if l.GetName() == requested_layer), None)
                if layer is None:
                    names = ", ".join(l.GetName() for l in spatial_layers)
                    raise ValueError(f"Layer '{requested_layer}' was not found. Available spatial layers: {names}.")
            else:
                layer = next((l for l in spatial_layers if l.GetFeatureCount() > 0), spatial_layers[0])
            count = layer.GetFeatureCount(force=1)
            if not 1 <= count <= MAX_ROWS:
                raise ValueError(f"Layer '{layer.GetName()}' has {count} features; allowed range is 1 to {MAX_ROWS}.")
            geom_kind, dropped_dims = infer_geom_kind(layer)
            if not geom_kind:
                raise ValueError("Unsupported vector geometry type.")
            encoding = (ENCODINGS.get(override_encoding.strip().upper()) if override_encoding else "UTF-8") or "UTF-8"
            srid = override_srid or epsg_of(layer) or (4326 if kind in ("geojson", "json", "kml") else None)
        else:
            raise ValueError("Unsupported spatial format.")

        result = {
            "sourceSrid": srid,
            "encoding": encoding,
            "geometryType": geom_kind,
            "droppedDimensions": dropped_dims,
            "total": count,
            "fields": [],
            "rows": [],
        }
        # Source bytes stay staged when the operator needs to specify missing metadata.
        if not srid or not encoding:
            return result

        extract_features_from_layer(layer, result, MAX_ROWS)
        return result


def receive_upload(stream, target, length):
    while length:
        chunk = stream.read(min(length, 1024 * 1024))
        if not chunk:
            raise ValueError("The uploaded file was incomplete.")
        target.write(chunk)
        length -= len(chunk)


class Handler(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(120)

    def send_json(self, status, value):
        payload = json.dumps(value, ensure_ascii=False, allow_nan=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self):
        self.send_json(200 if self.path == "/health" else 404, {})

    def do_POST(self):
        route = urlsplit(self.path)
        if route.path == "/extract-text":
            self.read_document(parse_qs(route.query))
            return
        if route.path == "/cad":
            self.read_cad(parse_qs(route.query))
            return
        if route.path != "/decode":
            self.send_json(404, {})
            return
        if not SLOTS.acquire(blocking=False):
            self.send_json(503, {"message": "Spatial file reader is busy. Try the saved upload again."})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 1 <= length <= MAX_UPLOAD:
                self.send_json(413, {"message": "Upload a file or archive of at most 250 MiB."})
                return
            query = parse_qs(route.query)
            srid = query.get("srid", [""])[0]
            if srid and not re.fullmatch(r"[1-9][0-9]{0,5}", srid):
                raise ValueError("Supply a supported positive EPSG code.")
            encoding = query.get("encoding", [""])[0]
            layer_name = query.get("layer", [""])[0]
            filename = query.get("filename", [""])[0]
            with TemporaryDirectory(prefix="acud-upload-") as upload:
                path = Path(upload) / "source"
                with path.open("wb") as target:
                    receive_upload(self.rfile, target, length)
                decoded = decode(path, int(srid) if srid else None, encoding, layer_name, filename)
            self.send_json(200, decoded)
        except (ValueError, OSError, RuntimeError, UnicodeError, struct.error) as error:
            message = str(error) if isinstance(error, ValueError) else f"The spatial file could not be decoded ({type(error).__name__})."
            self.send_json(422, {"message": message})
        finally:
            SLOTS.release()

    def read_document(self, query):
        if not SLOTS.acquire(blocking=False):
            self.send_json(503, {"message": "Document reader is busy."})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 1 <= length <= MAX_DOCUMENT_BYTES:
                self.send_json(413, {"message": "Document is empty or too large to index."})
                return
            source = self.rfile.read(length)
            if len(source) != length:
                raise ValueError("Incomplete document body.")
            self.send_json(200, extract_document(query.get("filename", [""])[0], source))
        except Exception as error:
            self.send_json(422, {"message": "Unable to extract document text.", "type": type(error).__name__})
        finally:
            SLOTS.release()

    def read_cad(self, query):
        if not CAD_SLOTS.acquire(blocking=False):
            self.send_json(503, {"message": "CAD reader is busy."})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 1 <= length <= MAX_CAD_UPLOAD:
                self.send_json(413, {"message": f"Upload a drawing of at most {MAX_CAD_UPLOAD // (1024 * 1024)} MiB."})
                return
            extension = query.get("format", [""])[0]
            srid = query.get("srid", ["0"])[0]
            units = query.get("units", [""])[0]
            if (extension not in {"dxf", "dwg"} or not re.fullmatch(r"0|[1-9][0-9]{0,5}", srid)
                    or (srid != "0" and units not in UNIT_METRES and units != "deg")):
                raise ValueError("Invalid CAD format, EPSG code or drawing units.")
            with TemporaryDirectory(prefix="cad-") as directory:
                source = Path(directory) / ("reference." + extension)
                with source.open("wb") as target:
                    receive_upload(self.rfile, target, length)
                result = subprocess.run([sys.executable, str(Path(__file__).with_name("cad.py")),
                                         extension, srid, units, directory, str(source)],
                                        stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=60, check=False)
            if result.returncode not in {0, 2} or not 0 < len(result.stdout) < MAX_RESPONSE:
                raise ValueError("The drawing could not be decoded within the preview limits.")
            self.send_json(200 if result.returncode == 0 else 422, json.loads(result.stdout))
        except subprocess.TimeoutExpired:
            self.send_json(422, {"message": "CAD decoding timed out. Export a smaller drawing."})
        except (ValueError, OSError):
            self.send_json(422, {"message": "The drawing could not be decoded. Check the file and its format."})
        finally:
            CAD_SLOTS.release()


if __name__ == "__main__":
    ThreadingHTTPServer((environ.get("ACUD_WORKER_HOST", "0.0.0.0"), 8091), Handler).serve_forever()
