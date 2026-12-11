#!/usr/bin/env python3
"""LibreOffice in-process through LibreOfficeKit: convert and recalculate with no IPC pipe; and
cell edits written into a workbook package in place, with no engine at all.

soffice opens a unix socket for its single-instance pipe on every start, and the sandbox's
seccomp filter refuses socket(AF_UNIX). LibreOfficeKit runs the same office inside this process
and never starts that pipe (desktop/source/lib/init.cxx calls RequestHandler::Enable(false)).

  lok.py soffice ARGS...       the soffice wrapper's entry: a plain --convert-to runs here when
                               unix sockets are denied; every other invocation execs soffice.real
  lok.py convert --convert-to FMT[:FILTER[:OPTIONS]] [--outdir DIR] FILE...
  lok.py recalc WORKBOOK [--baseline ORIGINAL] [--json OUT] [--values] [--write-back OUT]
  lok.py edit WORKBOOK OUT [--set CELL VALUE] [--text CELL TEXT] [--clear CELL] [--no-full-calc-on-load]
"""

import argparse
import ctypes
import fcntl
import io
import json
import math
import os
import re
import resource
import shutil
import signal
import socket
import sys
import tempfile
import time
import zipfile
from dataclasses import dataclass
from pathlib import Path

PROGRAM_DIR = "/usr/lib/libreoffice/program"
MERGED_LIB = "libmergedlo.so"
SOFFICE_REAL = f"{PROGRAM_DIR}/soffice.real"

BYTES_PER_MB = 1024 * 1024
# The largest report workbook measured is 0.9 MB, unpacks to 6.8 MB and has 113 parts (ADR 0172).
MAX_PACKAGE_MB = 20
MAX_UNCOMPRESSED_MB = 100
MAX_PACKAGE_PARTS = 1000
# Every LibreOffice call in a run goes through a pool the runtime sizes for the whole container: the
# directory the variable names holds one slot file per process, and a call holds one by flock while
# it runs (ADR 0172). src/libreoffice-pool.ts writes the files; src/toolbelt.test.ts checks the
# names here agree with it.
POOL_ENV = "LIBREOFFICE_SLOTS"
SLOT_PREFIX = "slot-"
POOL_WAIT_SECONDS = 60
POOL_POLL_SECONDS = 0.1
# A fresh process per call, under this much data memory. RLIMIT_DATA, not RLIMIT_AS: LibreOffice
# maps far more address space than it touches. src/config.ts LIBREOFFICE_PROCESS_MEMORY_MIB mirrors it.
PROCESS_MEMORY_LIMIT_MB = 768
# A call that runs out of memory runs once more holding this many slots, under this many times the
# limit: the pool's total memory is unchanged.
RETRY_SLOTS = 2
PR_SET_PDEATHSIG = 1
# The child exits with these after printing its own message, or on running out of memory (LibreOffice
# failing to start or save on an attempt that is not the last counts as that). Any other ending,
# LibreOffice's exit on std::bad_alloc or a signal included, is reported by the parent as memory.
CHILD_REPORTED = 70
CHILD_OUT_OF_MEMORY = 71
# libxml2's XML_ERR_NO_MEMORY, which lxml raises as an XMLSyntaxError when an allocation fails.
XML_ERR_NO_MEMORY = 2
LXML_MODULE = "lxml.etree"

# Calc's load-time recalculation setting: 0 always, 1 never (ScRecalcOptions). None keeps
# LibreOffice's own default, so a conversion behaves exactly as soffice --convert-to does.
RECALC_ALWAYS = 0

SAFETY_ITEMS = """\
<item oor:path="/org.openoffice.Office.Calc/Filter/Import/VBA"><prop oor:name="Executable" oor:op="fuse">\
<value>false</value></prop></item>
<item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" \
oor:op="fuse"><value>3</value></prop></item>
<item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="DisableMacrosExecution" \
oor:op="fuse"><value>true</value></prop></item>
"""
# One calculation thread, no OpenCL, a fixed locale, and no external link ever refreshed: a run's
# task cap counts LibreOffice's threads, and the same input must give the same values on any host.
ENGINE_ITEMS = """\
<item oor:path="/org.openoffice.Office.Calc/Formula/Calculation"><prop \
oor:name="UseThreadedCalculationForFormulaGroups" oor:op="fuse"><value>false</value></prop></item>
<item oor:path="/org.openoffice.Office.Common/Misc"><prop oor:name="UseOpenCL" oor:op="fuse">\
<value>false</value></prop></item>
<item oor:path="/org.openoffice.Setup/L10N"><prop oor:name="ooSetupSystemLocale" oor:op="fuse">\
<value>en-US</value></prop></item>
<item oor:path="/org.openoffice.Setup/L10N"><prop oor:name="ooLocale" oor:op="fuse"><value>en-US</value></prop></item>
<item oor:path="/org.openoffice.Office.Calc/Content/Update"><prop oor:name="Link" oor:op="fuse">\
<value>{link_never}</value></prop></item>
"""
LINK_UPDATE_NEVER = 1
ENGINE_ENV = {"MAX_CONCURRENCY": "2", "LANG": "C.UTF-8"}
RECALC_ITEMS = """\
<item oor:path="/org.openoffice.Office.Calc/Formula/Load"><prop oor:name="OOXMLRecalcMode" oor:op="fuse">\
<value>{mode}</value></prop></item>
<item oor:path="/org.openoffice.Office.Calc/Formula/Load"><prop oor:name="ODFRecalcMode" oor:op="fuse">\
<value>{mode}</value></prop></item>
"""
XCU_HEAD = """<?xml version="1.0" encoding="UTF-8"?>
<oor:items xmlns:oor="http://openoffice.org/2001/registry" xmlns:xs="http://www.w3.org/2001/XMLSchema" \
xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
"""

OFFICE_SLOTS = {"destroy": 1, "documentLoad": 2, "getError": 3, "documentLoadWithOptions": 4, "getVersionInfo": 10}
DOCUMENT_SLOTS = {"destroy": 1, "saveAs": 2, "getDocumentType": 3}
LOAD_OPTIONS = "Batch=true"

NOT_HANDLED = None
CSV_OPTIONS_REFUSED = "csv-options"
PLAIN_CONVERT_ONLY = (
    "soffice: inside a run only a plain `soffice --headless --convert-to FORMAT [--outdir DIR] FILE...` "
    "works; this invocation needs a unix socket, which the sandbox refuses. "
    "To recalculate a workbook, use xlsx-recalc."
)
CSV_OPTIONS_MESSAGE = (
    "soffice: CSV filter options are not supported inside a run, because LibreOfficeKit would shift them "
    "and write a different CSV. Use `--convert-to csv` with the default options (comma, double quote, "
    "UTF-8, first sheet), or read the workbook with openpyxl or pandas."
)


def peak_rss_mb() -> float:
    return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss / 1024


class LibreOfficeFailed(RuntimeError):
    """LibreOffice could not start or save. Short of memory it fails this way too (a save reports a
    write error), so a call that fails like this is given the retry with more memory first."""


class Scratch:
    """One private directory under /tmp for the profile, LibreOffice's temp files and copies.

    Inside a run /tmp is a tmpfs private to one Bash call; $TMPDIR is the one directory that
    outlives it (ADR 0065), so LibreOffice's temp files are pointed here and never left there.
    """

    def __init__(self) -> None:
        self.root = Path(tempfile.mkdtemp(prefix="lok-", dir="/tmp"))
        self.tmp = self.root / "tmp"
        self.tmp.mkdir()
        os.environ["TMPDIR"] = str(self.tmp)

    def dir(self, name: str) -> Path:
        path = self.root / name
        path.mkdir()
        return path

    def remove(self) -> None:
        shutil.rmtree(self.root, ignore_errors=True)


class Office:
    """One LibreOfficeKit instance with a private, throwaway profile."""

    def __init__(self, scratch: Scratch, recalc_mode: int | None):
        profile = scratch.dir("profile")
        (profile / "user").mkdir()
        items = SAFETY_ITEMS + ENGINE_ITEMS.format(link_never=LINK_UPDATE_NEVER)
        if recalc_mode is not None:
            items += RECALC_ITEMS.format(mode=recalc_mode)
        (profile / "user" / "registrymodifications.xcu").write_text(XCU_HEAD + items + "</oor:items>\n")
        os.environ.update(ENGINE_ENV)
        lib = ctypes.CDLL(os.path.join(PROGRAM_DIR, MERGED_LIB), mode=os.RTLD_LAZY)
        hook = lib.libreofficekit_hook_2
        hook.restype = ctypes.c_void_p
        hook.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
        self.handle = hook(PROGRAM_DIR.encode(), profile.as_uri().encode())
        if not self.handle:
            raise LibreOfficeFailed("LibreOffice did not start")
        self._class = ctypes.cast(ctypes.cast(self.handle, ctypes.POINTER(ctypes.c_void_p))[0],
                                  ctypes.POINTER(ctypes.c_void_p))

    def _fn(self, name, restype, *argtypes):
        return ctypes.CFUNCTYPE(restype, ctypes.c_void_p, *argtypes)(self._class[OFFICE_SLOTS[name]])

    def version(self) -> str:
        raw = self._fn("getVersionInfo", ctypes.c_char_p)(self.handle)
        info = json.loads(raw.decode()) if raw else {}
        build = info.get("BuildId", "")
        name = f"{info.get('ProductName', 'LibreOffice')} {info.get('ProductVersion', '')}{info.get('ProductExtension', '')}"
        return f"{name} {build}".strip()

    def error(self) -> str:
        raw = self._fn("getError", ctypes.c_char_p)(self.handle)
        return raw.decode(errors="replace") if raw else ""

    def load(self, path: Path) -> "Document":
        load = self._fn("documentLoadWithOptions", ctypes.c_void_p, ctypes.c_char_p, ctypes.c_char_p)
        handle = load(self.handle, path.resolve().as_uri().encode(), LOAD_OPTIONS.encode())
        if not handle:
            raise RuntimeError(f"could not open {path.name}: {self.error() or 'unreadable or unsupported file'}")
        return Document(self, handle)


class Document:
    def __init__(self, office: Office, handle: int):
        self.office = office
        self.handle = handle
        self._class = ctypes.cast(ctypes.cast(handle, ctypes.POINTER(ctypes.c_void_p))[0],
                                  ctypes.POINTER(ctypes.c_void_p))

    def _fn(self, name, restype, *argtypes):
        return ctypes.CFUNCTYPE(restype, ctypes.c_void_p, *argtypes)(self._class[DOCUMENT_SLOTS[name]])

    def save_as(self, path: Path, fmt: str, options: str = "") -> None:
        save = self._fn("saveAs", ctypes.c_int, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p)
        if not save(self.handle, path.resolve().as_uri().encode(), fmt.encode(), options.encode()):
            raise LibreOfficeFailed(f"could not save {path.name} as {fmt}: {self.office.error()}")

    def close(self) -> None:
        self._fn("destroy", None)(self.handle)


# ---------------------------------------------------------------------------------------------
# OOXML cell values, read straight from the package, never through a library that rewrites it

NS_MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
NS_REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
NS_PKG_REL = "http://schemas.openxmlformats.org/package/2006/relationships"
Q = "{%s}" % NS_MAIN


def _etree():
    from lxml import etree

    return etree


def _col_row(ref: str) -> tuple[int, int]:
    letters = "".join(ch for ch in ref if ch.isalpha())
    digits = "".join(ch for ch in ref if ch.isdigit())
    col = 0
    for ch in letters.upper():
        col = col * 26 + (ord(ch) - 64)
    return col, int(digits)


def _ref(col: int, row: int) -> str:
    letters = ""
    while col:
        col, rem = divmod(col - 1, 26)
        letters = chr(65 + rem) + letters
    return f"{letters}{row}"


def _bounds(span: str) -> tuple[int, int, int, int]:
    first, _, last = span.partition(":")
    c1, r1 = _col_row(first)
    c2, r2 = _col_row(last or first)
    return c1, r1, c2, r2


def _span(c1: int, r1: int, c2: int, r2: int) -> str:
    first, last = _ref(c1, r1), _ref(c2, r2)
    return first if first == last else f"{first}:{last}"


def _unquote_sheet(name: str) -> str:
    if len(name) > 1 and name.startswith("'") and name.endswith("'"):
        return name[1:-1].replace("''", "'")
    return name


def _range_refs(span: str):
    c1, r1, c2, r2 = _bounds(span)
    for row in range(r1, r2 + 1):
        for col in range(c1, c2 + 1):
            yield _ref(col, row)


def sheet_parts(zf: zipfile.ZipFile) -> list[tuple[str, str]]:
    etree = _etree()
    workbook = etree.fromstring(zf.read("xl/workbook.xml"))
    rels = etree.fromstring(zf.read("xl/_rels/workbook.xml.rels"))
    targets = {rel.get("Id"): rel.get("Target") for rel in rels.iter("{%s}Relationship" % NS_PKG_REL)}
    parts = []
    for sheet in workbook.iter(Q + "sheet"):
        target = targets[sheet.get("{%s}id" % NS_REL)]
        part = target.lstrip("/") if target.startswith("/") else f"xl/{target}"
        if part in zf.namelist():
            parts.append((sheet.get("name"), part))
    return parts


def _stream_xml(source, tag: str):
    """Each element with the tag, complete, from XML read as a stream: what was read before it, at
    every level, is dropped, so a large sheet never sits in memory as a whole tree."""
    for _, element in _etree().iterparse(source, events=("end",), tag=Q + tag):
        yield element
        element.clear()
        for node in [element, *element.iterancestors()]:
            while node.getprevious() is not None:
                del node.getparent()[0]


def _stream(zf: zipfile.ZipFile, part: str, tag: str):
    with zf.open(part) as source:
        yield from _stream_xml(source, tag)


def shared_strings(zf: zipfile.ZipFile) -> list[str]:
    if "xl/sharedStrings.xml" not in zf.namelist():
        return []
    return [
        "".join(t.text or "" for t in si.iter(Q + "t") if t.getparent().tag != Q + "rPh")
        for si in _stream(zf, "xl/sharedStrings.xml", "si")
    ]


def cell_value(cell, strings: list[str]):
    kind = cell.get("t", "n")
    v = cell.find(Q + "v")
    text = v.text if v is not None else None
    if kind == "s":
        return strings[int(text)] if text is not None else None
    if kind == "str":
        return text
    if kind == "inlineStr":
        node = cell.find(Q + "is")
        return "".join(t.text or "" for t in node.iter(Q + "t")) if node is not None else ""
    if kind == "b":
        return text == "1"
    if kind == "e":
        return {"error": text}
    if text is None:
        return None
    try:
        return float(text)
    except ValueError:
        return text


def _style(cell) -> int:
    return int(cell.get("s", "0"))


# The number formats Excel does not write into styles.xml, by numFmtId (ECMA-376 18.8.30).
BUILTIN_NUMBER_FORMATS = {
    0: "General", 1: "0", 2: "0.00", 3: "#,##0", 4: "#,##0.00", 9: "0%", 10: "0.00%", 11: "0.00E+00",
    12: "# ?/?", 13: "# ??/??", 14: "mm-dd-yy", 15: "d-mmm-yy", 16: "d-mmm", 17: "mmm-yy", 18: "h:mm AM/PM",
    19: "h:mm:ss AM/PM", 20: "h:mm", 21: "h:mm:ss", 22: "m/d/yy h:mm", 37: "#,##0 ;(#,##0)",
    38: "#,##0 ;[Red](#,##0)", 39: "#,##0.00;(#,##0.00)", 40: "#,##0.00;[Red](#,##0.00)", 45: "mm:ss",
    46: "[h]:mm:ss", 47: "mmss.0", 48: "##0.0E+0", 49: "@",
}


def number_formats(zf: zipfile.ZipFile) -> list[str]:
    """The number format code of each cell format, in cellXfs order."""
    if "xl/styles.xml" not in zf.namelist():
        return []
    styles = _etree().fromstring(zf.read("xl/styles.xml"))
    custom = {int(fmt.get("numFmtId")): fmt.get("formatCode") for fmt in styles.iter(Q + "numFmt")}
    cell_xfs = styles.find(Q + "cellXfs")
    codes = []
    for xf in list(cell_xfs) if cell_xfs is not None else []:
        number_format = int(xf.get("numFmtId", "0"))
        codes.append(custom.get(number_format) or BUILTIN_NUMBER_FORMATS.get(number_format, BUILTIN_NUMBER_FORMATS[0]))
    return codes


def formula_cells(path: Path) -> dict[str, dict]:
    """{sheet: {ref: {"formula": str|None, "value": cached, "style": int}}} for every cell a formula
    computes.

    A shared formula's child cells carry the master's text, moved by their offset from it.
    """
    out: dict[str, dict] = {}
    with zipfile.ZipFile(path) as zf:
        strings = shared_strings(zf)
        for name, part in sheet_parts(zf):
            cells = {}
            array_members: set[str] = set()
            shared_masters: dict[str, tuple[str, str]] = {}
            for cell in _stream(zf, part, "c"):
                ref = cell.get("r")
                f = cell.find(Q + "f")
                if f is not None:
                    if f.get("t") == "array" and f.get("ref"):
                        array_members.update(_range_refs(f.get("ref")))
                    text = f.text
                    if f.get("t") == "shared" and f.get("si") is not None:
                        if text:
                            shared_masters[f.get("si")] = (ref, text)
                        elif f.get("si") in shared_masters:
                            master_ref, master_text = shared_masters[f.get("si")]
                            text = shift_formula(master_text, master_ref, ref)
                    cells[ref] = {"formula": text, "value": cell_value(cell, strings), "style": _style(cell)}
                elif ref in array_members:
                    cells[ref] = {"formula": None, "value": cell_value(cell, strings), "style": _style(cell)}
            out[name] = cells
    return out


# ---------------------------------------------------------------------------------------------
# volatile cells: a function whose value changes on every recalculation, and every cell that
# refers to one, directly or through other cells. Names and structured references are not traced.

VOLATILE_CALL = re.compile(r"(?<![A-Za-z0-9_.])(?:_xlfn\.)?(?:NOW|TODAY|RAND|RANDBETWEEN|RANDARRAY)\s*\(", re.I)
STRING_LITERAL = re.compile(r'"(?:[^"]|"")*"')
CELL_REFERENCE = re.compile(
    r"(?<![A-Za-z0-9_.\]])(?:(?P<sheet>'(?:[^']|'')+'|[A-Za-z_][A-Za-z0-9_.]*)!)?"
    r"(?P<c1>\$?[A-Z]{1,3})(?P<r1>\$?[0-9]+)(?::(?P<c2>\$?[A-Z]{1,3})(?P<r2>\$?[0-9]+))?"
    r"(?![A-Za-z0-9_(\[])"
)


def _shift(part: str, delta: int, is_column: bool) -> str:
    if part.startswith("$") or delta == 0:
        return part
    if is_column:
        col, _ = _col_row(f"{part}1")
        return _ref(col + delta, 1)[:-1]
    return str(int(part) + delta)


def shift_formula(formula: str, master: str, child: str) -> str:
    (mc, mr), (cc, cr) = _col_row(master), _col_row(child)
    dc, dr = cc - mc, cr - mr

    def moved(match: re.Match) -> str:
        sheet = f"{match['sheet']}!" if match["sheet"] else ""
        text = _shift(match["c1"], dc, True) + _shift(match["r1"], dr, False)
        if match["c2"]:
            text += ":" + _shift(match["c2"], dc, True) + _shift(match["r2"], dr, False)
        return sheet + text

    pieces = STRING_LITERAL.split(formula)
    literals = STRING_LITERAL.findall(formula)
    out = CELL_REFERENCE.sub(moved, pieces[0])
    for literal, piece in zip(literals, pieces[1:]):
        out += literal + CELL_REFERENCE.sub(moved, piece)
    return out


def _rectangles(formula: str, own_sheet: str) -> list[tuple[str, int, int, int, int]]:
    rectangles = []
    for match in CELL_REFERENCE.finditer(STRING_LITERAL.sub('""', formula)):
        sheet = _unquote_sheet(match["sheet"] or own_sheet)
        c1, r1 = _col_row(match["c1"].lstrip("$") + match["r1"].lstrip("$"))
        c2, r2 = _col_row((match["c2"] or match["c1"]).lstrip("$") + (match["r2"] or match["r1"]).lstrip("$"))
        rectangles.append((sheet, min(c1, c2), min(r1, r2), max(c1, c2), max(r1, r2)))
    return rectangles


def volatile_cells(cells: dict[str, dict]) -> set[str]:
    """Every "Sheet!Ref" whose result a recalculation changes whether or not anything was edited."""
    volatile: set[tuple[str, int, int]] = set()
    pending: dict[tuple[str, int, int], list] = {}
    for sheet, refs in cells.items():
        for ref, cell in refs.items():
            formula = cell["formula"] or ""
            key = (sheet, *_col_row(ref))
            if VOLATILE_CALL.search(STRING_LITERAL.sub('""', formula)):
                volatile.add(key)
            elif formula:
                pending[key] = _rectangles(formula, sheet)
    grew = bool(volatile)
    while grew:
        grew = False
        for key, rectangles in list(pending.items()):
            if any(
                sheet == v_sheet and c1 <= v_col <= c2 and r1 <= v_row <= r2
                for sheet, c1, r1, c2, r2 in rectangles
                for v_sheet, v_col, v_row in volatile
            ):
                volatile.add(key)
                del pending[key]
                grew = True
    return {f"{sheet}!{_ref(col, row)}" for sheet, col, row in volatile}


def sheet_values(zf: zipfile.ZipFile, part: str, strings: list[str], refs=None) -> dict:
    """Every cell's value, or only those of the refs given."""
    return {
        cell.get("r"): cell_value(cell, strings)
        for cell in _stream(zf, part, "c")
        if refs is None or cell.get("r") in refs
    }


def all_values(path: Path, cells: dict[str, dict]) -> dict[str, dict]:
    """The value of each formula cell in cells, read from the package at path."""
    with zipfile.ZipFile(path) as zf:
        strings = shared_strings(zf)
        return {
            name: sheet_values(zf, part, strings, refs)
            for name, part in sheet_parts(zf)
            if (refs := cells.get(name)) is not None
        }


def same(a, b) -> bool:
    if (a is None and b == "") or (b is None and a == ""):
        return True
    if isinstance(a, bool) or isinstance(b, bool):
        return a == b
    if isinstance(a, float) and isinstance(b, float):
        return math.isclose(a, b, rel_tol=1e-9, abs_tol=1e-9)
    return a == b


def jsonable(value):
    if isinstance(value, float) and value.is_integer() and abs(value) < 2**53:
        return int(value)
    return value


# ---------------------------------------------------------------------------------------------
# write-back: refresh the cached results in the original package and touch nothing else


def _set_cached(cell, value) -> None:
    etree = _etree()
    for node in cell.findall(Q + "is"):
        cell.remove(node)
    v = cell.find(Q + "v")
    if value is None:
        if v is not None:
            cell.remove(v)
        cell.attrib.pop("t", None)
        return
    if v is None:
        v = etree.Element(Q + "v")
        f = cell.find(Q + "f")
        cell.insert(cell.index(f) + 1 if f is not None else 0, v)
    if isinstance(value, dict):
        cell.set("t", "e")
        v.text = value["error"]
    elif isinstance(value, bool):
        cell.set("t", "b")
        v.text = "1" if value else "0"
    elif isinstance(value, float):
        cell.attrib.pop("t", None)
        v.text = repr(int(value)) if value.is_integer() and abs(value) < 2**53 else repr(value)
    else:
        cell.set("t", "str")
        v.text = str(value)


PARTIAL_SUFFIX = ".partial"
CALC_CHAIN_PART = "xl/calcChain.xml"
WORKBOOK_PART = "xl/workbook.xml"
WORKBOOK_RELS_PART = "xl/_rels/workbook.xml.rels"
CONTENT_TYPES_PART = "[Content_Types].xml"
NS_CONTENT_TYPES = "http://schemas.openxmlformats.org/package/2006/content-types"
# CT_Workbook's children that precede calcPr, in schema order.
BEFORE_CALC_PR = (
    "fileVersion", "fileSharing", "workbookPr", "workbookProtection", "bookViews", "sheets", "functionGroups",
    "externalReferences", "definedNames",
)


def _serialise(root) -> bytes:
    return _etree().tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def stale_calc_chain(zf: zipfile.ZipFile, rewritten: dict[str, bytes]) -> bool:
    """True when calcChain.xml names a different set of cells than the ones that hold a formula,
    with the parts in rewritten read in place of the originals.

    Excel reports a damaged file for a chain that names a cell with no formula, so a chain left
    stale by an edit goes, and Excel rebuilds it on the next save.
    """
    if CALC_CHAIN_PART not in zf.namelist():
        return False

    def cells(part: str):
        if part in rewritten:
            return _stream_xml(io.BytesIO(rewritten[part]), "c")
        return _stream(zf, part, "c")

    workbook = rewritten.get(WORKBOOK_PART) or zf.read(WORKBOOK_PART)
    sheet_ids = {sheet.get("sheetId"): sheet.get("name") for sheet in _etree().fromstring(workbook).iter(Q + "sheet")}
    formulas = set()
    for name, part in sheet_parts(zf):
        for cell in cells(part):
            if cell.find(Q + "f") is not None:
                formulas.add((name, cell.get("r")))
    chained = set()
    sheet_id = None
    for entry in _stream(zf, CALC_CHAIN_PART, "c"):
        sheet_id = entry.get("i", sheet_id)
        chained.add((sheet_ids.get(sheet_id), entry.get("r")))
    return chained != formulas


def _without_calc_chain(zf: zipfile.ZipFile) -> dict[str, bytes]:
    etree = _etree()
    rels = etree.fromstring(zf.read(WORKBOOK_RELS_PART))
    for rel in list(rels.iter("{%s}Relationship" % NS_PKG_REL)):
        if rel.get("Target", "").lstrip("/").removeprefix("xl/") == "calcChain.xml":
            rels.remove(rel)
    types = etree.fromstring(zf.read(CONTENT_TYPES_PART))
    for override in list(types.iter("{%s}Override" % NS_CONTENT_TYPES)):
        if override.get("PartName") == "/" + CALC_CHAIN_PART:
            types.remove(override)
    return {WORKBOOK_RELS_PART: _serialise(rels), CONTENT_TYPES_PART: _serialise(types)}


def _full_calc_on_load(zf: zipfile.ZipFile) -> bytes | None:
    etree = _etree()
    workbook = etree.fromstring(zf.read(WORKBOOK_PART))
    calc_pr = workbook.find(Q + "calcPr")
    if calc_pr is not None and calc_pr.get("fullCalcOnLoad") in ("1", "true"):
        return None
    if calc_pr is None:
        calc_pr = etree.Element(Q + "calcPr")
        preceding = [child for child in workbook if etree.QName(child).localname in BEFORE_CALC_PR]
        workbook.insert(workbook.index(preceding[-1]) + 1 if preceding else 0, calc_pr)
    calc_pr.set("fullCalcOnLoad", "1")
    return _serialise(workbook)


def save_package(zf: zipfile.ZipFile, out: Path, changed_parts: dict[str, bytes], full_calc_on_load: bool,
                 replace: bool = True) -> dict:
    """Writes the package with the changed parts and every other entry as it is to out.partial, then
    replaces out with it, unless the caller does that last."""
    dropped = []
    if stale_calc_chain(zf, changed_parts):
        changed_parts.update(_without_calc_chain(zf))
        dropped.append(CALC_CHAIN_PART)
    if full_calc_on_load:
        workbook = _full_calc_on_load(zf)
        if workbook is not None:
            changed_parts[WORKBOOK_PART] = workbook
    partial = out.with_name(out.name + PARTIAL_SUFFIX)
    with zipfile.ZipFile(partial, "w") as dst:
        for info in zf.infolist():
            if info.filename in dropped:
                continue
            data = changed_parts.get(info.filename)
            dst.writestr(info, data if data is not None else zf.read(info.filename),
                         compress_type=info.compress_type)
    if replace:
        partial.replace(out)
    return {"partsRewritten": sorted(changed_parts), "partsDropped": dropped}


def write_back(original: Path, computed: dict[str, dict], out: Path, full_calc_on_load: bool,
               replace: bool = True) -> dict:
    etree = _etree()
    changed_parts: dict[str, bytes] = {}
    written = 0
    with zipfile.ZipFile(original) as zf:
        strings = shared_strings(zf)
        for name, part in sheet_parts(zf):
            values = computed.get(name, {})
            if not values:
                continue
            root = etree.fromstring(zf.read(part))
            touched = False
            for cell in root.iter(Q + "c"):
                ref = cell.get("r")
                if ref in values and not same(cell_value(cell, strings), values[ref]):
                    _set_cached(cell, values[ref])
                    written += 1
                    touched = True
            if touched:
                changed_parts[part] = _serialise(root)
        return {"cellsWritten": written, **save_package(zf, out, changed_parts, full_calc_on_load, replace)}


# ---------------------------------------------------------------------------------------------
# edit: write a value or a formula into a cell in place; every part an edit does not need keeps
# its bytes, so a reviewer compares the two packages and finds only the cells that were asked for

# A formula that names one of these, links to another workbook or runs a DDE command can carry
# the workbook's content out, or bring outside content in, when the analyst opens the file. The
# name is matched as a whole word, with or without the brackets of a call, because Excel also
# passes a function by name (_xleta.WEBSERVICE inside MAP); a sheet or a table column with such a
# name ('Call Report'!B5, Table1[PY]) is removed from the formula first.
OUTSIDE_CALL = re.compile(
    r"(?<![A-Za-z0-9_.])(?:_xl[a-z]+\.)*"
    r"(?:WEBSERVICE|HYPERLINK|RTD|CALL|REGISTER(?:\.ID)?|IMAGE|STOCKHISTORY|SQL\.REQUEST|CUBE[A-Z]*"
    r"|TRANSLATE|DETECTLANGUAGE|COPILOT|IMPORTCSV|IMPORTTEXT|PY)(?![A-Za-z0-9_.])",
    re.I,
)
# A whole-column or whole-row reference with a relative end, which shift_formula does not move.
RELATIVE_WHOLE_LINE = re.compile(
    r"(?<![A-Za-z0-9_.$])(?:(?P<c1>\$?)[A-Z]{1,3}:(?P<c2>\$?)[A-Z]{1,3}|(?P<r1>\$?)[0-9]+:(?P<r2>\$?)[0-9]+)"
    r"(?![A-Za-z0-9_(])"
)
SHEET_QUALIFIER = re.compile(r"('(?:[^']|'')*'|[^\s'!(),+\-*/^&=<>;:{}\"]+)!")
STRUCTURED_REFERENCE = re.compile(r"\[[^\]]*\]")
CELL_ADDRESS = re.compile(r"^\$?([A-Za-z]{1,3})\$?([0-9]{1,7})$")
NUMBER = re.compile(r"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$")
LEADING_ZEROS = re.compile(r"^[+-]?0[0-9]")
# What a document prints around a figure: separators, a currency, a percent sign, brackets for a
# negative, a scale (3.2m). Removed, they leave a number.
NUMBER_FORMATTING = re.compile(r"[\s,$\u20ac\u00a3\u00a5%()\u2212]|(?<=[0-9.\s])(?:k|mm|mn|m|bn|b)$", re.I)
MAX_COLUMN = 16384
MAX_ROW = 1048576
MAX_FORMULA_LENGTH = 8192
MAX_CELL_TEXT = 32767
XML_SPACE = "{http://www.w3.org/XML/1998/namespace}space"
TABLE_RELATIONSHIP = "/relationships/table"
CONTENT_ELEMENTS = ("f", "v", "is")
CONTENT_ATTRIBUTES = ("t", "cm", "vm")


@dataclass
class Edit:
    sheet: str
    ref: str
    kind: str
    value: object

    @property
    def cell(self) -> str:
        return f"{self.sheet}!{self.ref}"

    def after(self) -> dict:
        return {"formula": self.value} if self.kind == "formula" else {"value": jsonable(self.value)}


def parse_cell(text: str) -> tuple[str, str]:
    sheet, bang, ref = text.rpartition("!")
    match = CELL_ADDRESS.match(ref)
    if not bang or not sheet or not match:
        raise RuntimeError(f"{text}: name a cell as Sheet!A1, or 'Sheet name'!A1")
    sheet = _unquote_sheet(sheet)
    ref = f"{match[1].upper()}{int(match[2])}"
    col, row = _col_row(ref)
    if not 1 <= col <= MAX_COLUMN or not 1 <= row <= MAX_ROW:
        raise RuntimeError(f"{text}: outside the largest sheet Excel opens (XFD1048576)")
    return sheet, ref


def parse_value(text: str):
    """The value --set writes: a formula after =, TRUE or FALSE, a plain number, or else text.

    A formatted number written as text is skipped by every total over it, with no error, so it is
    refused, as are leading zeros, which a number drops.
    """
    if text.startswith("="):
        return "formula", text[1:]
    if text.upper() in ("TRUE", "FALSE"):
        return "value", text.upper() == "TRUE"
    if NUMBER.match(text):
        if LEADING_ZEROS.match(text):
            raise RuntimeError(
                f"{text} has leading zeros, which a number drops; use --text to keep them (an account or company "
                "number), or give the number without them"
            )
        number = float(text)
        if not math.isfinite(number):
            raise RuntimeError(f"{text} is not a number a workbook can store")
        return "value", number
    if NUMBER.match(NUMBER_FORMATTING.sub("", text)):
        raise RuntimeError(
            f"{text} is a formatted number, and --set would write it as text that totals skip; give the plain number "
            "(412618 for 412,618, -1200 for (1,200), 0.05 for 5%, 3200000 for 3.2m), or use --text for text"
        )
    return "value", text


def check_formula(edit: Edit) -> None:
    formula = edit.value.strip()
    if not formula:
        raise RuntimeError(f"{edit.cell}: the formula is empty")
    if len(formula) > MAX_FORMULA_LENGTH:
        raise RuntimeError(f"{edit.cell}: the formula is longer than Excel's {MAX_FORMULA_LENGTH} characters")
    code = STRING_LITERAL.sub('""', formula)
    calls = STRUCTURED_REFERENCE.sub("", SHEET_QUALIFIER.sub("", code))
    outside = (
        OUTSIDE_CALL.search(calls)
        or "|" in code
        or any("[" in m[1] or "]" in m[1] for m in SHEET_QUALIFIER.finditer(code))
    )
    if outside:
        raise RuntimeError(
            f"{edit.cell}: the formula reaches outside the workbook (a web or file link, another workbook, "
            "a DDE command or outside data); write the value the documents give instead"
        )


# Excel stores a function newer than the 2007 file format with a prefix and shows #NAME? for the bare
# name. This is the future-function list of [MS-XLSX] 2.2.2.3, as Microsoft published it in April
# 2024, plus the functions it leaves out whose prefix a file Excel saved shows: ARRAYTOTEXT,
# GROUPBY, PERCENTOF, PIVOTBY, REGEXEXTRACT, REGEXREPLACE, REGEXTEST, TRIMRANGE, VALUETOTEXT and
# XMATCH. ECMA.CEILING, ISO.CEILING, NETWORKDAYS.INTL and WORKDAY.INTL are stored bare and are not here.
FUTURE_FUNCTIONS = """
ACOT ACOTH AGGREGATE ARABIC BASE BETA.DIST BETA.INV BINOM.DIST BINOM.DIST.RANGE BINOM.INV BITAND BITLSHIFT
BITOR BITRSHIFT BITXOR BYCOL BYROW CEILING.MATH CEILING.PRECISE CHISQ.DIST CHISQ.DIST.RT CHISQ.INV
CHISQ.INV.RT CHISQ.TEST CHOOSECOLS CHOOSEROWS COMBINA CONCAT CONFIDENCE.NORM CONFIDENCE.T COT COTH
COVARIANCE.P COVARIANCE.S CSC CSCH DAYS DECIMAL DROP ERF.PRECISE ERFC.PRECISE EXPAND EXPON.DIST F.DIST
F.DIST.RT F.INV F.INV.RT F.TEST FIELDVALUE FILTERXML FLOOR.MATH FLOOR.PRECISE FORECAST.ETS
FORECAST.ETS.CONFINT FORECAST.ETS.SEASONALITY FORECAST.ETS.STAT FORECAST.LINEAR FORMULATEXT GAMMA
GAMMA.DIST GAMMA.INV GAMMALN.PRECISE GAUSS HSTACK HYPGEOM.DIST IFNA IFS IMCOSH IMCOT IMCSC IMCSCH IMSEC
IMSECH IMSINH IMTAN ISFORMULA ISOMITTED ISOWEEKNUM LAMBDA LET LOGNORM.DIST LOGNORM.INV MAKEARRAY MAP
MAXIFS MINIFS MODE.MULT MODE.SNGL MUNIT NEGBINOM.DIST NORM.DIST NORM.INV NORM.S.DIST NORM.S.INV
NUMBERVALUE PDURATION PERCENTILE.EXC PERCENTILE.INC PERCENTRANK.EXC PERCENTRANK.INC PERMUTATIONA PHI
POISSON.DIST PQSOURCE PYTHON_STR PYTHON_TYPE PYTHON_TYPENAME QUARTILE.EXC QUARTILE.INC QUERYSTRING
RANDARRAY RANK.AVG RANK.EQ REDUCE RRI SCAN SEC SECH SEQUENCE SHEET SHEETS SKEW.P SORTBY STDEV.P STDEV.S
SWITCH T.DIST T.DIST.2T T.DIST.RT T.INV T.INV.2T T.TEST TAKE TEXTAFTER TEXTBEFORE TEXTJOIN TEXTSPLIT TOCOL
TOROW UNICHAR UNICODE UNIQUE VAR.P VAR.S VSTACK WEBSERVICE WEIBULL.DIST WRAPCOLS WRAPROWS XLOOKUP XMATCH
XOR Z.TEST
ARRAYTOTEXT GROUPBY PERCENTOF PIVOTBY REGEXEXTRACT REGEXREPLACE REGEXTEST TRIMRANGE VALUETOTEXT
"""
FUTURE_FUNCTION_PREFIX = "_xlfn."
WORKSHEET_ONLY_PREFIX = "_xlfn._xlws."
PARAMETER_PREFIX = "_xlpm."
STORED_FUNCTION_NAMES = {
    **{name: FUTURE_FUNCTION_PREFIX + name for name in FUTURE_FUNCTIONS.split()},
    "FILTER": WORKSHEET_ONLY_PREFIX + "FILTER",
    "SORT": WORKSHEET_ONLY_PREFIX + "SORT",
}
# Every argument of LAMBDA but its last names a parameter; of LET, the 1st, 3rd, 5th... but its last.
PARAMETER_FUNCTIONS = {"LET", "LAMBDA"}
# A spill reference, B1# or Sheet1!B1#, which Excel stores as _xlfn.ANCHORARRAY(B1).
SPILL_REFERENCE = re.compile(
    r"(?<![A-Za-z0-9_.\]])((?:'(?:[^']|'')+'|[A-Za-z_][A-Za-z0-9_.]*)!)?(\$?[A-Za-z]{1,3}\$?[0-9]+)#"
)
# One token of a formula: a string literal, a quoted sheet name, a structured reference, a number, a
# name, or any single other character.
FORMULA_TOKEN = re.compile(
    r'(?P<string>"(?:[^"]|"")*")|(?P<sheet>\'(?:[^\']|\'\')*\')|(?P<bracket>\[(?:[^\[\]]|\[[^\[\]]*\])*\])'
    r"|(?P<number>[0-9]+\.?[0-9]*(?:[eE][+-]?[0-9]+)?)|(?P<name>[A-Za-z_\\][A-Za-z0-9_.?\\]*)|(?P<other>.)",
    re.S,
)


def _call_arguments(tokens: list[list[str]], open_index: int) -> tuple[list[list[int]], int]:
    """The token indices of each argument of the call whose ( is at open_index, and its ) index."""
    depth = 0
    arguments: list[list[int]] = [[]]
    for index in range(open_index + 1, len(tokens)):
        kind, text = tokens[index]
        if kind == "other" and text in "({":
            depth += 1
        elif kind == "other" and text in ")}":
            if depth == 0:
                return arguments, index
            depth -= 1
        elif kind == "other" and text == "," and depth == 0:
            arguments.append([])
            continue
        arguments[-1].append(index)
    return arguments, len(tokens)


def stored_formula(formula: str) -> str:
    """The formula as Excel stores it: each function on the list with its prefix, and the parameter
    names of LET and LAMBDA with _xlpm. String literals, sheet names and table columns keep their text."""
    pieces = STRING_LITERAL.split(formula)
    literals = STRING_LITERAL.findall(formula)
    spilled = SPILL_REFERENCE.sub(r"_xlfn.ANCHORARRAY(\1\2)", pieces[0])
    for literal, piece in zip(literals, pieces[1:]):
        spilled += literal + SPILL_REFERENCE.sub(r"_xlfn.ANCHORARRAY(\1\2)", piece)
    tokens = [[match.lastgroup, match.group()] for match in FORMULA_TOKEN.finditer(spilled)]

    def following(index: int) -> list[str] | None:
        return tokens[index + 1] if index + 1 < len(tokens) else None

    def qualified(index: int) -> bool:
        return index > 0 and tokens[index - 1][1] == "!"

    def is_call(index: int) -> bool:
        return tokens[index][0] == "name" and following(index) == ["other", "("] and not qualified(index)

    # A sheet name (Data!A1) or a table name (Table1[Col]) is never a parameter, whatever it is called.
    def names_sheet_or_table(index: int) -> bool:
        after = following(index)
        return after is not None and (after == ["other", "!"] or after[0] == "bracket")

    scopes: list[tuple[set[str], int, int]] = []
    for index in range(len(tokens)):
        if not is_call(index):
            continue
        name = tokens[index][1].upper()
        if name in PARAMETER_FUNCTIONS:
            arguments, close = _call_arguments(tokens, index + 1)
            declared = arguments[:-1] if name == "LAMBDA" else arguments[:-1:2]
            names = set()
            for argument in declared:
                words = [tokens[i] for i in argument if tokens[i][1].strip()]
                if len(words) == 1 and words[0][0] == "name" and not words[0][1].startswith(PARAMETER_PREFIX):
                    names.add(words[0][1].upper())
            scopes.append((names, index + 2, close))
        if name in STORED_FUNCTION_NAMES:
            tokens[index][1] = STORED_FUNCTION_NAMES[name]
    for names, start, end in scopes:
        for index in range(start, end):
            kind, text = tokens[index]
            if (
                kind == "name"
                and text.upper() in names
                and not qualified(index)
                and not is_call(index)
                and not names_sheet_or_table(index)
            ):
                tokens[index][1] = PARAMETER_PREFIX + text
    return "".join(text for _, text in tokens)


def _locked_styles(zf: zipfile.ZipFile) -> list[bool]:
    """Whether each cell format locks its cell; a format with no protection setting locks it."""
    if "xl/styles.xml" not in zf.namelist():
        return []
    etree = _etree()
    styles = etree.fromstring(zf.read("xl/styles.xml"))

    def locked(xf) -> bool | None:
        protection = xf.find(Q + "protection")
        if protection is None or protection.get("locked") is None:
            return None
        return protection.get("locked") not in ("0", "false")

    style_xfs = styles.find(Q + "cellStyleXfs")
    named = list(style_xfs) if style_xfs is not None else []
    cell_xfs = styles.find(Q + "cellXfs")
    out = []
    for xf in list(cell_xfs) if cell_xfs is not None else []:
        own = locked(xf)
        if own is None:
            parent = int(xf.get("xfId", "0"))
            own = locked(named[parent]) if parent < len(named) else None
        out.append(True if own is None else own)
    return out


def _table_headers(zf: zipfile.ZipFile, part: str) -> dict[str, str]:
    """{ref: table name} for every header cell of every table on the sheet."""
    etree = _etree()
    folder, _, file = part.rpartition("/")
    rels_part = f"{folder}/_rels/{file}.rels"
    if rels_part not in zf.namelist():
        return {}
    headers = {}
    for rel in etree.fromstring(zf.read(rels_part)).iter("{%s}Relationship" % NS_PKG_REL):
        if not rel.get("Type", "").endswith(TABLE_RELATIONSHIP) or rel.get("TargetMode") == "External":
            continue
        target = rel.get("Target", "")
        table_part = target.lstrip("/") if target.startswith("/") else os.path.normpath(f"{folder}/{target}")
        if table_part not in zf.namelist():
            continue
        table = etree.fromstring(zf.read(table_part))
        if table.get("headerRowCount", "1") == "0" or not table.get("ref"):
            continue
        c1, r1, c2, _ = _bounds(table.get("ref"))
        for col in range(c1, c2 + 1):
            headers[_ref(col, r1)] = table.get("displayName") or table.get("name") or "?"
    return headers


def _set_text(element, edit: Edit) -> None:
    try:
        element.text = edit.value
    except ValueError as exc:
        raise RuntimeError(f"{edit.cell}: the text holds a character a workbook cannot store") from exc


class SheetEditor:
    """One worksheet part held as a tree, with what an edit must respect read once."""

    def __init__(self, zf: zipfile.ZipFile, name: str, part: str, locked_styles: list[bool]):
        etree = _etree()
        self.name = name
        self.root = etree.fromstring(zf.read(part))
        self.sheet_data = self.root.find(Q + "sheetData")
        if self.sheet_data is None:
            raise RuntimeError(f"{name} is not a worksheet with cells (a chart sheet or a dialog sheet)")
        self.locked_styles = locked_styles
        protection = self.root.find(Q + "sheetProtection")
        self.protected = protection is not None and protection.get("sheet") in ("1", "true")
        self.headers = _table_headers(zf, part)
        self.lists = _list_validations(self.root)
        self.merges = []
        for merge in self.root.iter(Q + "mergeCell"):
            if merge.get("ref"):
                self.merges.append((merge.get("ref"), *_bounds(merge.get("ref"))))
        self.rows = {}
        self.cells = {}
        self.blocks = []
        self.shared_masters = {}
        self.shared_members = {}
        for row in self.sheet_data.iter(Q + "row"):
            if row.get("r") is None:
                raise RuntimeError(f"{name} has rows with no row number; it cannot be edited in place")
            self.rows[int(row.get("r"))] = row
            for cell in row.iter(Q + "c"):
                ref = cell.get("r")
                if ref is None:
                    raise RuntimeError(f"{name} has cells with no reference; it cannot be edited in place")
                self.cells[ref] = cell
                f = cell.find(Q + "f")
                if f is None:
                    continue
                if f.get("t") in ("array", "dataTable") and f.get("ref"):
                    self.blocks.append((f.get("t"), ref, f.get("ref"), *_bounds(f.get("ref"))))
                if f.get("t") == "shared" and f.get("si") is not None:
                    self.shared_members.setdefault(f.get("si"), []).append(cell)
                    if f.text:
                        self.shared_masters[f.get("si")] = (ref, f.text)

    def formula_of(self, cell) -> str | None:
        f = cell.find(Q + "f")
        if f is None:
            return None
        if f.get("t") == "shared" and not f.text and f.get("si") in self.shared_masters:
            master_ref, master_text = self.shared_masters[f.get("si")]
            return shift_formula(master_text, master_ref, cell.get("r"))
        return f.text

    def check(self, edit: Edit) -> None:
        ref = edit.ref
        col, row = _col_row(ref)
        cell = self.cells.get(ref)
        f = cell.find(Q + "f") if cell is not None else None
        if ref in self.headers:
            raise RuntimeError(
                f"{edit.cell} is a header of table {self.headers[ref]}; a new header renames the table's column, "
                "which this tool does not do"
            )
        for merged, c1, r1, c2, r2 in self.merges:
            if c1 <= col <= c2 and r1 <= row <= r2 and (col, row) != (c1, r1):
                raise RuntimeError(f"{edit.cell} is inside the merged cells {merged}; edit {_ref(c1, r1)} instead")
        for kind, anchor, span, c1, r1, c2, r2 in self.blocks:
            if not (c1 <= col <= c2 and r1 <= row <= r2):
                continue
            if kind == "dataTable":
                raise RuntimeError(
                    f"{edit.cell} is part of the what-if data table in {anchor}, which Excel only changes as a whole"
                )
            if anchor != ref or span != ref:
                raise RuntimeError(
                    f"{edit.cell} is part of the array formula in {anchor}, which Excel only changes as a whole"
                )
        if f is not None and f.get("t") == "dataTable":
            raise RuntimeError(f"{edit.cell} is part of a what-if data table, which Excel only changes as a whole")
        if f is not None and f.get("t") == "shared" and f.text and len(self.shared_members.get(f.get("si"), [])) > 1:
            code = STRING_LITERAL.sub('""', f.text)
            for match in RELATIVE_WHOLE_LINE.finditer(code):
                if not (match["c1"] and match["c2"]) and not (match["r1"] and match["r2"]):
                    raise RuntimeError(
                        f"{edit.cell} holds the formula its neighbours share, and it has a whole-column or whole-row "
                        "reference this tool cannot move to them; leave this cell to the analyst"
                    )
        if self.protected and self._locked(cell, col, row):
            raise RuntimeError(f"{self.name} is protected and {ref} is locked; the analyst unlocks it in Excel")

    def _locked(self, cell, col: int, row: int) -> bool:
        style = int(cell.get("s", "0")) if cell is not None else self._new_cell_style(col, row)
        return self.locked_styles[style] if style < len(self.locked_styles) else True

    def _new_cell_style(self, col: int, row: int) -> int:
        existing = self.rows.get(row)
        if existing is not None and existing.get("customFormat") in ("1", "true") and existing.get("s"):
            return int(existing.get("s"))
        for column in self.root.iter(Q + "col"):
            if int(column.get("min", "0")) <= col <= int(column.get("max", "0")) and column.get("style"):
                return int(column.get("style"))
        return 0

    def apply(self, edit: Edit, strings: list[str]) -> dict:
        etree = _etree()
        col, row = _col_row(edit.ref)
        cell = self.cells.get(edit.ref)
        if cell is None:
            cell = self._new_cell(edit.ref, col, row)
        before = {"value": jsonable(cell_value(cell, strings))}
        formula = self.formula_of(cell)
        if formula is not None:
            before["formula"] = formula
        self._leave_shared_formula(cell)
        for child in [c for c in cell if etree.QName(c).localname in CONTENT_ELEMENTS]:
            cell.remove(child)
        for attribute in CONTENT_ATTRIBUTES:
            cell.attrib.pop(attribute, None)
        if edit.kind == "formula":
            formula_element = etree.Element(Q + "f")
            _set_text(formula_element, edit)
            cell.insert(0, formula_element)
        elif isinstance(edit.value, str):
            cell.set("t", "inlineStr")
            inline = etree.Element(Q + "is")
            text = etree.SubElement(inline, Q + "t")
            _set_text(text, edit)
            if edit.value != edit.value.strip():
                text.set(XML_SPACE, "preserve")
            cell.insert(0, inline)
        else:
            _set_cached(cell, edit.value)
        return {"cell": edit.cell, "before": before, "after": edit.after()}

    def _leave_shared_formula(self, cell) -> None:
        """Takes the cell out of its shared formula; when it held the text, the next cell takes it."""
        f = cell.find(Q + "f")
        if f is None or f.get("t") != "shared" or f.get("si") is None:
            return
        si = f.get("si")
        members = [other for other in self.shared_members.get(si, []) if other is not cell]
        self.shared_members[si] = members
        if not f.text:
            return
        if not members:
            self.shared_masters.pop(si, None)
            return
        heir = members[0]
        heir_f = heir.find(Q + "f")
        heir_f.text = shift_formula(f.text, cell.get("r"), heir.get("r"))
        positions = [_col_row(member.get("r")) for member in members]
        cols, rows = [c for c, _ in positions], [r for _, r in positions]
        heir_f.set("ref", _span(min(cols), min(rows), max(cols), max(rows)))
        self.shared_masters[si] = (heir.get("r"), heir_f.text)

    def _new_cell(self, ref: str, col: int, row: int):
        etree = _etree()
        style = self._new_cell_style(col, row)
        row_element = self.rows.get(row)
        if row_element is None:
            row_element = etree.Element(Q + "row")
            row_element.set("r", str(row))
            later = [number for number in self.rows if number > row]
            if later:
                self.rows[min(later)].addprevious(row_element)
            else:
                self.sheet_data.append(row_element)
            self.rows[row] = row_element
        cell = etree.Element(Q + "c")
        cell.set("r", ref)
        if style:
            cell.set("s", str(style))
        later_cells = [c for c in row_element.iter(Q + "c") if _col_row(c.get("r"))[0] > col]
        if later_cells:
            later_cells[0].addprevious(cell)
        else:
            row_element.append(cell)
        self.cells[ref] = cell
        row_element.attrib.pop("spans", None)
        dimension = self.root.find(Q + "dimension")
        if dimension is not None and dimension.get("ref"):
            c1, r1, c2, r2 = _bounds(dimension.get("ref"))
            dimension.set("ref", _span(min(c1, col), min(r1, row), max(c2, col), max(r2, row)))
        return cell


NS_X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main"
NS_XM = "http://schemas.microsoft.com/office/excel/2006/main"
LIST_VALIDATION = "list"
MAX_LISTED_VALUES = 50
RANGE_SOURCE = re.compile(
    r"^(?:(?P<sheet>'(?:[^']|'')+'|[^'!]+)!)?\$?(?P<c1>[A-Za-z]{1,3})\$?(?P<r1>[0-9]+)"
    r"(?::\$?(?P<c2>[A-Za-z]{1,3})\$?(?P<r2>[0-9]+))?$"
)


def _list_validations(sheet) -> list[tuple[list[tuple[int, int, int, int]], str]]:
    """(ranges, source) of every list validation on the sheet, in dataValidations and in the x14
    extension, where Excel writes a list whose source is on another sheet."""
    found = []
    for validation in sheet.iter(Q + "dataValidation"):
        source = validation.find(Q + "formula1")
        if validation.get("type") == LIST_VALIDATION and source is not None and validation.get("sqref"):
            found.append((validation.get("sqref"), source.text or ""))
    for validation in sheet.iter("{%s}dataValidation" % NS_X14):
        source = validation.find("{%s}formula1/{%s}f" % (NS_X14, NS_XM))
        sqref = validation.find("{%s}sqref" % NS_XM)
        if validation.get("type") == LIST_VALIDATION and source is not None and sqref is not None and sqref.text:
            found.append((sqref.text, source.text or ""))
    return [([_bounds(span) for span in sqref.split()], source.strip()) for sqref, source in found]


def _comparable(value):
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, float):
        return value
    text = str(value).strip()
    return float(text) if NUMBER.match(text) else text.casefold()


class ListSources:
    """Reads the allowed values of a list validation: an inline list, a range, or a defined name
    that refers to a range. Anything else (OFFSET, INDIRECT, another formula) is not read."""

    def __init__(self, zf: zipfile.ZipFile, parts: dict[str, tuple[str, str]], strings: list[str]):
        self.zf = zf
        self.parts = parts
        self.strings = strings
        self.sheets: dict[str, dict] = {}
        self.allowed_by_source: dict[tuple[str, str], list | None] = {}
        workbook = _etree().fromstring(zf.read(WORKBOOK_PART))
        sheet_names = [sheet.get("name") for sheet in workbook.iter(Q + "sheet")]
        self.names: dict[tuple[str, str | None], str] = {}
        for defined in workbook.iter(Q + "definedName"):
            local = defined.get("localSheetId")
            scope = sheet_names[int(local)].lower() if local is not None and int(local) < len(sheet_names) else None
            self.names[(defined.get("name", "").lower(), scope)] = (defined.text or "").strip()

    def _cells(self, sheet: str) -> dict:
        if sheet not in self.sheets:
            self.sheets[sheet] = sheet_values(self.zf, self.parts[sheet][1], self.strings)
        return self.sheets[sheet]

    def allowed(self, source: str, own_sheet: str) -> list | None:
        key = (source, own_sheet.lower())
        if key not in self.allowed_by_source:
            self.allowed_by_source[key] = self._read(source, own_sheet)
        return self.allowed_by_source[key]

    def _read(self, source: str, own_sheet: str) -> list | None:
        if source.startswith('"') and source.endswith('"') and len(source) > 1:
            return [item.strip() for item in source[1:-1].replace('""', '"').split(",")]
        source = source.lstrip("=")
        named = self.names.get((source.lower(), own_sheet.lower())) or self.names.get((source.lower(), None))
        match = RANGE_SOURCE.match(named or source)
        if match is None:
            return None
        sheet = _unquote_sheet(match["sheet"]).lower() if match["sheet"] else own_sheet.lower()
        if sheet not in self.parts:
            return None
        span = f"{match['c1']}{match['r1']}" + (f":{match['c2']}{match['r2']}" if match["c2"] else "")
        c1, r1, c2, r2 = _bounds(span.upper())
        filled = []
        for ref, value in self._cells(sheet).items():
            col, row = _col_row(ref)
            if c1 <= col <= c2 and r1 <= row <= r2 and value not in (None, ""):
                filled.append(((row, col), value))
        return [value for _, value in sorted(filled, key=lambda entry: entry[0])]

    def warning(self, editor: "SheetEditor", edit: Edit) -> dict | None:
        if edit.kind != "value" or edit.value is None:
            return None
        col, row = _col_row(edit.ref)
        for ranges, source in editor.lists:
            if not any(c1 <= col <= c2 and r1 <= row <= r2 for c1, r1, c2, r2 in ranges):
                continue
            allowed = self.allowed(source, editor.name)
            if allowed is None:
                return {
                    "cell": edit.cell, "value": jsonable(edit.value), "listSource": source,
                    "message": "the cell has a list of allowed values this tool cannot read, so the value was not checked",
                }
            if _comparable(edit.value) in [_comparable(item) for item in allowed]:
                return None
            return {
                "cell": edit.cell, "value": jsonable(edit.value),
                "allowed": [jsonable(item) for item in allowed[:MAX_LISTED_VALUES]],
                "message": "the value is not in the cell's list of allowed values; it was written, and Excel keeps it, "
                           "though the analyst could not have typed it",
            }
        return None


def edit_workbook(original: Path, edits: list[Edit], out: Path, full_calc_on_load: bool) -> dict:
    seen = set()
    for edit in edits:
        key = (edit.sheet.lower(), edit.ref)
        if key in seen:
            raise RuntimeError(f"{edit.cell} is edited twice; give each cell one value")
        seen.add(key)
        if edit.kind == "formula":
            check_formula(edit)
            edit.value = stored_formula(edit.value)
            if len(edit.value) > MAX_FORMULA_LENGTH:
                raise RuntimeError(
                    f"{edit.cell}: the formula, with the prefixes Excel stores, is longer than Excel's "
                    f"{MAX_FORMULA_LENGTH} characters"
                )
        elif isinstance(edit.value, str) and len(edit.value) > MAX_CELL_TEXT:
            raise RuntimeError(f"{edit.cell}: the text is longer than Excel's {MAX_CELL_TEXT} characters in a cell")
    if out.suffix.lower() != original.suffix.lower():
        raise RuntimeError(f"{out.name}: write the edited copy as {original.suffix}, the input's own format")
    with zipfile.ZipFile(original) as zf:
        parts = {name.lower(): (name, part) for name, part in sheet_parts(zf)}
        strings = shared_strings(zf)
        locked_styles = _locked_styles(zf)
        editors: dict[str, SheetEditor] = {}
        checked = []
        for edit in edits:
            if edit.sheet.lower() not in parts:
                names = ", ".join(name for name, _ in parts.values())
                raise RuntimeError(f"{edit.cell}: the workbook has no sheet named {edit.sheet} (it has {names})")
            name, part = parts[edit.sheet.lower()]
            edit.sheet = name
            if part not in editors:
                editors[part] = SheetEditor(zf, name, part, locked_styles)
            editors[part].check(edit)
            checked.append((editors[part], edit))
        warnings = []
        if any(editor.lists for editor in editors.values()):
            lists = ListSources(zf, parts, strings)
            warnings = [warning for editor, edit in checked if (warning := lists.warning(editor, edit)) is not None]
        report = [editor.apply(edit, strings) for editor, edit in checked]
        changed_parts = {part: _serialise(editor.root) for part, editor in editors.items()}
        return {"edits": report, "warnings": warnings, **save_package(zf, out, changed_parts, full_calc_on_load)}


class _EditOption(argparse.Action):
    """Keeps --set, --text and --clear in the order they were given."""

    def __call__(self, parser, namespace, values, option_string=None):
        edits = getattr(namespace, self.dest) or []
        edits.append((option_string, values))
        setattr(namespace, self.dest, edits)


def cmd_edit(args) -> int:
    workbook = Path(args.workbook)
    require_package(workbook)
    if not args.edits:
        raise RuntimeError("nothing to edit: give --set CELL VALUE, --text CELL TEXT or --clear CELL")
    edits = []
    for option, values in args.edits:
        sheet, ref = parse_cell(values[0])
        if option == "--set":
            kind, value = parse_value(values[1])
        elif option == "--text":
            kind, value = "value", values[1]
        else:
            kind, value = "value", None
        edits.append(Edit(sheet, ref, kind, value))
    report = {"workbook": workbook.name, "out": Path(args.out).name}
    report.update(edit_workbook(workbook, edits, Path(args.out), args.full_calc_on_load))
    print(json.dumps(report, indent=1, ensure_ascii=False))
    return 0


# ---------------------------------------------------------------------------------------------


# Excel writes its implicit-intersection operator @ as _xlfn.SINGLE(...), which LibreOffice 25.2
# does not know: every such formula evaluates to #NAME?. LibreOffice already intersects a range
# implicitly in a non-array formula, so the copy it computes drops the wrapper and keeps the
# argument. The workbook itself is never rewritten.
IMPLICIT_INTERSECTION = b"_xlfn.SINGLE("
SPREADSHEET_PACKAGES = (".xlsx", ".xlsm", ".xltx", ".xltm")


def prepare_copy(source: Path, dest: Path) -> int:
    if source.suffix.lower() not in SPREADSHEET_PACKAGES or not zipfile.is_zipfile(source):
        shutil.copyfile(source, dest)
        return 0
    rewrites = 0
    with zipfile.ZipFile(source) as zf, zipfile.ZipFile(dest, "w") as out:
        for info in zf.infolist():
            data = zf.read(info.filename)
            if info.filename.startswith("xl/worksheets/") and IMPLICIT_INTERSECTION in data:
                rewrites += data.count(IMPLICIT_INTERSECTION)
                data = data.replace(IMPLICIT_INTERSECTION, b"(")
            out.writestr(info, data, compress_type=info.compress_type)
    return rewrites


RECALCULATED_NAME = "recalculated.xlsx"


def recalculate(office: Office, workbook: Path, scratch: Path) -> tuple[Path, dict]:
    t0 = time.monotonic()
    copy = scratch / workbook.name
    rewrites = prepare_copy(workbook, copy)
    doc = office.load(copy)
    t1 = time.monotonic()
    out = scratch / RECALCULATED_NAME
    doc.save_as(out, "xlsx")
    t2 = time.monotonic()
    doc.close()
    timings = {"loadAndRecalcSeconds": round(t1 - t0, 3), "saveSeconds": round(t2 - t1, 3)}
    if rewrites:
        timings["implicitIntersectionsUnwrapped"] = rewrites
    return out, timings


def diff(before: dict[str, dict], after: dict[str, dict], cells: dict[str, dict], volatile: set[str],
         format_of) -> list[dict]:
    changes = []
    for sheet, refs in cells.items():
        for ref in refs:
            if f"{sheet}!{ref}" in volatile:
                continue
            old = before.get(sheet, {}).get(ref)
            new = after.get(sheet, {}).get(ref)
            if not same(old, new):
                changes.append({
                    "cell": f"{sheet}!{ref}", "before": jsonable(old), "after": jsonable(new),
                    "format": format_of(sheet, ref),
                })
    return changes


def _package_limit_reason(zf: zipfile.ZipFile) -> str | None:
    """Read from the zip directory alone, so a zip bomb is refused before any part is decompressed."""
    parts = zf.infolist()
    if len(parts) > MAX_PACKAGE_PARTS:
        return f"the package has {len(parts)} parts, over the limit of {MAX_PACKAGE_PARTS} for a workbook"
    uncompressed = sum(info.file_size for info in parts)
    if uncompressed > MAX_UNCOMPRESSED_MB * BYTES_PER_MB:
        return (
            f"the package unpacks to {uncompressed / BYTES_PER_MB:.1f} MB, over the limit of "
            f"{MAX_UNCOMPRESSED_MB} MB for a workbook"
        )
    return None


def require_package(path: Path) -> None:
    """A workbook this tool can read back: an OOXML spreadsheet package within the size limits,
    checked before LibreOffice or a parser sees it, because LibreOffice opens a text file or a
    damaged zip as something else."""
    reason = None
    if not path.exists():
        reason = "no such file"
    elif not path.is_file():
        reason = "not a regular file"
    elif (size := path.stat().st_size) > MAX_PACKAGE_MB * BYTES_PER_MB:
        reason = f"the file is {size / BYTES_PER_MB:.1f} MB, over the limit of {MAX_PACKAGE_MB} MB for a workbook"
    elif not zipfile.is_zipfile(path):
        reason = "not an .xlsx or .xlsm package (damaged, truncated or another format)"
    else:
        try:
            with zipfile.ZipFile(path) as zf:
                reason = _package_limit_reason(zf)
                if reason is None and WORKBOOK_PART not in zf.namelist():
                    reason = "not an .xlsx or .xlsm package (no xl/workbook.xml)"
                elif reason is None and zf.testzip() is not None:
                    reason = "the package is damaged"
        except (zipfile.BadZipFile, OSError) as exc:
            reason = f"the package is damaged ({exc})"
    if reason:
        raise RuntimeError(f"could not open {path.name}: {reason}")


def stopped_message(tool: str, detail: str, limit_mb: int) -> str:
    return (
        f"{tool}: LibreOffice stopped before it finished ({detail}): the file needs more than the "
        f"{limit_mb} MB of memory a LibreOffice call may use, so it cannot be processed here"
    )


def out_of_memory(exc: Exception) -> bool:
    """Python's MemoryError, or libxml2 refusing a document because an allocation failed."""
    return isinstance(exc, MemoryError) or (
        isinstance(exc, SyntaxError) and type(exc).__module__ == LXML_MODULE and getattr(exc, "code", None) == XML_ERR_NO_MEMORY
    )


class PoolBusy(RuntimeError):
    """No slot came free within the wait."""


def pool_slots() -> list[Path] | None:
    """The slot files of the runtime's pool in order, or None outside a run, where there is none."""
    directory = os.environ.get(POOL_ENV)
    if not directory:
        return None
    return sorted(path for path in Path(directory).iterdir() if path.name.startswith(SLOT_PREFIX))


def take_slots(count: int) -> tuple[list[int], float]:
    """Holds count slots of the runtime's pool until this process exits, and returns their descriptors
    and the seconds waited. One slot is any free one. Several are taken in file order and each is
    kept once held: a call wanting one slot never waits while holding one, so the calls that want
    several queue on the first file and never block each other."""
    slots = pool_slots()
    if slots is None:
        return [], 0.0
    descriptors = [os.open(slot, os.O_RDONLY | os.O_NOFOLLOW) for slot in slots]
    wanted = descriptors if count == 1 else descriptors[:count]
    held: list[int] = []
    started = time.monotonic()
    while True:
        for descriptor in wanted:
            if descriptor in held:
                continue
            try:
                fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                if count > 1:
                    break
                continue
            held.append(descriptor)
            if len(held) == count:
                for other in descriptors:
                    if other not in held:
                        os.close(other)
                return held, round(time.monotonic() - started, 3)
        if time.monotonic() - started >= POOL_WAIT_SECONDS:
            for descriptor in descriptors:
                os.close(descriptor)
            raise PoolBusy(
                f"LibreOffice is busy: the {len(slots)} LibreOffice calls this runtime runs at once have not "
                f"finished in {POOL_WAIT_SECONDS} seconds; run this again in a minute"
            )
        time.sleep(POOL_POLL_SECONDS)


@dataclass
class Attempt:
    """One try at a call: its own scratch directory, the seconds it waited for slots, the data limit
    its processes run under, and whether a failure is reported here or left to a retry."""

    scratch: "Scratch"
    waited: float
    limit_mb: int
    last: bool


def run_child(tool: str, phase, attempt: Attempt) -> int:
    """Runs phase(attempt) in a fresh child process under the attempt's data limit and returns its
    exit code."""
    parent = os.getpid()
    pid = os.fork()
    if pid == 0:
        ctypes.CDLL(None).prctl(PR_SET_PDEATHSIG, signal.SIGKILL)
        if os.getppid() != parent:
            os._exit(1)
        limit = attempt.limit_mb * BYTES_PER_MB
        resource.setrlimit(resource.RLIMIT_DATA, (limit, limit))
        try:
            code = CHILD_REPORTED if phase(attempt) else 0
        except Exception as exc:
            if out_of_memory(exc) or (isinstance(exc, LibreOfficeFailed) and not attempt.last):
                code = CHILD_OUT_OF_MEMORY
            else:
                print(f"{tool}: {exc}", file=sys.stderr)
                code = CHILD_REPORTED
        sys.stdout.flush()
        sys.stderr.flush()
        os._exit(code)
    return os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1])


def run_attempt(tool: str, phases: list, waited: float, limit_mb: int, last: bool) -> int:
    """Runs the phases one after another, each in its own process, so the memory LibreOffice keeps
    until it exits is given back before the next phase reads what it wrote."""
    attempt = Attempt(Scratch(), waited, limit_mb, last)
    try:
        for phase in phases:
            code = run_child(tool, phase, attempt)
            if code != 0:
                return code
        return 0
    finally:
        attempt.scratch.remove()


def ending(code: int) -> str:
    return "out of memory" if code == CHILD_OUT_OF_MEMORY else f"signal {-code}" if code < 0 else f"exit status {code}"


def run_in_pool(tool: str, phases: list, outputs: list[str]) -> int:
    """Runs a LibreOffice call once a pool slot is free, under the memory limit. A call that runs out
    of memory, or whose LibreOffice could not start or save (how it fails short of memory), runs once
    more holding two slots under twice the limit, so the pool's memory stays what the runtime
    budgets and small files never pay for it. This process removes half-written outputs and reports
    a call that still fails."""
    held, waited = take_slots(1)
    limit_mb = PROCESS_MEMORY_LIMIT_MB
    code = run_attempt(tool, phases, waited, limit_mb, last=False)
    if code not in (0, CHILD_REPORTED):
        for descriptor in held:
            os.close(descriptor)
        first = (code, limit_mb)
        try:
            held, waited_again = take_slots(RETRY_SLOTS)
        except PoolBusy:
            code, limit_mb = first
        else:
            limit_mb = RETRY_SLOTS * PROCESS_MEMORY_LIMIT_MB
            code = run_attempt(tool, phases, waited + waited_again, limit_mb, last=True)
    if code == 0:
        return 0
    for output in outputs:
        Path(output + PARTIAL_SUFFIX).unlink(missing_ok=True)
    if code != CHILD_REPORTED:
        print(stopped_message(tool, ending(code), limit_mb), file=sys.stderr, flush=True)
    return 1


def check_recalc_inputs(args) -> None:
    """Everything that can be refused before LibreOffice starts, so only LibreOffice's own failures
    happen under the memory limit."""
    require_package(Path(args.workbook))
    if args.baseline:
        require_package(Path(args.baseline))
    for output in (args.json, args.write_back):
        if output and not Path(output).resolve().parent.is_dir():
            raise RuntimeError(f"cannot write {output}: its folder does not exist")


REPORT_LISTS = ("changes", "errors", "values", "volatile", "newErrors", "uncalculated")


RECALCULATED_DIR = "after"
BASELINE_DIR = "before"
ENGINE_REPORT = "engine.json"


def recalc_engine(args, attempt: Attempt) -> int:
    """The first phase: LibreOffice alone recalculates the workbook, and the baseline, into copies in
    the attempt's scratch directory, then its process exits and gives back what LibreOffice held."""
    started = time.monotonic()
    office = Office(attempt.scratch, RECALC_ALWAYS)
    booted = time.monotonic()
    _, timings = recalculate(office, Path(args.workbook), attempt.scratch.dir(RECALCULATED_DIR))
    if args.baseline:
        recalculate(office, Path(args.baseline), attempt.scratch.dir(BASELINE_DIR))
    engine = {"engine": office.version(), "started": started, "bootSeconds": round(booted - started, 3), **timings,
              "peakRssMb": round(peak_rss_mb(), 1)}
    (attempt.scratch.root / ENGINE_REPORT).write_text(json.dumps(engine))
    return 0


def recalc_report(args, attempt: Attempt) -> int:
    """The second phase: reads the copies, lists what moved and writes the results back, with no
    LibreOffice in its process."""
    engine = json.loads((attempt.scratch.root / ENGINE_REPORT).read_text())
    started = engine.pop("started")
    engine_peak = engine.pop("peakRssMb")
    workbook = Path(args.workbook)
    recalculated = attempt.scratch.root / RECALCULATED_DIR / RECALCULATED_NAME
    cells = formula_cells(workbook)
    volatile = volatile_cells(cells)
    computed = all_values(recalculated, cells)
    with zipfile.ZipFile(workbook) as zf:
        formats = number_formats(zf)

    def format_of(sheet: str, ref: str) -> str:
        style = cells[sheet][ref]["style"]
        return formats[style] if style < len(formats) else BUILTIN_NUMBER_FORMATS[0]

    report = {
        "engine": engine.pop("engine"),
        "workbook": workbook.name,
        "formulaCells": sum(len(refs) for refs in cells.values()),
        "poolWaitSeconds": attempt.waited,
        "memoryLimitMb": attempt.limit_mb,
        **engine,
    }
    if args.baseline:
        before = all_values(attempt.scratch.root / BASELINE_DIR / RECALCULATED_NAME, cells)
        report["comparedWith"] = "the baseline workbook, recalculated by the same engine"
    else:
        before = {sheet: {ref: c["value"] for ref, c in refs.items()} for sheet, refs in cells.items()}
        report["comparedWith"] = "the values stored in the workbook"
    changes = diff(before, computed, cells, volatile, format_of)
    report["changed"] = len(changes)
    report["changes"] = changes[: args.limit]
    report["volatileCells"] = len(volatile)
    report["volatile"] = sorted(volatile)[: args.limit]
    errors = [
        {"cell": f"{sheet}!{ref}", "value": computed[sheet][ref]["error"], "format": format_of(sheet, ref)}
        for sheet, refs in cells.items()
        for ref in refs
        if isinstance(computed.get(sheet, {}).get(ref), dict)
    ]
    report["errorCells"] = len(errors)
    report["errors"] = errors[: args.limit]
    uncalculated = set()
    if args.baseline:
        new_errors = [
            {"cell": change["cell"], "value": change["after"]["error"], "format": change["format"]}
            for change in changes
            if isinstance(change["after"], dict) and not isinstance(change["before"], dict)
        ]
        report["newErrors"] = new_errors[: args.limit]
        # A stored number LibreOffice cannot reproduce in either workbook: a function it lacks, or
        # one it calculates differently. Excel's number stays; the cell is named, not its dependants.
        unverified = [
            {
                "cell": f"{sheet}!{ref}",
                "value": jsonable(cell["value"]),
                "calculated": computed[sheet][ref]["error"],
                "format": format_of(sheet, ref),
            }
            for sheet, refs in cells.items()
            for ref, cell in refs.items()
            if f"{sheet}!{ref}" not in volatile
            and isinstance(cell["value"], float)
            and isinstance(computed.get(sheet, {}).get(ref), dict)
            and isinstance(before.get(sheet, {}).get(ref), dict)
        ]
        uncalculated = {entry["cell"] for entry in unverified}
        report["uncalculatedCells"] = len(unverified)
        report["uncalculated"] = unverified[: args.limit]
    if args.values:
        report["values"] = {
            sheet: {ref: jsonable(computed.get(sheet, {}).get(ref)) for ref in refs} for sheet, refs in cells.items()
        }
    if args.write_back:
        # A cell with no stored result always takes LibreOffice's. A cell with one keeps it when it
        # is volatile, or, with a baseline, when the edit did not move it: a value Excel and
        # LibreOffice disagree on, but the edit left alone, keeps Excel's.
        moved = {change["cell"] for change in changes}

        def refresh(sheet: str, ref: str) -> bool:
            if cells[sheet][ref]["value"] is None:
                return True
            if f"{sheet}!{ref}" in volatile or f"{sheet}!{ref}" in uncalculated:
                return False
            return not args.baseline or f"{sheet}!{ref}" in moved

        selected = {
            sheet: {ref: computed.get(sheet, {}).get(ref) for ref in refs if refresh(sheet, ref)}
            for sheet, refs in cells.items()
        }
        report["writeBack"] = write_back(
            workbook, selected, Path(args.write_back), args.full_calc_on_load, replace=False
        )
    report["totalSeconds"] = round(time.monotonic() - started, 3)
    report["peakRssMb"] = max(engine_peak, round(peak_rss_mb(), 1))
    text = json.dumps(report, indent=1, ensure_ascii=False)
    # Every output is complete before any takes its name, so a call that stops leaves none.
    if args.json:
        Path(args.json + PARTIAL_SUFFIX).write_text(text)
    if args.write_back:
        Path(args.write_back + PARTIAL_SUFFIX).replace(args.write_back)
    if args.json:
        Path(args.json + PARTIAL_SUFFIX).replace(args.json)
        print(json.dumps({k: v for k, v in report.items() if k not in REPORT_LISTS}))
    else:
        print(text)
    return 0


def convert(scratch: Scratch, target_spec: str, outdir: Path, files: list[str]) -> int:
    fmt, _, rest = target_spec.partition(":")
    _filter_name, _, options = rest.partition(":")
    office = Office(scratch, None)
    outdir.mkdir(parents=True, exist_ok=True)
    status = 0
    for index, name in enumerate(files):
        source = Path(name)
        target = outdir / f"{source.stem}.{fmt}"
        try:
            if not source.is_file():
                raise RuntimeError(f"{name} does not exist")
            copy = scratch.dir(f"in{index}") / source.name
            prepare_copy(source, copy)
            doc = office.load(copy)
            doc.save_as(target, fmt, options)
            doc.close()
            print(f"convert {source.resolve()} -> {target.resolve()} using LibreOfficeKit", flush=True)
        except RuntimeError as exc:
            print(f"Error: {exc}", file=sys.stderr, flush=True)
            status = 1
    return status


# soffice switches that change nothing about a headless --convert-to.
IGNORED_SWITCHES = {
    "headless", "invisible", "nologo", "norestore", "nolockcheck", "nodefault", "nofirststartwizard", "minimized",
}


def parse_soffice(argv: list[str]):
    """(target, outdir, files) for a plain headless --convert-to; NOT_HANDLED for anything else."""
    target = None
    outdir = None
    files = []
    i = 0
    while i < len(argv):
        arg = argv[i]
        if arg.startswith("-env:"):
            i += 1
            continue
        name = arg.lstrip("-")
        if arg.startswith("-") and name in IGNORED_SWITCHES:
            i += 1
            continue
        if arg.startswith("-") and name in ("convert-to", "outdir") and i + 1 < len(argv):
            if name == "convert-to":
                target = argv[i + 1]
            else:
                outdir = argv[i + 1]
            i += 2
            continue
        if arg.startswith("-"):
            return NOT_HANDLED
        files.append(arg)
        i += 1
    if target is None or not files:
        return NOT_HANDLED
    fmt, _, rest = target.partition(":")
    if fmt.lower() == "csv" and rest.partition(":")[2]:
        # LibreOfficeKit's saveAs drops empty filter-option tokens and rejoins the rest with ", ",
        # which shifts CSV tokens and breaks their true/false switches: refuse rather than mis-export.
        return CSV_OPTIONS_REFUSED
    return target, Path(outdir) if outdir else Path.cwd(), files


def unix_sockets_denied() -> bool:
    try:
        socket.socket(socket.AF_UNIX, socket.SOCK_STREAM).close()
        return False
    except PermissionError:
        return True


def exec_soffice(argv: list[str]) -> None:
    if not any(arg.startswith("-env:UserInstallation=") for arg in argv):
        profile = tempfile.mkdtemp(prefix="libreoffice-profile-", dir="/tmp")
        argv = [f"-env:UserInstallation=file://{profile}", *argv]
    os.execv(SOFFICE_REAL, ["soffice", *argv])


def main() -> None:
    if len(sys.argv) > 1 and sys.argv[1] == "soffice":
        argv = sys.argv[2:]
        denied = unix_sockets_denied()
        if denied and argv in (["--version"], ["-version"]):
            phases = [lambda attempt: print(Office(attempt.scratch, None).version())]
        else:
            parsed = parse_soffice(argv) if denied else NOT_HANDLED
            if parsed is NOT_HANDLED and not denied:
                exec_soffice(argv)
            if parsed is NOT_HANDLED or parsed == CSV_OPTIONS_REFUSED:
                # soffice.real cannot start without its unix socket: it would exit 1 with no output.
                print(CSV_OPTIONS_MESSAGE if parsed == CSV_OPTIONS_REFUSED else PLAIN_CONVERT_ONLY,
                      file=sys.stderr, flush=True)
                os._exit(1)
            phases = [lambda attempt: convert(attempt.scratch, *parsed)]
        try:
            code = run_in_pool("soffice", phases, [])
        except (RuntimeError, OSError) as exc:
            print(f"soffice: {exc}", file=sys.stderr, flush=True)
            code = 1
    else:
        parser = argparse.ArgumentParser(prog="lok")
        sub = parser.add_subparsers(dest="command", required=True)
        conv = sub.add_parser("convert")
        conv.set_defaults(tool="soffice")
        conv.add_argument("--convert-to", required=True)
        conv.add_argument("--outdir")
        conv.add_argument("files", nargs="+")
        recalc = sub.add_parser("recalc", prog="xlsx-recalc")
        recalc.set_defaults(tool=recalc.prog)
        recalc.add_argument("workbook")
        recalc.add_argument("--baseline", help="the unedited workbook; report only what the edit moved")
        recalc.add_argument("--json", help="write the full report here and print a one-line summary")
        recalc.add_argument("--values", action="store_true", help="include every formula cell's value")
        recalc.add_argument("--write-back", help="write a copy whose stored formula results are refreshed")
        recalc.add_argument("--full-calc-on-load", action=argparse.BooleanOptionalAction, default=True,
                            help="with --write-back, set fullCalcOnLoad so Excel recalculates on open (default on)")
        recalc.add_argument("--limit", type=int, default=200)
        edit = sub.add_parser("edit", prog="xlsx-edit")
        edit.set_defaults(tool=edit.prog)
        edit.add_argument("workbook")
        edit.add_argument("out", help="where the edited copy goes; every part the edits do not need is copied as is")
        edit.add_argument("--set", nargs=2, metavar=("CELL", "VALUE"), dest="edits", action=_EditOption,
                          help="a formula after =, TRUE or FALSE, a plain number, or else text; CELL is Sheet!A1")
        edit.add_argument("--text", nargs=2, metavar=("CELL", "TEXT"), dest="edits", action=_EditOption,
                          help="text as given, even when it looks like a number or a formula")
        edit.add_argument("--clear", nargs=1, metavar="CELL", dest="edits", action=_EditOption,
                          help="empty the cell and keep its format")
        edit.add_argument("--full-calc-on-load", action=argparse.BooleanOptionalAction, default=True,
                          help="set fullCalcOnLoad so Excel recalculates on open (default on)")
        args = parser.parse_args(sys.argv[1:])
        try:
            if args.command == "recalc":
                check_recalc_inputs(args)
                outputs = [output for output in (args.json, args.write_back) if output]
                phases = [lambda attempt: recalc_engine(args, attempt), lambda attempt: recalc_report(args, attempt)]
                code = run_in_pool(args.tool, phases, outputs)
            elif args.command == "edit":
                code = cmd_edit(args)
            else:
                outdir = Path(args.outdir or os.getcwd())
                code = run_in_pool(args.tool, [lambda attempt: convert(attempt.scratch, args.convert_to, outdir, args.files)], [])
        except (RuntimeError, OSError, KeyError, zipfile.BadZipFile) as exc:
            print(f"{args.tool}: {exc}", file=sys.stderr, flush=True)
            code = 1
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)


if __name__ == "__main__":
    main()
