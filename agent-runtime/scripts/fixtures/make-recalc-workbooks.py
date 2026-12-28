#!/usr/bin/env python3
"""Writes the synthetic workbooks the xlsx-recalc tests in src/toolbelt.test.ts read.

Every part is a literal XML string zipped with a fixed timestamp, so a rerun gives the same bytes
and nothing in the fixtures comes from a real workbook. Run it from the repository root:

  python3 scripts/fixtures/make-recalc-workbooks.py src

  toolbelt-recalc.fixture.xlsx           inputs B1=2 and B2=3; B3=B1*B2; a shared formula over C1:C3;
                                         a table with XLOOKUP over its columns; LET, _xlfn.SINGLE, NOW
                                         and a dependant of NOW; stored values as Excel writes them
  toolbelt-recalc.fixture.xlsm           the same sheet plus a fixed-byte vbaProject.bin, an x14 data
                                         validation, a drawing with one shape, customXml/item1.xml and
                                         a calcChain.xml
  toolbelt-recalc-novalues.fixture.xlsx  the .xlsx with no stored formula result and fullCalcOnLoad="1"
  toolbelt-recalc-spread.fixture.xlsx    a small debt spread with results a recalculation cannot simply
                                         confirm: chains that read TODAY() and NOW(), a rating, a flag
                                         and an empty text from a function LibreOffice lacks, a score
                                         stored as LibreOffice does not give it, RAND, and a what-if data table;
                                         INIA_OUTCOME_ names mark the leverage, the rating and the score
  toolbelt-recalc-covenant.fixture.xlsx  a covenant status from a function LibreOffice lacks and a rating that
                                         counts its breaches, so the rating reads BB whether or not the
                                         status is known, and a leverage TODAY() feeds; INIA_OUTCOME_ names mark
                                         both
  toolbelt-recalc-reads.fixture.xlsx     B1 and B2 read through a defined name, INDIRECT, OFFSET, a whole
                                         column and row, a table's column, a TODAY() cell, a data table and
                                         another cell, each stored as 7 where a recalculation gives 2; RAND
                                         and NOW behind defined names
  toolbelt-macro.fixture.ods             one sheet whose document-open event runs a Basic macro that
                                         writes /tmp/macro-ran.marker

Each .xlsx and .xlsm but the spread and the covenant also carries the defined name Choices (Sheet1!$E$2:$E$3) and a second cell
format, 0.0%, that no cell uses.
"""

import re
import sys
import zipfile
from pathlib import Path

FIXED_TIME = (1980, 1, 1, 0, 0, 0)
DECL = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'
MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
PKG_REL = "http://schemas.openxmlformats.org/package/2006/relationships"
CT = "application/vnd.openxmlformats-officedocument"

VBA_PROJECT_BYTES = b"SYNTHETIC-VBA-PROJECT-FIXTURE\x00" + bytes(range(256))

SHEET_ROWS = (
    '<row r="1">'
    '<c r="B1"><v>2</v></c>'
    '<c r="C1"><f t="shared" ref="C1:C3" si="0">B1*10</f><v>20</v></c>'
    "<c r=\"D1\"><f>_xlfn.LET(_xlpm.x,B1,_xlpm.x*2)</f><v>4</v></c>"
    '<c r="E1" t="s"><v>0</v></c>'
    '<c r="F1" t="s"><v>1</v></c>'
    '<c r="H1"><f>_xlfn.XLOOKUP("a",Table1[Key],Table1[Val])</f><v>102</v></c>'
    "</row>"
    '<row r="2">'
    '<c r="B2"><v>3</v></c>'
    '<c r="C2"><f t="shared" si="0"/><v>30</v></c>'
    '<c r="D2"><f>_xlfn.SINGLE(B1:B2)</f><v>3</v></c>'
    '<c r="E2" t="s"><v>2</v></c>'
    '<c r="F2"><f>B1+100</f><v>102</v></c>'
    "</row>"
    '<row r="3">'
    '<c r="B3"><f>B1*B2</f><v>6</v></c>'
    '<c r="C3"><f t="shared" si="0"/><v>60</v></c>'
    '<c r="D3"><f>NOW()</f><v>46000.5</v></c>'
    '<c r="E3" t="s"><v>3</v></c>'
    '<c r="F3"><v>7</v></c>'
    "</row>"
    '<row r="4">'
    '<c r="D4"><f>D3+1</f><v>46001.5</v></c>'
    "</row>"
)
FORMULA_CELLS = ("C1", "D1", "H1", "C2", "D2", "F2", "B3", "C3", "D3", "D4")

X14_VALIDATION = (
    '<extLst><ext uri="{CCE6A557-97BC-4b89-ADB6-D9C93CAAB3DF}" '
    'xmlns:x14="http://schemas.microsoft.com/office/spreadsheetml/2009/9/main">'
    '<x14:dataValidations count="1" xmlns:xm="http://schemas.microsoft.com/office/excel/2006/main">'
    '<x14:dataValidation type="list" allowBlank="1" showInputMessage="1" showErrorMessage="1">'
    "<x14:formula1><xm:f>$E$2:$E$3</xm:f></x14:formula1><xm:sqref>G1</xm:sqref>"
    "</x14:dataValidation></x14:dataValidations></ext></extLst>"
)


def sheet(rows: str, macro_enabled: bool) -> str:
    extra = '<drawing r:id="rId2"/>' if macro_enabled else ""
    tail = X14_VALIDATION if macro_enabled else ""
    return (
        f'{DECL}<worksheet xmlns="{MAIN}" xmlns:r="{REL}">'
        '<dimension ref="B1:H4"/>'
        f"<sheetData>{rows}</sheetData>"
        f'{extra}<tableParts count="1"><tablePart r:id="rId1"/></tableParts>{tail}'
        "</worksheet>"
    )


def sheet_rels(macro_enabled: bool) -> str:
    drawing = (
        f'<Relationship Id="rId2" Type="{REL}/drawing" Target="../drawings/drawing1.xml"/>' if macro_enabled else ""
    )
    return (
        f'{DECL}<Relationships xmlns="{PKG_REL}">'
        f'<Relationship Id="rId1" Type="{REL}/table" Target="../tables/table1.xml"/>{drawing}'
        "</Relationships>"
    )


def workbook(macro_enabled: bool, full_calc_on_load: bool) -> str:
    code_name = ' codeName="ThisWorkbook"' if macro_enabled else ""
    on_load = ' fullCalcOnLoad="1"' if full_calc_on_load else ""
    return (
        f'{DECL}<workbook xmlns="{MAIN}" xmlns:r="{REL}">'
        f"<workbookPr{code_name}/>"
        '<bookViews><workbookView xWindow="0" yWindow="0" windowWidth="16000" windowHeight="9000"/></bookViews>'
        '<sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets>'
        '<definedNames><definedName name="Choices">Sheet1!$E$2:$E$3</definedName></definedNames>'
        f'<calcPr calcId="191029"{on_load}/>'
        "</workbook>"
    )


def workbook_rels(macro_enabled: bool) -> str:
    extra = ""
    if macro_enabled:
        extra = (
            '<Relationship Id="rId4" Type="http://schemas.microsoft.com/office/2006/relationships/vbaProject" '
            'Target="vbaProject.bin"/>'
            f'<Relationship Id="rId5" Type="{REL}/calcChain" Target="calcChain.xml"/>'
            f'<Relationship Id="rId6" Type="{REL}/customXml" Target="../customXml/item1.xml"/>'
        )
    return (
        f'{DECL}<Relationships xmlns="{PKG_REL}">'
        f'<Relationship Id="rId1" Type="{REL}/worksheet" Target="worksheets/sheet1.xml"/>'
        f'<Relationship Id="rId2" Type="{REL}/styles" Target="styles.xml"/>'
        f'<Relationship Id="rId3" Type="{REL}/sharedStrings" Target="sharedStrings.xml"/>'
        f"{extra}</Relationships>"
    )


def content_types(macro_enabled: bool) -> str:
    main = (
        "application/vnd.ms-excel.sheet.macroEnabled.main+xml"
        if macro_enabled
        else f"{CT}.spreadsheetml.sheet.main+xml"
    )
    extra_default = '<Default Extension="bin" ContentType="application/vnd.ms-office.vbaProject"/>' if macro_enabled else ""
    extra_override = ""
    if macro_enabled:
        extra_override = (
            f'<Override PartName="/xl/drawings/drawing1.xml" ContentType="{CT}.drawing+xml"/>'
            f'<Override PartName="/xl/calcChain.xml" ContentType="{CT}.spreadsheetml.calcChain+xml"/>'
        )
    return (
        f'{DECL}<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        f'<Default Extension="xml" ContentType="application/xml"/>{extra_default}'
        f'<Override PartName="/xl/workbook.xml" ContentType="{main}"/>'
        f'<Override PartName="/xl/worksheets/sheet1.xml" ContentType="{CT}.spreadsheetml.worksheet+xml"/>'
        f'<Override PartName="/xl/styles.xml" ContentType="{CT}.spreadsheetml.styles+xml"/>'
        f'<Override PartName="/xl/sharedStrings.xml" ContentType="{CT}.spreadsheetml.sharedStrings+xml"/>'
        f'<Override PartName="/xl/tables/table1.xml" ContentType="{CT}.spreadsheetml.table+xml"/>'
        f"{extra_override}</Types>"
    )


ROOT_RELS = (
    f'{DECL}<Relationships xmlns="{PKG_REL}">'
    f'<Relationship Id="rId1" Type="{REL}/officeDocument" Target="xl/workbook.xml"/>'
    "</Relationships>"
)
STYLES = (
    f'{DECL}<styleSheet xmlns="{MAIN}">'
    '<numFmts count="1"><numFmt numFmtId="164" formatCode="0.0%"/></numFmts>'
    '<fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>'
    '<fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>'
    '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>'
    '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
    '<cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>'
    '<xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs>'
    '<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>'
    "</styleSheet>"
)
SHARED_STRINGS = (
    f'{DECL}<sst xmlns="{MAIN}" count="4" uniqueCount="4">'
    "<si><t>Key</t></si><si><t>Val</t></si><si><t>a</t></si><si><t>b</t></si></sst>"
)
TABLE = (
    f'{DECL}<table xmlns="{MAIN}" id="1" name="Table1" displayName="Table1" ref="E1:F3" totalsRowShown="0">'
    '<autoFilter ref="E1:F3"/>'
    '<tableColumns count="2"><tableColumn id="1" name="Key"/><tableColumn id="2" name="Val"/></tableColumns>'
    '<tableStyleInfo name="TableStyleMedium2" showFirstColumn="0" showLastColumn="0" showRowStripes="1" '
    'showColumnStripes="0"/></table>'
)
DRAWING = (
    f"{DECL}<xdr:wsDr "
    'xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" '
    'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">'
    "<xdr:twoCellAnchor>"
    "<xdr:from><xdr:col>9</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>"
    "<xdr:to><xdr:col>12</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>5</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>"
    '<xdr:sp macro="" textlink=""><xdr:nvSpPr><xdr:cNvPr id="2" name="Rectangle 1"/><xdr:cNvSpPr/></xdr:nvSpPr>'
    '<xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="1828800" cy="762000"/></a:xfrm>'
    '<a:prstGeom prst="rect"><a:avLst/></a:prstGeom></xdr:spPr></xdr:sp>'
    "<xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>"
)
CUSTOM_XML = f'{DECL}<fixture xmlns="urn:agent-runtime:recalc-fixture"><item>synthetic</item></fixture>'
CALC_CHAIN = (
    f'{DECL}<calcChain xmlns="{MAIN}">'
    + f'<c r="{FORMULA_CELLS[0]}" i="1"/>'
    + "".join(f'<c r="{ref}"/>' for ref in FORMULA_CELLS[1:])
    + "</calcChain>"
)


def write_package(path: Path, parts: list[tuple[str, bytes | str]]) -> None:
    with zipfile.ZipFile(path, "w") as zf:
        for name, data in parts:
            info = zipfile.ZipInfo(name, date_time=FIXED_TIME)
            info.compress_type = zipfile.ZIP_STORED if name == "mimetype" else zipfile.ZIP_DEFLATED
            zf.writestr(info, data.encode() if isinstance(data, str) else data)


def workbook_parts(macro_enabled: bool, stored_values: bool) -> list[tuple[str, bytes | str]]:
    rows = SHEET_ROWS if stored_values else re.sub(r"(</f>|<f [^>]*/>)<v>[^<]*</v>", r"\1", SHEET_ROWS)
    parts: list[tuple[str, bytes | str]] = [
        ("[Content_Types].xml", content_types(macro_enabled)),
        ("_rels/.rels", ROOT_RELS),
        ("xl/workbook.xml", workbook(macro_enabled, full_calc_on_load=not stored_values)),
        ("xl/_rels/workbook.xml.rels", workbook_rels(macro_enabled)),
        ("xl/worksheets/sheet1.xml", sheet(rows, macro_enabled)),
        ("xl/worksheets/_rels/sheet1.xml.rels", sheet_rels(macro_enabled)),
        ("xl/tables/table1.xml", TABLE),
        ("xl/styles.xml", STYLES),
        ("xl/sharedStrings.xml", SHARED_STRINGS),
    ]
    if macro_enabled:
        parts += [
            ("xl/vbaProject.bin", VBA_PROJECT_BYTES),
            ("xl/drawings/drawing1.xml", DRAWING),
            ("xl/calcChain.xml", CALC_CHAIN),
            ("customXml/item1.xml", CUSTOM_XML),
        ]
    return parts


SPREAD_LACKING = "_xlfn.NOSUCHFUNCTION(B1)"
SPREAD_ROWS = (
    ("Debt", "<v>400</v>"),
    ("EBITDA", "<v>160</v>"),
    ("Maturity (1 January 2100)", "<v>73051</v>"),
    ("Debt not yet due", "<f>IF(B3&gt;TODAY(),B1,0)</f><v>400</v>"),
    ("Leverage", "<f>B4/B2</f><v>2.5</v>"),
    ("Days to maturity", "<f>B3-NOW()</f><v>27000.5</v>"),
    ("Rating", f'str:<f>{SPREAD_LACKING}</f><v>BB</v>'),
    ("Investment grade", f'b:<f>{SPREAD_LACKING}</f><v>1</v>'),
    # Stored as no engine gives it. IFERROR around a missing function would do the same, but
    # LibreOffice answers that differently on ARM and x86.
    ("Score", "<f>IF(B1&gt;0,1,0)</f><v>7</v>"),
    ("Simulated loss", "<f>RAND()*B1</f><v>50</v>"),
    ("Interest", "<v>20</v>"),
    ("Interest cover", "<f>B2/B11</f><v>8</v>"),
    ("Yield while open", "<f>IF(TODAY()&gt;0,100/B1,0)</f><v>0.25</v>"),
    ("Override", f'str:<f>{SPREAD_LACKING}</f><v></v>'),
    ("Note", "str:<f>IF(B2&gt;0,\"TODAY() isn't a call\",\"\")</f><v>TODAY() isn't a call</v>"),
)
# Leverage for three levels of EBITDA: E2:E4 are one data table, whose formula only E2 carries.
SPREAD_TABLE = {
    1: "<c r=\"E1\"><f>B1/B2</f><v>2.5</v></c>",
    2: '<c r="D2"><v>100</v></c><c r="E2"><f t="dataTable" ref="E2:E4" dt2D="0" dtr="0" r1="B2"/><v>4</v></c>',
    3: '<c r="D3"><v>160</v></c><c r="E3"><v>2.5</v></c>',
    4: '<c r="D4"><v>200</v></c><c r="E4"><v>2</v></c>',
}
SPREAD_OUTCOMES = {"Leverage": "B5", "Rating": "B7", "Score": "B9"}
COVENANT_ROWS = (
    ("Debt", "<v>400</v>"),
    ("Covenant status", f'str:<f>{SPREAD_LACKING}</f><v>OK</v>'),
    ("Rating", 'str:<f>IF(COUNTIF(B2:B2,"Breach")&gt;0,"B","BB")</f><v>BB</v>'),
    ("Interest", "<v>20</v>"),
    ("EBITDA", "<v>160</v>"),
    ("Leverage today", "<f>IF(TODAY()&gt;0,B1/B5,0)</f><v>2.5</v>"),
)
COVENANT_OUTCOMES = {"Rating": "B3", "Leverage": "B6"}


def labelled_sheet(labelled: tuple[tuple[str, str], ...], beside: dict[int, str]) -> str:
    rows = ""
    for row, (label, content) in enumerate(labelled, start=1):
        kind, separator, body = content.partition(":<")
        typed = f' t="{kind}"><{body}' if separator else f">{content}"
        rows += (
            f'<row r="{row}"><c r="A{row}" t="inlineStr"><is><t>{label}</t></is></c>'
            f'<c r="B{row}"{typed}</c>{beside.get(row, "")}</row>'
        )
    return f'{DECL}<worksheet xmlns="{MAIN}"><dimension ref="A1:E{len(labelled)}"/><sheetData>{rows}</sheetData></worksheet>'


def labelled_parts(name: str, outcomes: dict[str, str], sheet_xml: str) -> list[tuple[str, bytes | str]]:
    names = "".join(
        f'<definedName name="INIA_OUTCOME_{label}">{name}!$B${ref[1:]}</definedName>'
        for label, ref in outcomes.items()
    )
    package = dict(workbook_parts(macro_enabled=False, stored_values=True))
    return [
        ("[Content_Types].xml", re.sub(r'<Override PartName="/xl/(tables|sharedStrings)[^>]*/>', "", str(package["[Content_Types].xml"]))),
        ("_rels/.rels", ROOT_RELS),
        (
            "xl/workbook.xml",
            f'{DECL}<workbook xmlns="{MAIN}" xmlns:r="{REL}"><sheets><sheet name="{name}" sheetId="1" r:id="rId1"/></sheets>'
            f'<definedNames>{names}</definedNames><calcPr calcId="191029"/></workbook>',
        ),
        (
            "xl/_rels/workbook.xml.rels",
            f'{DECL}<Relationships xmlns="{PKG_REL}">'
            f'<Relationship Id="rId1" Type="{REL}/worksheet" Target="worksheets/sheet1.xml"/>'
            f'<Relationship Id="rId2" Type="{REL}/styles" Target="styles.xml"/></Relationships>',
        ),
        ("xl/worksheets/sheet1.xml", sheet_xml),
        ("xl/styles.xml", STYLES),
    ]


# Column D counts the numbers in B1:B2 (G2:G3 for the data table), so no edit of B1 moves a result.
READS = (
    'COUNT(Figures)',
    'COUNT(INDIRECT("B1:B2"))',
    'COUNT(OFFSET(B2,-1,0,2,1))',
    'COUNT(B:B)',
    'COUNT(1:1)',
    'COUNT(Table1[Figure])',
    'IF(TODAY()&gt;0,COUNT(B1:B2),0)',
    'COUNT(G2:G3)',
    'D1',
    'COUNT(K1:K2)',
    'Simulated',
    'SUM(I:I)',
    'Moment*B1',
)
READS_CELLS = {
    1: '<c r="A1" t="inlineStr"><is><t>Figure</t></is></c><c r="B1"><v>400</v></c>',
    2: '<c r="A2"><v>5</v></c><c r="B2"><v>160</v></c>',
    3: '<c r="A3"><v>6</v></c>',
}
READS_TABLE = {
    1: '<c r="G1"><f>B1/B2</f><v>2.5</v></c><c r="K1"><v>1</v></c>',
    2: '<c r="F2"><v>100</v></c><c r="G2"><f t="dataTable" ref="G2:G3" dt2D="0" dtr="0" r1="B2"/><v>4</v></c><c r="K2"><v>1</v></c>',
    3: '<c r="F3"><v>160</v></c><c r="G3"><v>2.5</v></c>',
    5: '<c r="I5"><f>RAND()</f><v>0.5</v></c>',
}
READS_NAMES = {"Figures": "Reads!$B$1:$B$2", "Simulated": "RAND()", "Moment": "NOW()"}


def reads_parts() -> list[tuple[str, bytes | str]]:
    package = dict(workbook_parts(macro_enabled=False, stored_values=True))
    names = "".join(f'<definedName name="{name}">{text}</definedName>' for name, text in sorted(READS_NAMES.items()))
    rows = "".join(
        f'<row r="{row}">{READS_CELLS.get(row, "")}<c r="D{row}"><f>{formula}</f><v>7</v></c>{READS_TABLE.get(row, "")}</row>'
        for row, formula in enumerate(READS, start=1)
    )
    table = (
        f'{DECL}<table xmlns="{MAIN}" id="1" name="Table1" displayName="Table1" ref="A1:A3" totalsRowShown="0">'
        '<autoFilter ref="A1:A3"/><tableColumns count="1"><tableColumn id="1" name="Figure"/></tableColumns></table>'
    )
    replaced = {
        "xl/workbook.xml": re.sub(
            r"<sheets>.*</definedNames>",
            f'<sheets><sheet name="Reads" sheetId="1" r:id="rId1"/></sheets><definedNames>{names}</definedNames>',
            str(package["xl/workbook.xml"]),
        ),
        "xl/worksheets/sheet1.xml": f'{DECL}<worksheet xmlns="{MAIN}" xmlns:r="{REL}"><sheetData>{rows}</sheetData>'
        '<tableParts count="1"><tablePart r:id="rId1"/></tableParts></worksheet>',
        "xl/tables/table1.xml": table,
    }
    return [(name, replaced.get(name, data)) for name, data in package.items()]


MACRO_MARKER = "/tmp/macro-ran.marker"
ODS_MANIFEST = (
    f"{DECL}"
    '<manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.3">'
    '<manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.spreadsheet"/>'
    '<manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>'
    '<manifest:file-entry manifest:full-path="Basic/script-lc.xml" manifest:media-type="text/xml"/>'
    '<manifest:file-entry manifest:full-path="Basic/Standard/script-lb.xml" manifest:media-type="text/xml"/>'
    '<manifest:file-entry manifest:full-path="Basic/Standard/Module1.xml" manifest:media-type="text/xml"/>'
    "</manifest:manifest>"
)
ODS_CONTENT = (
    f"{DECL}"
    '<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" '
    'xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" '
    'xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" '
    'xmlns:script="urn:oasis:names:tc:opendocument:xmlns:script:1.0" '
    'xmlns:xlink="http://www.w3.org/1999/xlink" office:version="1.3">'
    "<office:scripts><office:event-listeners>"
    '<script:event-listener script:language="ooo:script" script:event-name="dom:load" '
    'xlink:href="vnd.sun.star.script:Standard.Module1.Main?language=Basic&amp;location=document" xlink:type="simple"/>'
    "</office:event-listeners></office:scripts>"
    "<office:body><office:spreadsheet><table:table table:name=\"Sheet1\"><table:table-row>"
    '<table:table-cell office:value-type="float" office:value="1"><text:p>1</text:p></table:table-cell>'
    "</table:table-row></table:table></office:spreadsheet></office:body></office:document-content>"
)
ODS_LIBRARIES = (
    f"{DECL}"
    '<library:libraries xmlns:library="http://openoffice.org/2000/library" xmlns:xlink="http://www.w3.org/1999/xlink">'
    '<library:library library:name="Standard" library:link="false"/></library:libraries>'
)
ODS_LIBRARY = (
    f"{DECL}"
    '<library:library xmlns:library="http://openoffice.org/2000/library" library:name="Standard" '
    'library:readonly="false" library:passwordprotected="false"><library:element library:name="Module1"/>'
    "</library:library>"
)
ODS_MODULE = (
    f"{DECL}"
    '<script:module xmlns:script="http://openoffice.org/2000/script" script:name="Module1" '
    'script:language="StarBasic" script:moduleType="normal">Sub Main\n'
    f"Open &quot;{MACRO_MARKER}&quot; For Output As #1\n"
    "Print #1, &quot;ran&quot;\n"
    "Close #1\n"
    "End Sub\n"
    "</script:module>"
)


def main() -> None:
    out = Path(sys.argv[1] if len(sys.argv) > 1 else "src")
    write_package(out / "toolbelt-recalc.fixture.xlsx", workbook_parts(macro_enabled=False, stored_values=True))
    write_package(out / "toolbelt-recalc.fixture.xlsm", workbook_parts(macro_enabled=True, stored_values=True))
    write_package(
        out / "toolbelt-recalc-novalues.fixture.xlsx", workbook_parts(macro_enabled=False, stored_values=False)
    )
    write_package(
        out / "toolbelt-recalc-spread.fixture.xlsx",
        labelled_parts("Spread", SPREAD_OUTCOMES, labelled_sheet(SPREAD_ROWS, SPREAD_TABLE)),
    )
    write_package(
        out / "toolbelt-recalc-covenant.fixture.xlsx",
        labelled_parts("Covenant", COVENANT_OUTCOMES, labelled_sheet(COVENANT_ROWS, {})),
    )
    write_package(out / "toolbelt-recalc-reads.fixture.xlsx", reads_parts())
    write_package(
        out / "toolbelt-macro.fixture.ods",
        [
            ("mimetype", "application/vnd.oasis.opendocument.spreadsheet"),
            ("META-INF/manifest.xml", ODS_MANIFEST),
            ("content.xml", ODS_CONTENT),
            ("Basic/script-lc.xml", ODS_LIBRARIES),
            ("Basic/Standard/script-lb.xml", ODS_LIBRARY),
            ("Basic/Standard/Module1.xml", ODS_MODULE),
        ],
    )


if __name__ == "__main__":
    main()
