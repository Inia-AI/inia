#!/usr/bin/env python3
"""Makes the cell check's fixtures: a synthetic macro workbook with a chart, a shared formula, a
calculation chain, a list validation and a defined name that points to another workbook, and the
copies the runtime's own tools make of it.

Each edit runs xlsx-edit as the runtime ships it: the lok.py of an agent-runtime release, run as
`lok.py edit`. The recalculation follows xlsx-recalc --baseline ORIGINAL --write-back: LibreOffice
recalculates both workbooks with the profile lok.py writes, and lok.py's own functions pick the moved
results and write them back. Only the LibreOffice binding differs: soffice --convert-to here, in
place of LibreOfficeKit in the runtime image.

  python3 -I make_fixtures.py --lok-0411 LOK_PY --lok-049 LOK_PY --soffice SOFFICE OUT_DIR

The lok.py files come from the agent-runtime tags v0.4.11 and v0.4.9:
  git -C agent-runtime show v0.4.11:toolbelt/libreoffice/lok.py > lok-0.4.11.py
"""

import argparse
import importlib.util
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
PKG_REL = "http://schemas.openxmlformats.org/package/2006/relationships"
DECLARATION = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'

STRINGS = ["Item", "Value", "Double", "Revenue", "Costs", "Status", "Draft", "Profit", "Doubled rate", "Linked"]

PARTS = {
    "[Content_Types].xml": f"""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">\
<Default Extension="bin" ContentType="application/vnd.ms-office.vbaProject"/>\
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>\
<Default Extension="xml" ContentType="application/xml"/>\
<Override PartName="/xl/workbook.xml" ContentType="application/vnd.ms-excel.sheet.macroEnabled.main+xml"/>\
<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>\
<Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>\
<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>\
<Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>\
<Override PartName="/xl/calcChain.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.calcChain+xml"/>\
<Override PartName="/xl/externalLinks/externalLink1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.externalLink+xml"/>\
<Override PartName="/xl/drawings/drawing1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/>\
<Override PartName="/xl/charts/chart1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>\
</Types>""",
    "_rels/.rels": f"""<Relationships xmlns="{PKG_REL}">\
<Relationship Id="rId1" Type="{REL}/officeDocument" Target="xl/workbook.xml"/></Relationships>""",
    "xl/workbook.xml": f"""<workbook xmlns="{MAIN}" xmlns:r="{REL}">\
<fileVersion appName="xl" lastEdited="7" lowestEdited="7" rupBuild="27328"/>\
<workbookPr codeName="ThisWorkbook" defaultThemeVersion="166925"/>\
<bookViews><workbookView xWindow="0" yWindow="0" windowWidth="28800" windowHeight="12300"/></bookViews>\
<sheets><sheet name="Inputs" sheetId="1" r:id="rId1"/><sheet name="Summary" sheetId="2" r:id="rId2"/></sheets>\
<externalReferences><externalReference r:id="rId7"/></externalReferences>\
<definedNames><definedName name="Rate">Inputs!$B$2</definedName><definedName name="SourceData">[1]Sheet1!$A$1</definedName></definedNames>\
<calcPr calcId="191029"/></workbook>""",
    "xl/_rels/workbook.xml.rels": f"""<Relationships xmlns="{PKG_REL}">\
<Relationship Id="rId1" Type="{REL}/worksheet" Target="worksheets/sheet1.xml"/>\
<Relationship Id="rId2" Type="{REL}/worksheet" Target="worksheets/sheet2.xml"/>\
<Relationship Id="rId3" Type="{REL}/styles" Target="styles.xml"/>\
<Relationship Id="rId4" Type="{REL}/sharedStrings" Target="sharedStrings.xml"/>\
<Relationship Id="rId5" Type="{REL}/calcChain" Target="calcChain.xml"/>\
<Relationship Id="rId6" Type="http://schemas.microsoft.com/office/2006/relationships/vbaProject" Target="vbaProject.bin"/>\
<Relationship Id="rId7" Type="{REL}/externalLink" Target="externalLinks/externalLink1.xml"/>\
</Relationships>""",
    "xl/worksheets/sheet1.xml": f"""<worksheet xmlns="{MAIN}" xmlns:r="{REL}" \
xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" \
xmlns:x14ac="http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac" mc:Ignorable="x14ac">\
<sheetPr codeName="Sheet1"/><dimension ref="A1:C4"/><sheetViews><sheetView tabSelected="1" workbookViewId="0"/></sheetViews>\
<sheetFormatPr defaultRowHeight="15" x14ac:dyDescent="0.25"/><cols><col min="2" max="3" width="12" style="1" customWidth="1"/></cols>\
<sheetData>\
<row r="1" spans="1:3" x14ac:dyDescent="0.25"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c></row>\
<row r="2" spans="1:3" x14ac:dyDescent="0.25"><c r="A2" t="s"><v>3</v></c><c r="B2" s="1"><v>100</v></c>\
<c r="C2" s="1"><f t="shared" ref="C2:C3" si="0">B2*2</f><v>200</v></c></row>\
<row r="3" spans="1:3" x14ac:dyDescent="0.25"><c r="A3" t="s"><v>4</v></c><c r="B3" s="1"><v>40</v></c>\
<c r="C3" s="1"><f t="shared" si="0"/><v>80</v></c></row>\
<row r="4" spans="1:3" x14ac:dyDescent="0.25"><c r="A4" t="s"><v>5</v></c><c r="B4" s="1" t="s"><v>6</v></c></row>\
</sheetData>\
<dataValidations count="1"><dataValidation type="list" allowBlank="1" showInputMessage="1" showErrorMessage="1" sqref="B4">\
<formula1>"Draft,Final"</formula1></dataValidation></dataValidations>\
<pageMargins left="0.7" right="0.7" top="0.75" bottom="0.75" header="0.3" footer="0.3"/><drawing r:id="rId1"/></worksheet>""",
    "xl/worksheets/_rels/sheet1.xml.rels": f"""<Relationships xmlns="{PKG_REL}">\
<Relationship Id="rId1" Type="{REL}/drawing" Target="../drawings/drawing1.xml"/></Relationships>""",
    "xl/worksheets/sheet2.xml": f"""<worksheet xmlns="{MAIN}" xmlns:r="{REL}">\
<sheetPr codeName="Sheet2"/><dimension ref="A1:B3"/><sheetViews><sheetView workbookViewId="0"/></sheetViews>\
<sheetFormatPr defaultRowHeight="15"/><sheetData>\
<row r="1" spans="1:2"><c r="A1" t="s"><v>7</v></c><c r="B1"><f>Inputs!B2-Inputs!B3</f><v>60</v></c></row>\
<row r="2" spans="1:2"><c r="A2" t="s"><v>8</v></c><c r="B2"><f>Rate*2</f><v>200</v></c></row>\
<row r="3" spans="1:2"><c r="A3" t="s"><v>9</v></c><c r="B3"><f>SourceData</f><v>5</v></c></row>\
</sheetData><pageMargins left="0.7" right="0.7" top="0.75" bottom="0.75" header="0.3" footer="0.3"/></worksheet>""",
    "xl/styles.xml": f"""<styleSheet xmlns="{MAIN}">\
<fonts count="1"><font><sz val="11"/><name val="Calibri"/><family val="2"/></font></fonts>\
<fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>\
<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>\
<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>\
<cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>\
<xf numFmtId="3" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>\
<xf numFmtId="10" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs>\
<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""",
    "xl/sharedStrings.xml": f"""<sst xmlns="{MAIN}" count="{len(STRINGS)}" uniqueCount="{len(STRINGS)}">"""
    + "".join(f"<si><t>{text}</t></si>" for text in STRINGS) + "</sst>",
    "xl/calcChain.xml": f"""<calcChain xmlns="{MAIN}"><c r="C2" i="1"/><c r="C3"/><c r="B1" i="2"/><c r="B2"/><c r="B3"/></calcChain>""",
    "xl/externalLinks/externalLink1.xml": f"""<externalLink xmlns="{MAIN}" xmlns:r="{REL}"><externalBook r:id="rId1">\
<sheetNames><sheetName val="Sheet1"/></sheetNames><sheetDataSet><sheetData sheetId="0"><row r="1"><cell r="A1"><v>5</v></cell></row>\
</sheetData></sheetDataSet></externalBook></externalLink>""",
    "xl/externalLinks/_rels/externalLink1.xml.rels": f"""<Relationships xmlns="{PKG_REL}">\
<Relationship Id="rId1" Type="{REL}/externalLinkPath" Target="file:///C:/data/source.xlsx" TargetMode="External"/></Relationships>""",
    "xl/drawings/drawing1.xml": f"""<xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" \
xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><xdr:twoCellAnchor>\
<xdr:from><xdr:col>4</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>\
<xdr:to><xdr:col>10</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>15</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>\
<xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="2" name="Chart 1"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>\
<xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic>\
<a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart">\
<c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:r="{REL}" r:id="rId1"/>\
</a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>""",
    "xl/drawings/_rels/drawing1.xml.rels": f"""<Relationships xmlns="{PKG_REL}">\
<Relationship Id="rId1" Type="{REL}/chart" Target="../charts/chart1.xml"/></Relationships>""",
    "xl/charts/chart1.xml": """<c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" \
xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><c:chart><c:plotArea><c:layout/>\
<c:barChart><c:barDir val="col"/><c:grouping val="clustered"/><c:varyColors val="0"/>\
<c:ser><c:idx val="0"/><c:order val="0"/><c:cat><c:strRef><c:f>Inputs!$A$2:$A$3</c:f></c:strRef></c:cat>\
<c:val><c:numRef><c:f>Inputs!$B$2:$B$3</c:f></c:numRef></c:val></c:ser><c:axId val="1"/><c:axId val="2"/></c:barChart>\
<c:catAx><c:axId val="1"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="b"/>\
<c:crossAx val="2"/></c:catAx><c:valAx><c:axId val="2"/><c:scaling><c:orientation val="minMax"/></c:scaling>\
<c:delete val="0"/><c:axPos val="l"/><c:crossAx val="1"/></c:valAx></c:plotArea></c:chart></c:chartSpace>""",
}

# Not a VBA project: synthetic bytes in its place, so the fixture holds no code. The check only
# compares the part's bytes.
VBA_PROJECT = b"synthetic stand-in for a macro project, compared byte for byte\n" * 64

RECALC_PROFILE = "registrymodifications.xcu"


def write_original(path: Path) -> None:
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as package:
        for name, xml in PARTS.items():
            package.writestr(name, DECLARATION + xml)
        package.writestr("xl/vbaProject.bin", VBA_PROJECT)


def load(path: Path):
    spec = importlib.util.spec_from_file_location("lok_" + path.stem.replace(".", "_").replace("-", "_"), path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def xlsx_edit(lok_py: Path, original: Path, out: Path, *edits: str) -> None:
    subprocess.run([sys.executable, "-I", str(lok_py), "edit", str(original), str(out), *edits], check=True)


def recalculated(lok, soffice: str, workbook: Path, scratch: Path) -> Path:
    """The workbook as LibreOffice saves it after a full recalculation, with lok.py's profile."""
    profile = scratch / "profile"
    (profile / "user").mkdir(parents=True, exist_ok=True)
    items = lok.SAFETY_ITEMS + lok.ENGINE_ITEMS.format(link_never=lok.LINK_UPDATE_NEVER)
    items += lok.RECALC_ITEMS.format(mode=lok.RECALC_ALWAYS)
    (profile / "user" / RECALC_PROFILE).write_text(lok.XCU_HEAD + items + "</oor:items>\n")
    outdir = scratch / "out"
    subprocess.run(
        [soffice, f"-env:UserInstallation={profile.as_uri()}", "--headless", "--convert-to", "xlsx",
         "--outdir", str(outdir), str(workbook)],
        check=True, capture_output=True,
    )
    return outdir / (workbook.stem + ".xlsx")


def xlsx_recalc_write_back(lok, soffice: str, baseline: Path, edited: Path, out: Path) -> None:
    """xlsx-recalc EDITED --baseline BASELINE --write-back OUT, as recalc_report picks the cells."""
    with tempfile.TemporaryDirectory() as first, tempfile.TemporaryDirectory() as second:
        cells = lok.formula_cells(edited)
        volatile = lok.volatile_cells(cells)
        computed = lok.all_values(recalculated(lok, soffice, edited, Path(first)), cells)
        before = lok.all_values(recalculated(lok, soffice, baseline, Path(second)), cells)
    moved = {change["cell"] for change in lok.diff(before, computed, cells, volatile, lambda sheet, ref: "General")}
    uncalculated = {
        f"{sheet}!{ref}"
        for sheet, refs in cells.items()
        for ref, cell in refs.items()
        if isinstance(cell["value"], float)
        and isinstance(computed.get(sheet, {}).get(ref), dict)
        and isinstance(before.get(sheet, {}).get(ref), dict)
    }

    def refresh(sheet: str, ref: str) -> bool:
        if cells[sheet][ref]["value"] is None:
            return True
        if f"{sheet}!{ref}" in volatile or f"{sheet}!{ref}" in uncalculated:
            return False
        return f"{sheet}!{ref}" in moved

    selected = {
        sheet: {ref: computed.get(sheet, {}).get(ref) for ref in refs if refresh(sheet, ref)}
        for sheet, refs in cells.items()
    }
    print(lok.write_back(edited, selected, out, True))


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--lok-0411", type=Path, required=True)
    parser.add_argument("--lok-049", type=Path, required=True)
    parser.add_argument("--soffice", default="soffice")
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    out: Path = args.out
    out.mkdir(parents=True, exist_ok=True)
    lok = load(args.lok_0411)

    original = out / "original.xlsm"
    write_original(original)

    with tempfile.TemporaryDirectory() as scratch:
        edited = Path(scratch) / "values.xlsm"
        xlsx_edit(args.lok_0411, original, edited, "--set", "Inputs!B2", "120", "--text", "Inputs!B4", "Final")
        xlsx_recalc_write_back(lok, args.soffice, original, edited, out / "edit-values.xlsm")

        edited = Path(scratch) / "formulas.xlsm"
        xlsx_edit(args.lok_0411, original, edited,
                  "--set", "Inputs!C2", "=B2*3", "--set", "Inputs!D3", "=B3+1", "--set", "Inputs!D5", "=SUM(B2:B3)")
        xlsx_recalc_write_back(lok, args.soffice, original, edited, out / "edit-formulas.xlsm")

    xlsx_edit(args.lok_0411, original, out / "edit-outside-name.xlsm", "--set", "Summary!B2", "=SourceData*2")
    xlsx_edit(args.lok_0411, original, out / "edit-outside-list.xlsm", "--text", "Inputs!B4", "Pending")
    # 0.4.9 wrote a newer function as given; 0.4.11 adds the _xlfn. prefix Excel stores.
    xlsx_edit(args.lok_049, original, out / "edit-unprefixed-0.4.9.xlsm", "--set", "Inputs!D5", "=XLOOKUP(B3,B2:B3,C2:C3)")


if __name__ == "__main__":
    main()
