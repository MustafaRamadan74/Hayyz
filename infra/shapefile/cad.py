"""Read bounded CAD reference vectors in a short-lived GDAL process."""
import json
import math
import os
from pathlib import Path
import re
import resource
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

_CAD_MB = max(8, min(250, int(os.environ.get("ACUD_MAX_CAD_MB", "250") or "250")))
MAX_CAD_UPLOAD = _CAD_MB * 1024 * 1024
MAX_VECTORS = 25_000
MAX_VERTICES = 500_000
MAX_LAYERS = 256
MAX_ENTITIES = 50_000
UNIT_METRES = {"m": 1, "mm": .001, "cm": .01, "ft": .3048, "in": .0254}
DXF_UNITS = {1: "in", 2: "ft", 4: "mm", 5: "cm", 6: "m"}
DWG_VERSIONS = {
    b"AC1015": "DWG R2000",
    b"AC1018": "DWG 2004 (AC1018)",
    b"AC1021": "DWG 2007 (AC1021)",
    b"AC1024": "DWG 2010 (AC1024)",
    b"AC1027": "DWG 2013 (AC1027)",
    b"AC1032": "DWG 2018-2024 (AC1032)",
}


def declared_units(payload):
    header = payload[:262144]
    match = re.search(rb"(?m)^\s*9\s*\r?\n\$INSUNITS\s*\r?\n[ \t]*70[ \t]*\r?\n[ \t]*(\d+)[ \t]*\r?$", header)
    return DXF_UNITS.get(int(match[1])) if match else None


def projector(srid, units):
    from osgeo import osr

    if not srid:
        return lambda x, y: [x, y]
    source = osr.SpatialReference()
    try:
        source.ImportFromEPSG(srid)
    except RuntimeError as error:
        raise ValueError("The source EPSG code is unavailable.") from error
    target = osr.SpatialReference()
    target.ImportFromEPSG(22992)
    for crs in (source, target):
        crs.SetAxisMappingStrategy(osr.OAMS_TRADITIONAL_GIS_ORDER)
    if source.IsProjected() and units in UNIT_METRES:
        factor = UNIT_METRES[units] / source.GetLinearUnits()
    elif source.IsGeographic() and units == "deg":
        factor = math.pi / (180 * source.GetAngularUnits())
    else:
        raise ValueError("The chosen drawing units do not match the source CRS.")
    transform = osr.CoordinateTransformation(source, target)

    def project(x, y):
        try:
            return list(transform.TransformPoint(x * factor, y * factor)[:2])
        except RuntimeError as error:
            raise ValueError("A drawing coordinate is outside the source CRS.") from error

    return project


def read_shapes(geometry):
    from osgeo import ogr

    kind = ogr.GT_Flatten(geometry.GetGeometryType())
    if kind == ogr.wkbPoint:
        yield [geometry.GetPoint(0)]
    elif kind in (ogr.wkbLineString, ogr.wkbLinearRing):
        yield [geometry.GetPoint(i) for i in range(geometry.GetPointCount())]
    elif kind in (ogr.wkbPolygon, ogr.wkbMultiPolygon, ogr.wkbMultiLineString,
                  ogr.wkbMultiPoint, ogr.wkbGeometryCollection):
        for index in range(geometry.GetGeometryCount()):
            yield from read_shapes(geometry.GetGeometryRef(index))


def convert_dwg_to_dxf(source_dwg: Path, target_dxf: Path, directory: str) -> None:
    search_path = os.defpath + ":/usr/local/bin"
    converter = shutil.which("dwg2dxf", path=search_path) or "/usr/local/bin/dwg2dxf"
    try:
        completed = subprocess.run(
            [converter, "-y", "-o", str(target_dxf), str(source_dwg)],
            cwd=directory,
            env={"PATH": search_path, "HOME": directory},
            stdout=subprocess.DEVNULL,
            stderr=subprocess.PIPE,
            timeout=35,
            check=False,
        )
    except subprocess.TimeoutExpired as error:
        raise ValueError("DWG conversion timed out. Export a smaller drawing.") from error
    except OSError as error:
        raise ValueError("DWG converter is unavailable in this environment.") from error
    if completed.returncode != 0 or not target_dxf.exists() or target_dxf.stat().st_size == 0:
        raise ValueError("The DWG drawing could not be converted or opened.")


def decode(payload, extension, srid, units, directory):
    from osgeo import gdal

    driver = "DXF"
    format_label = "ASCII DXF"
    path = Path(directory) / ("reference." + extension)
    if isinstance(payload, Path):
        path = payload
        with path.open("rb") as source:
            header = source.read(262144)
    else:
        header = payload[:262144]
        path.write_bytes(payload)
    dxf_payload = None
    if extension == "dwg":
        signature = header[:6]
        if signature not in DWG_VERSIONS:
            revision = signature.decode("ascii") if re.fullmatch(rb"AC[0-9]{4}", signature) else "unrecognized"
            raise ValueError(f"DWG version {revision} is unsupported. Use AutoCAD DWG (AC1015–AC1032) or ASCII DXF.")
        format_label = DWG_VERSIONS[signature]
        if signature == b"AC1015":
            driver = "CAD"
        else:
            converted = Path(directory) / "converted.dxf"
            convert_dwg_to_dxf(path, converted, directory)
            path = converted
            with converted.open("rb") as source:
                dxf_payload = source.read(262144)
            driver = "DXF"
    else:
        if header.startswith(b"AutoCAD Binary DXF"):
            raise ValueError("Binary DXF is unsupported. Export ASCII DXF.")
        dxf_payload = header
    gdal.SetConfigOption("DXF_FEATURE_LIMIT_PER_BLOCK", "500")
    dataset = gdal.OpenEx(str(path), gdal.OF_VECTOR, allowed_drivers=[driver])
    if dataset is None and extension == "dwg" and driver == "CAD":
        converted = Path(directory) / "converted.dxf"
        convert_dwg_to_dxf(path, converted, directory)
        path = converted
        with converted.open("rb") as source:
                dxf_payload = source.read(262144)
        driver = "DXF"
        dataset = gdal.OpenEx(str(path), gdal.OF_VECTOR, allowed_drivers=["DXF"])
    if dataset is None:
        raise ValueError("The drawing could not be opened.")
    project = projector(srid, units)
    layers, vector_count, vertex_count, entity_count, ignored = {}, 0, 0, 0, 0
    for layer in dataset:
        for feature in layer:
            entity_count += 1
            if entity_count > MAX_ENTITIES:
                raise ValueError(f"The drawing exceeds the {MAX_ENTITIES:,} entity limit.")
            if driver == "DXF" and (feature.GetField("PaperSpace")):
                ignored += 1
                continue
            name = feature.GetField("Layer") if driver == "DXF" else layer.GetName()
            name = (name or "0").strip()
            if len(name) > 120 or not name or any(ord(c) < 32 for c in name):
                raise ValueError("A drawing layer has an invalid name.")
            geometry = feature.GetGeometryRef()
            if geometry is None or geometry.IsEmpty():
                ignored += 1
                continue
            if geometry.WkbSize() > 2_000_000:
                raise ValueError("A drawing entity exceeds the geometry limit.")
            shape = geometry.GetLinearGeometry(4.0)
            if shape.WkbSize() > 2_000_000:
                raise ValueError("A drawing curve exceeds the geometry limit.")
            text = feature.GetField("Text") if driver == "DXF" and feature.GetFieldIndex("Text") >= 0 else None
            count_before = vector_count
            for points in read_shapes(shape):
                vector_count += 1
                vertex_count += len(points)
                if vector_count > MAX_VECTORS or vertex_count > MAX_VERTICES or (name not in layers and len(layers) >= MAX_LAYERS):
                    raise ValueError(
                        f"The drawing exceeds {MAX_LAYERS} layers, {MAX_VECTORS:,} vectors or {MAX_VERTICES:,} vertices. Export the working area."
                    )
                if not all(math.isfinite(v) and abs(v) <= 1e10 for point in points for v in point[:2]):
                    raise ValueError("A drawing coordinate is outside the supported range.")
                positions = [project(x, y) for x, y, *_ in points]
                if not all(math.isfinite(v) and abs(v) <= 1e10 for point in positions for v in point):
                    raise ValueError("A drawing coordinate is outside the target grid.")
                if positions:
                    content = layers.setdefault(name, {"paths": [], "labels": []})
                    if isinstance(text, str) and text.strip():
                        content["labels"].append({"text": text[:1024], "position": positions[0]})
                    else:
                        content["paths"].append(positions)
            ignored += int(count_before == vector_count)
    if not layers:
        raise ValueError("The drawing has no supported model-space points or lines.")
    return {"format": format_label,
            "declaredUnits": declared_units(dxf_payload) if dxf_payload is not None else None,
            "projected": bool(srid), "ignored": ignored,
            "layers": [{"name": name, **content} for name, content in sorted(layers.items())]}


if __name__ == "__main__":
    try:
        extension, srid, units, directory, *source = sys.argv[1:]
        resource.setrlimit(resource.RLIMIT_CPU, (30, 35))
        from osgeo import gdal, osr

        gdal.UseExceptions()
        osr.UseExceptions()
        payload = Path(source[0]) if source else sys.stdin.buffer.read(MAX_CAD_UPLOAD)
        value = decode(payload, extension, int(srid), units, directory)
        sys.stdout.write(json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":")))
    except ValueError as error:
        sys.stdout.write(json.dumps({"message": str(error)}))
        sys.exit(2)
    except (OSError, RuntimeError, UnicodeError):
        sys.stdout.write(json.dumps({"message": "The drawing could not be decoded or projected."}))
        sys.exit(2)
