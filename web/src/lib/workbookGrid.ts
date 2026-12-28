import type {
  WorkbookPreview,
  WorkbookPreviewCell,
  WorkbookPreviewGap,
  WorkbookPreviewSheet,
  WorkbookPreviewStyle,
} from '@/api/workflowReports/schema'
import { splitCell } from '@/lib/workbookChanges'
import { columnNumber } from '@/lib/workbookStory'

export interface GridPlace {
  row: number
  column: number
}

export interface GridGap extends WorkbookPreviewGap {
  kind: 'gap'
  size: number
  /** Lines the workbook itself hides, with no change on them: a thin mark, as Excel shows them. */
  quiet: boolean
}

export interface GridColumn {
  kind: 'line'
  index: number
  letters: string
  size: number
  hidden: boolean
  /** Sticks to the side while the sheet scrolls, at this distance from it. */
  stuckAt: number | null
}

export interface GridCell extends GridPlace {
  address: string
  data: WorkbookPreviewCell | null
  look: WorkbookPreviewStyle
  columnSpan: number
  rowSpan: number
  /** The last column of a merged cell, else its own. */
  lastColumn: number
  /** How far a text runs over the empty cells after it, as Excel lets it. */
  reach: number | null
}

/** The place of a column gap in a row. */
export interface GridSkip {
  skip: number
}

export interface GridRow {
  kind: 'line'
  index: number
  size: number
  hidden: boolean
  stuckAt: number | null
  cells: (GridCell | GridSkip)[]
}

export interface GridLayout {
  columns: (GridColumn | GridGap)[]
  rows: (GridRow | GridGap)[]
  labelColumn: number | null
  width: number
}

export const HEADER_HEIGHT = 24
export const NUMBER_WIDTH = 44
const ROW_HEIGHT = 25
const CHANGED_ROW_HEIGHT = 38
const LINE_HEIGHT = 17
const MAX_TEXT_LINES = 3
const PIXELS_PER_CHARACTER = 7
const PIXELS_PER_DIGIT = 8
const CELL_PADDING = 14
const MIN_COLUMN = 26
const MAX_COLUMN = 300
const BLANK_COLUMN = 72
const COLUMN_GAP = 74
const QUIET_GAP = 8
const BLANK_ROWS = 24
const LABEL_TEXTS = 2
const NARROW_ROOM = 480
const NARROW_LABEL = 150
/** The most of the width that the columns at the side may keep while the sheet scrolls. */
const MAX_STUCK = 0.5
const MAX_STUCK_HEIGHT = 170

const PLAIN: WorkbookPreviewStyle = {}

export const columnLetters = (column: number): string => {
  let letters = ''
  for (let left = column; left > 0; left = Math.floor((left - 1) / 26)) {
    letters = String.fromCharCode(65 + ((left - 1) % 26)) + letters
  }
  return letters
}

export const addressOf = ({ row, column }: GridPlace) => `${columnLetters(column)}${row}`

/** A cell named with its sheet, as the draft names it, as a place in the preview. */
export function placeIn(preview: WorkbookPreview, cell: string): { sheet: string; place: GridPlace } | null {
  const { sheet: name, address } = splitCell(cell)
  const parts = /^([A-Z]+)(\d+)$/i.exec(address)
  const sheet = preview.sheets.find(candidate => candidate.name.toLowerCase() === name.toLowerCase())
  if (!parts || !sheet) {
    return null
  }
  const place = { row: Number(parts[2]), column: columnNumber(parts[1]!.toUpperCase()) }
  const shown = sheet.rows.some(row => row.index === place.row) && sheet.columns.some(column => column.index === place.column)
  return shown ? { sheet: sheet.name, place } : null
}

export const cellAt = (preview: WorkbookPreview, { sheet, place }: { sheet: string; place: GridPlace }): WorkbookPreviewCell | null =>
  preview.sheets.find(({ name }) => name === sheet)?.rows.find(row => row.index === place.row)?.cells.find(cell => cell.column === place.column) ?? null

const spanOf = (range: string) => {
  const [first, last = first] = range.split(':')
  const read = (address: string) => {
    const parts = /^([A-Z]+)(\d+)$/i.exec(address)
    return parts ? { row: Number(parts[2]), column: columnNumber(parts[1]!.toUpperCase()) } : null
  }
  const [from, to] = [read(first!), read(last!)]
  return from && to ? { from, to } : null
}

/** The column that names the rows: the first before the figures that holds several texts. */
function labelColumnOf(sheet: WorkbookPreviewSheet): number | null {
  const cells = sheet.rows.flatMap(row => row.cells)
  const figures = sheet.columns.find(({ index }) => cells.filter(cell => cell.column === index && cell.isNumber).length >= LABEL_TEXTS)
  const texts = (column: number) => cells.filter(cell => cell.column === column && cell.shown && !cell.isNumber).length
  return sheet.columns.find(({ index }) => index < (figures?.index ?? Infinity) && texts(index) >= LABEL_TEXTS)?.index ?? null
}

const startOf = (line: { index: number } | { first: number }) => ('index' in line ? line.index : line.first)

const withGaps = <Line extends { index: number }>(lines: readonly Line[], gaps: readonly WorkbookPreviewGap[], size: number): (Line | GridGap)[] =>
  [
    ...lines,
    ...gaps.map(gap => {
      const quiet = !!gap.hidden && gap.edited + gap.moved === 0
      return { ...gap, kind: 'gap' as const, quiet, size: quiet ? QUIET_GAP : size }
    }),
  ].sort((a, b) => startOf(a) - startOf(b))

const textWidth = (text: string | null | undefined) => (text?.length ?? 0) * PIXELS_PER_DIGIT + CELL_PADDING

/** The width each column needs so that no figure is cut, which would show another figure. */
function figureWidths(sheet: WorkbookPreviewSheet): Map<number, number> {
  const widths = new Map<number, number>()
  for (const { column, isNumber, shown, wasShown } of sheet.rows.flatMap(row => row.cells)) {
    if (isNumber) {
      widths.set(column, Math.max(widths.get(column) ?? 0, textWidth(shown), textWidth(wasShown)))
    }
  }
  return widths
}

/** The cell's old value, when the cell shows another one now. */
export const oldValueOf = (cell: WorkbookPreviewCell | null | undefined): string | null =>
  cell?.mark && cell.wasShown && cell.wasShown !== cell.shown ? cell.wasShown : null

/** The row that holds the column headings of the cells a draft names, for a workbook that does not freeze it. */
export function headingRowOf(sheet: WorkbookPreviewSheet, cells: readonly { place: GridPlace; heading: string }[]): number | null {
  for (const { place, heading } of cells) {
    const above = sheet.rows.filter(row => row.index < place.row && row.cells.some(cell => cell.column === place.column && cell.shown === heading))
    if (above.length > 0) {
      return above.at(-1)!.index
    }
  }
  return null
}

/** Lays a sheet of the preview out as Excel would: its widths, merged cells, long texts and frozen panes, with blank cells to the edge. */
export function layoutOf(sheet: WorkbookPreviewSheet, styles: readonly WorkbookPreviewStyle[], { room = 0, headingRow = null }: { room?: number; headingRow?: number | null } = {}): GridLayout {
  const labelColumn = labelColumnOf(sheet)
  const maxLabel = room > 0 && room < NARROW_ROOM ? NARROW_LABEL : MAX_COLUMN
  const figures = figureWidths(sheet)
  const sized = sheet.columns.map(({ index, width, hidden = false }) => {
    const limit = index === labelColumn ? maxLabel : MAX_COLUMN
    return { index, hidden, size: Math.round(Math.min(limit, Math.max(MIN_COLUMN, width * PIXELS_PER_CHARACTER + 5, figures.get(index) ?? 0))) }
  })
  const frozen = sized.slice(0, sheet.frozenColumns ?? 0)
  const fits = frozen.length > 0 && (room === 0 || frozen.reduce((total, { size }) => total + size, 0) <= room * MAX_STUCK)
  const isStuck = (index: number) => (fits ? frozen.some(column => column.index === index) : index === labelColumn)
  let stuck = NUMBER_WIDTH
  const lines: GridColumn[] = sized.map(({ index, size, hidden }) => {
    const line: GridColumn = { kind: 'line', index, letters: columnLetters(index), size, hidden, stuckAt: isStuck(index) ? stuck : null }
    stuck += line.stuckAt === null ? 0 : size
    return line
  })
  const columns = withGaps(lines, sheet.columnGaps ?? [], COLUMN_GAP)
  let width = columns.reduce((total, column) => total + column.size, 0)
  let next = Math.max(0, ...columns.map(column => ('index' in column ? column.index : column.last)))
  const free = room - NUMBER_WIDTH - width
  const blanks = Math.floor(free / BLANK_COLUMN)
  for (let blank = 0; blank < blanks; blank++) {
    next += 1
    const size = blank === blanks - 1 ? free - BLANK_COLUMN * (blanks - 1) : BLANK_COLUMN
    columns.push({ kind: 'line', index: next, letters: columnLetters(next), size, hidden: false, stuckAt: null })
    width += size
  }

  const placed = columns.filter((column): column is GridColumn => column.kind === 'line')
  const covered = new Set<string>()
  const spans = new Map<string, Pick<GridCell, 'columnSpan' | 'rowSpan' | 'lastColumn'>>()
  const rowIndexes = sheet.rows.map(row => row.index)
  for (const merge of (sheet.merges ?? []).map(spanOf)) {
    if (!merge) {
      continue
    }
    const across = columns.filter(column => (column.kind === 'line' ? column.index >= merge.from.column && column.index <= merge.to.column : column.first > merge.from.column && column.last < merge.to.column))
    const inside = rowIndexes.filter(index => index >= merge.from.row && index <= merge.to.row)
    // A row that is left out would sit across the cell, so the cell ends above it.
    const down = inside.filter((index, at) => index === inside[0]! + at)
    const [first] = across
    if (first?.kind !== 'line' || down.length === 0) {
      continue
    }
    down.forEach(row => across.forEach(column => covered.add(`${row}:${startOf(column)}`)))
    covered.delete(`${down[0]}:${first.index}`)
    spans.set(`${down[0]}:${first.index}`, { columnSpan: across.length, rowSpan: down.length, lastColumn: merge.to.column })
  }

  const rows: GridRow[] = sheet.rows.map(row => {
    const cells = new Map(row.cells.map(cell => [cell.column, cell]))
    const isEmpty = (column: number) => !cells.get(column)?.shown && !cells.get(column)?.formula && !cells.get(column)?.mark && !covered.has(`${row.index}:${column}`)
    let size = row.cells.some(oldValueOf) ? CHANGED_ROW_HEIGHT : ROW_HEIGHT
    const shown = columns
      .filter(column => !covered.has(`${row.index}:${startOf(column)}`))
      .map((column): GridCell | GridSkip => {
        if (column.kind === 'gap') {
          return { skip: column.first }
        }
        const data = cells.get(column.index) ?? null
        const look = data?.style == null ? PLAIN : (styles[data.style] ?? PLAIN)
        const span = spans.get(`${row.index}:${column.index}`) ?? { columnSpan: 1, rowSpan: 1, lastColumn: column.index }
        const at = columns.indexOf(column)
        const own = columns.slice(at, at + span.columnSpan).reduce((total, part) => total + part.size, 0)
        const isText = !!data?.shown && !data.isNumber
        const runsOn = (look.align ?? 'left') === 'left' || (look.align === 'center' && textWidth(data?.shown) > own)
        if (isText && look.wrap) {
          const textLines = Math.min(MAX_TEXT_LINES, Math.ceil((data.shown!.length * PIXELS_PER_CHARACTER) / own))
          size = Math.max(size, span.rowSpan === 1 ? textLines * LINE_HEIGHT + 8 : size)
        }
        let reach: number | null = null
        if (isText && !look.wrap && span.columnSpan === 1 && runsOn) {
          reach = own
          // A text that sticks to the side runs on only where the scrolled part of its row is empty.
          const held = column.stuckAt !== null && placed.some(({ index }) => index > column.index && !isEmpty(index))
          for (let after = at + 1; !held && after < columns.length; after++) {
            const following = columns[after]!
            if (following.kind === 'gap' ? !following.quiet : !isEmpty(following.index)) {
              break
            }
            reach += following.size
          }
        }
        return { row: row.index, column: column.index, address: addressOf({ row: row.index, column: column.index }), data, look, ...span, reach }
      })
    return { kind: 'line', index: row.index, size, hidden: row.hidden ?? false, stuckAt: null, cells: shown }
  })
  const stuckRows = rows.filter((row, at) => at < (sheet.frozenRows ?? 0) || row.index === headingRow)
  if (stuckRows.reduce((total, row) => total + row.size, 0) <= MAX_STUCK_HEIGHT) {
    let top = HEADER_HEIGHT
    for (const row of stuckRows) {
      row.stuckAt = top
      top += row.size
    }
  }
  const allRows = withGaps(rows, sheet.rowGaps ?? [], ROW_HEIGHT)
  let last = Math.max(0, ...allRows.map(row => ('index' in row ? row.index : row.last)))
  while (allRows.length < BLANK_ROWS) {
    last += 1
    const index = last
    allRows.push({
      kind: 'line',
      index,
      size: ROW_HEIGHT,
      hidden: false,
      stuckAt: null,
      cells: columns.map(column =>
        column.kind === 'gap'
          ? { skip: column.first }
          : { row: index, column: column.index, address: addressOf({ row: index, column: column.index }), data: null, look: PLAIN, columnSpan: 1, rowSpan: 1, lastColumn: column.index, reach: null },
      ),
    })
  }
  return { columns, rows: allRows, labelColumn, width: width + NUMBER_WIDTH }
}

/** The cells Inia changed, sheet by sheet from the top left. */
export const editsOf = (preview: WorkbookPreview): { sheet: string; place: GridPlace }[] =>
  preview.sheets.flatMap(sheet =>
    sheet.rows.flatMap(row => row.cells.filter(cell => cell.mark === 'edited').map(cell => ({ sheet: sheet.name, place: { row: row.index, column: cell.column } }))),
  )

export const placeKey = ({ row, column }: GridPlace) => `${row}:${column}`

/** Where a sheet opens: the first cell Inia changed, else the first result that moved, else its first cell. */
export function firstPlaceOf(sheet: WorkbookPreviewSheet): GridPlace {
  for (const mark of ['edited', 'moved']) {
    for (const row of sheet.rows) {
      const cell = row.cells.find(candidate => candidate.mark === mark)
      if (cell) {
        return { row: row.index, column: cell.column }
      }
    }
  }
  return { row: sheet.rows[0]?.index ?? 1, column: sheet.columns[0]?.index ?? 1 }
}

const channel = (value: number) => (value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4)

/** The text colour that reads on a fill of the workbook, by the fill's relative luminance. */
export function inkOn(fill: string): 'white' | 'black' {
  const [red, green, blue] = [1, 3, 5].map(at => channel(parseInt(fill.slice(at, at + 2), 16) / 255))
  return 0.2126 * red! + 0.7152 * green! + 0.0722 * blue! < 0.18 ? 'white' : 'black'
}
