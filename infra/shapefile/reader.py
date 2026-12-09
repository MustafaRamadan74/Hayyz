"""Internal, bounded ESRI Shapefile & FileGeodatabase (.gdb) decoder. The API owns staging and authorization."""
import io
import json
import math
from os import environ
from pathlib import Path, PurePosixPath
import re
import stat
import struct
import subprocess
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from tempfile import TemporaryDirectory
from threading import BoundedSemaphore
from urllib.parse import parse_qs, urlsplit
from zipfile import BadZipFile, ZipFile

from osgeo import gdal, ogr
from cad import MAX_CAD_UPLOAD, UNIT_METRES

MAX_UPLOAD = 100 * 1024 * 1024
MAX_EXPANDED = 250 * 1024 * 1024
MAX_RESPONSE = 64 * 1024 * 1024
MAX_MEMBERS = 250
MAX_ROWS = 10_000
MAX_FIELDS = 64
REQUIRED = {".shp", ".shx", ".dbf"}
OPTIONAL = {".prj", ".cpg", ".sbn", ".sbx", ".qix", ".xml"}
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
FIELD_TYPES = {
    ogr.OFTInteger: "integer",
    ogr.OFTInteger64: "integer",
    ogr.OFTReal: "number",
    ogr.OFTDate: "date",
    ogr.OFTDateTime: "date",
    ogr.OFTString: "text",
}
SLOTS = BoundedSemaphore(2)
CAD_SLOTS = BoundedSemaphore(2)

gdal.UseExceptions()
gdal.SetConfigOption("SHAPE_RESTORE_SHX", "NO")
gdal.SetConfigOption("OGR_ORGANIZE_POLYGONS", "ONLY_CCW")


def is_ignored_member(raw: str) -> bool:
    segments = [seg for seg in raw.strip("/").split("/") if seg]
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


def unpack(payload, folder: Path):
    try:
        with ZipFile(io.BytesIO(payload)) as archive:
            usable = validate_zip_entries(archive.infolist())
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
                return "gdb"

            stem = None
            parts = set()
            for item, path in usable:
                suffix = path.suffix.lower()
                name = str(path.with_suffix("")).casefold()
                if suffix == ".xml" and name.endswith(".shp"):
                    name = name[:-4]
                if suffix not in REQUIRED | OPTIONAL or stem not in (None, name) or suffix in parts:
                    raise ValueError("Include one Shapefile (.shp, .shx, .dbf) or FileGeodatabase (.gdb/) in the ZIP.")
                stem = name
                parts.add(suffix)
                if suffix not in REQUIRED | {".prj", ".cpg"}:
                    continue
                if suffix in {".prj", ".cpg"} and item.file_size > 16_384:
                    raise ValueError("The projection or encoding declaration exceeds its size limit.")
                copy_member(archive, item, folder / ("source" + suffix))
            if not REQUIRED <= parts:
                raise ValueError("The ZIP needs matching .shp, .shx and .dbf files (or a .gdb directory).")
            return "shp"
    except ValueError:
        raise
    except (BadZipFile, NotImplementedError, RuntimeError, OSError) as error:
        raise ValueError("The ZIP archive could not be opened or verified.") from error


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
    flat = ogr.GT_Flatten(geom_type)
    dropped = bool(ogr.GT_HasZ(geom_type) or ogr.GT_HasM(geom_type))
    if flat == ogr.wkbPoint:
        return "Point", dropped
    if flat == ogr.wkbMultiPoint:
        return "MultiPoint", dropped
    if flat in (ogr.wkbLineString, ogr.wkbMultiLineString):
        return "MultiLineString", dropped
    if flat in (ogr.wkbPolygon, ogr.wkbMultiPolygon):
        return "MultiPolygon", dropped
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


def decode(payload, override_srid, override_encoding, requested_layer=""):
    with TemporaryDirectory(prefix="acud-shape-") as scratch:
        folder = Path(scratch)
        kind = unpack(payload, folder)
        if kind == "gdb":
            dataset = gdal.OpenEx(
                str(folder / "source.gdb"),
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
                gkind, _ = ogr_geom_kind(cand.GetGeomType())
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
            geom_kind, dropped_dims = ogr_geom_kind(layer.GetGeomType())
            if not geom_kind:
                raise ValueError("Unsupported FileGeodatabase geometry type.")
            encoding = (ENCODINGS.get(override_encoding.strip().upper()) if override_encoding else "UTF-8") or "UTF-8"
            srid = override_srid or epsg_of(layer)
        else:
            count, shape_type = headers(folder)
            encoding = read_encoding(folder, override_encoding)
            if override_encoding and not encoding:
                raise ValueError("The selected DBF encoding is unsupported.")
            dataset = gdal.OpenEx(
                str(folder / "source.shp"),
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

        definition = layer.GetLayerDefn()
        if definition.GetFieldCount() > MAX_FIELDS:
            raise ValueError(f"Use a layer with at most {MAX_FIELDS} attribute fields.")
        names = set()
        for index in range(definition.GetFieldCount()):
            field = definition.GetFieldDefn(index)
            name = field.GetName()
            normalized = name.casefold()
            if normalized in names or not name or len(name) > 63:
                raise ValueError("Attribute field names must be non-empty and distinct.")
            names.add(normalized)
            result["fields"].append({"name": name, "type": FIELD_TYPES.get(field.GetType(), "text")})

        used = 0
        layer.ResetReading()
        for index in range(count):
            row = {"rowNo": index + 1, "values": {}, "geometry": None, "issue": None}
            try:
                feature = layer.GetNextFeature()
                if feature is None:
                    row["issue"] = "Source record is missing or unreadable."
                else:
                    for position, field in enumerate(result["fields"]):
                        row["values"][field["name"]] = format_field_value(feature, position, field["type"])
                    shape = feature.GetGeometryRef()
                    if shape is None or shape.IsEmpty():
                        row["issue"] = "Source geometry is missing."
                    elif shape.WkbSize() > 320_000:
                        row["issue"] = "Source geometry exceeds the per-row size limit."
                    else:
                        shape.FlattenTo2D()
                        row["geometry"] = shape.ExportToWkt()
            except (RuntimeError, ValueError, UnicodeError):
                row["values"] = {}
                row["issue"] = "Source record contains invalid geometry or attribute values."
            used += len(json.dumps(row, ensure_ascii=False).encode("utf-8"))
            if used > MAX_RESPONSE - 65_536:
                raise ValueError("The decoded spatial file exceeds the preview payload limit.")
            result["rows"].append(row)
        return result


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
                self.send_json(413, {"message": "Upload a ZIP of at most 100 MiB."})
                return
            query = parse_qs(route.query)
            srid = query.get("srid", [""])[0]
            if srid and not re.fullmatch(r"[1-9][0-9]{0,5}", srid):
                raise ValueError("Supply a supported positive EPSG code.")
            encoding = query.get("encoding", [""])[0]
            layer_name = query.get("layer", [""])[0]
            payload = self.rfile.read(length)
            if len(payload) != length:
                raise ValueError("The uploaded ZIP was incomplete.")
            self.send_json(200, decode(payload, int(srid) if srid else None, encoding, layer_name))
        except (ValueError, OSError, RuntimeError, UnicodeError, struct.error) as error:
            message = str(error) if isinstance(error, ValueError) else f"The spatial archive could not be decoded ({type(error).__name__})."
            self.send_json(422, {"message": message})
        finally:
            SLOTS.release()

    def read_cad(self, query):
        if not CAD_SLOTS.acquire(blocking=False):
            self.send_json(503, {"message": "CAD reader is busy."})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 1 <= length <= MAX_CAD_UPLOAD:
                self.send_json(413, {"message": "Upload a drawing of at most 8 MiB."})
                return
            extension = query.get("format", [""])[0]
            srid = query.get("srid", ["0"])[0]
            units = query.get("units", [""])[0]
            if (extension not in {"dxf", "dwg"} or not re.fullmatch(r"0|[1-9][0-9]{0,5}", srid)
                    or (srid != "0" and units not in UNIT_METRES and units != "deg")):
                raise ValueError("Invalid CAD format, EPSG code or drawing units.")
            payload = self.rfile.read(length)
            if len(payload) != length:
                raise ValueError("The uploaded drawing was incomplete.")
            with TemporaryDirectory(prefix="cad-") as directory:
                result = subprocess.run([sys.executable, str(Path(__file__).with_name("cad.py")),
                                         extension, srid, units, directory], input=payload,
                                        stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=20, check=False)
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
