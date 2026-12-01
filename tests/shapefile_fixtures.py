
"""Create small standard Shapefile ZIP fixtures for the disposable browser run."""
from pathlib import Path
import struct
import sys
from zipfile import ZIP_DEFLATED, ZipFile

WGS84 = ('GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563,'
         'AUTHORITY["EPSG","7030"]],AUTHORITY["EPSG","6326"]],PRIMEM["Greenwich",0],'
         'UNIT["degree",0.0174532925199433],AUTHORITY["EPSG","4326"]]')


def header(length, kind, bounds):
    return struct.pack(">7i", 9994, 0, 0, 0, 0, 0, length // 2) + struct.pack("<2i8d", 1000, kind, *bounds, 0, 0, 0, 0)


def box(points):
    x, y = zip(*points)
    return min(x), min(y), max(x), max(y)


def polygon(points):
    return (struct.pack("<i4d3i", 5, *box(points), 1, len(points), 0)
            + b"".join(struct.pack("<2d", *point) for point in points))


def point(coords):
    return struct.pack("<i2d", 1, *coords)


def dbf(fields, rows, encoding):
    head_len = 33 + 32 * len(fields)
    record_len = 1 + sum(width for _, width in fields)
    metadata = struct.pack("<4BI2H", 3, 126, 12, 1, len(rows), head_len, record_len) + bytes(20)
    descriptors = bytearray()
    for name, width in fields:
        descriptors.extend(name.encode("ascii").ljust(11, bytes(1)) + b"C" + bytes(4) + bytes((width, 0)) + bytes(14))
    records = bytearray()
    for row in rows:
        records.extend(b" ")
        for value, (_, width) in zip(row, fields, strict=True):
            encoded = value.encode(encoding)
            assert len(encoded) <= width
            records.extend(encoded.ljust(width, b" "))
    return metadata + descriptors + bytes([13]) + records + bytes([26])


def make_zip(path, kind, coords, fields, rows, encoding, include_metadata):
    payloads = [polygon(item) if kind == 5 else point(item) for item in coords]
    bounds = box([p for ring in coords for p in ring] if kind == 5 else coords)
    offset = 100
    shp_records = []
    shx_records = []
    for number, data in enumerate(payloads, 1):
        shp_records.append(struct.pack(">2i", number, len(data) // 2) + data)
        shx_records.append(struct.pack(">2i", offset // 2, len(data) // 2))
        offset += 8 + len(data)
    with ZipFile(path, "w", ZIP_DEFLATED) as archive:
        archive.writestr("survey.shp", header(offset, kind, bounds) + b"".join(shp_records))
        archive.writestr("survey.shx", header(100 + 8 * len(payloads), kind, bounds) + b"".join(shx_records))
        archive.writestr("survey.dbf", dbf(fields, rows, encoding))
        if include_metadata:
            archive.writestr("survey.prj", WGS84)
            archive.writestr("survey.cpg", "1256" if encoding == "cp1256" else "UTF-8")


def rectangle(x, y):
    return [(x, y), (x, y + .0002), (x + .0002, y + .0002), (x + .0002, y), (x, y)]


out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
bad = [(31.72, 30.11), (31.7202, 30.1102), (31.72, 30.1102), (31.7202, 30.11), (31.72, 30.11)]
make_zip(out / "arabic-parcels.zip", 5, [rectangle(31.71, 30.11), rectangle(31.712, 30.11), bad],
         [("BUSINESS", 24), ("PROJ_NAME", 60)],
         [("S16-APPEND", "مشروع الاستيراد"), ("S16-APPEND", "صف مكرر"), ("S16-BAD", "حد غير صالح")],
         "cp1256", True)
make_zip(out / "points-no-metadata.zip", 1, [(31.71, 30.11), (31.72, 30.13)],
         [("SITE_ID", 24), ("SITE_NAME", 60)],
         [("P16-A", "محطة المساحة"), ("P16-B", "Survey point B")], "utf-8", False)
with ZipFile(out / "incomplete.zip", "w", ZIP_DEFLATED) as archive:
    archive.writestr("survey.dbf", dbf([("NAME", 12)], [("Incomplete",)], "utf-8"))
