"""Extract searchable text from supported documents without executing document content."""

import csv
import io
import json
import zipfile
from pathlib import PurePath

MAX_DOCUMENT_BYTES = 16 * 1024 * 1024
MAX_TEXT_CHARS = 4 * 1024 * 1024
MAX_ZIP_BYTES = 64 * 1024 * 1024


def _rows(values):
    output = io.StringIO()
    writer = csv.writer(output, delimiter="\t", lineterminator="\n")
    for row in values:
        values_in_row = list(row)
        while values_in_row and values_in_row[-1] in (None, ""):
            values_in_row.pop()
        if not values_in_row:
            continue
        writer.writerow(values_in_row)
        if output.tell() > MAX_TEXT_CHARS:
            raise ValueError("The document text exceeds the indexing limit.")
    return output.getvalue()


def _pages(extension, payload):
    source = io.BytesIO(payload)
    if extension in {".docx", ".xlsx"}:
        with zipfile.ZipFile(source) as archive:
            files = archive.infolist()
            if len(files) > 10000 or sum(item.file_size for item in files) > MAX_ZIP_BYTES:
                raise ValueError("The expanded document exceeds the indexing limit.")
        source.seek(0)

    if extension == ".pdf":
        from pypdf import PdfReader

        document = PdfReader(source)
        if document.is_encrypted and not document.decrypt(""):
            raise ValueError("The PDF is password protected.")
        for page in document.pages:
            yield None, page.extract_text() or ""
    elif extension == ".docx":
        from docx import Document

        document = Document(source)
        # Read each paragraph in document order, including table cells and shared headers.
        yield None, "\n".join("".join(p.xpath(".//w:t/text()")) for p in document.element.xpath(".//w:p"))
        for part in document.part.related_parts.values():
            if part.partname.startswith(("/word/header", "/word/footer")):
                paragraphs = part.element.xpath(".//w:p")
                yield None, "\n".join("".join(p.xpath(".//w:t/text()")) for p in paragraphs)
    elif extension == ".xlsx":
        from openpyxl import load_workbook

        workbook = load_workbook(source, read_only=True, data_only=False, keep_links=False)
        try:
            for sheet in workbook:
                sheet.reset_dimensions()
                yield sheet.title, _rows(sheet.values)
        finally:
            workbook.close()
    elif extension == ".xls":
        import xlrd

        workbook = xlrd.open_workbook(file_contents=payload, on_demand=True)
        try:
            for sheet in workbook.sheets():
                yield sheet.name, _rows(sheet.row_values(row) for row in range(sheet.nrows))
        finally:
            workbook.release_resources()
    elif extension in {".csv", ".txt", ".json", ".geojson"}:
        text = payload.decode("utf-8-sig")
        if extension in {".json", ".geojson"}:
            json.loads(text)
        yield None, text
    else:
        raise ValueError("This format does not have a supported text reader.")


def extract_document(filename, payload):
    extension = PurePath(filename).suffix.casefold()
    pages = []
    char_count = 0
    for number, (label, text) in enumerate(_pages(extension, payload), 1):
        text = text.replace("\x00", "\ufffd")
        char_count += len(text) + (1 if pages else 0)
        if char_count > MAX_TEXT_CHARS or number > 2000:
            raise ValueError("The document text exceeds the indexing limit.")
        pages.append({"page": number, "label": label, "text": text})
    return {"pageCount": len(pages), "fullText": "\n".join(page["text"] for page in pages),
            "pages": pages, "charCount": char_count}
