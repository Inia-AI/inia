import type { ReportProposalCell, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import { formulaChangeOf, splitCell, type FormulaChange } from '@/lib/workbookChanges'

/** What became of a cell. `hidden` is a value that moved by less than the cell shows. */
export type ChangeKind = 'unknown' | 'added' | 'cleared' | 'same' | 'hidden' | 'text' | 'error' | 'turnedNegative' | 'turnedPositive' | 'moved'

export interface StoryCell {
  cell: string
  sheet: string
  address: string
  column: string
  row: number
  label: string | null
  heading: string | null
  was: string | null
  now: string | null
  kind: ChangeKind
  formula: FormulaChange | null
  /** How Inia filled the cell: with a formula, or with a value typed in. */
  written: 'formula' | 'typed' | null
  /** The recalculation cannot calculate the cell, so it keeps the result it stores. */
  kept: boolean
  /** The value before is not known, because the recalculation kept the cell and did not list it. */
  wasUnknown: boolean
  /** The two numbers the files store, cut to the digits that show how they differ, for a cell that shows neither move. */
  stored: { was: string; now: string } | null
}

export interface StorySheet {
  sheet: string
  cells: StoryCell[]
}

export interface StoryColumn {
  column: string
  heading: string | null
}

/** A column that Inia filled from its heading down, beside the ones it follows. */
export interface NewColumn extends StoryColumn {
  sheet: string
  before: StoryColumn[]
  rows: { cell: StoryCell; before: (string | null)[] }[]
}

export interface WorkbookStory {
  edits: StoryCell[]
  allNew: boolean
  newColumn: NewColumn | null
  keyResults: StoryCell[]
  sheets: StorySheet[]
  listed: number
  unlisted: number
  /** The cells the recalculation could not calculate, as the draft names them. */
  kept: string[]
}

export const LONG_TEXT = 60
const NEW_COLUMN_CELLS = 2
const LEAST_DIGITS = 3
const ALL_DIGITS = 17
/** How far the cut may move the difference between two stored numbers. */
const CUT_ERROR = 0.1

const ERROR_VALUE = /^#[A-Z0-9/]+[!?]?$/
// The words a test shows when it is not met. Any other word may be good or bad, so it is left alone.
const NOT_MET = /^(?:(?:in )?breach(?:ed)?|fail(?:s|ed)?|not met|non-?compliant)$/i
const INTERNAL_KEY = /^[a-z][a-z0-9]*(?:_[a-z0-9]+)+$/
// The currency and the statement a model puts before a key: usd_is_gross_profit is the gross profit of the income statement, in dollars.
const KEY_PREFIX = /^(?:usd|eur|gbp|chf|jpy|aed|sar|egp|sek|nok|dkk|cad|aud|sgd|hkd|cny|inr)_(?:is|pl|bs|cf)_(?=[a-z])/
const ACRONYMS = new Set(['ebitda', 'ebit', 'ebt', 'dscr', 'icr', 'ltv', 'cfads', 'ffo', 'cfo', 'fcf', 'roe', 'roa', 'nav', 'aum', 'fx'])

const numberOf = (stored: string | null | undefined): number | null => {
  const text = stored?.trim()
  return text && Number.isFinite(Number(text)) ? Number(text) : null
}

const isError = (value: string | null) => value !== null && ERROR_VALUE.test(value)
const isNotMet = (value: string | null) => value !== null && NOT_MET.test(value.trim())

export const columnNumber = (letters: string): number => [...letters].reduce((total, letter) => total * 26 + letter.charCodeAt(0) - 64, 0)

const placeOf = (cell: string) => {
  const { sheet, address } = splitCell(cell)
  const parts = /^([A-Z]+)(\d+)$/i.exec(address)
  return { sheet, address, column: parts?.[1]?.toUpperCase() ?? address, row: Number(parts?.[2] ?? 0) }
}

export function kindOf(cell: ReportProposalCell): ChangeKind {
  const was = cell.oldShown ?? cell.oldValue ?? null
  const now = cell.newShown ?? cell.newValue ?? null
  if (was === null || now === null) {
    return was === now ? 'unknown' : was === null ? 'added' : 'cleared'
  }
  if (isError(now) && !isError(was)) {
    return 'error'
  }
  const [before, after] = [numberOf(cell.oldValue), numberOf(cell.newValue)]
  if (before === null || after === null) {
    return was === now ? 'same' : 'text'
  }
  if (before === after) {
    return 'same'
  }
  if (cell.oldShown && cell.oldShown === cell.newShown) {
    return 'hidden'
  }
  if (before * after < 0) {
    return after < 0 ? 'turnedNegative' : 'turnedPositive'
  }
  return 'moved'
}

function storedPairOf(cell: ReportProposalCell): StoryCell['stored'] {
  const [was, now] = [numberOf(cell.oldValue), numberOf(cell.newValue)]
  if (was === null || now === null || was === now) {
    return null
  }
  const cut = (value: number, digits: number) => Number(value.toPrecision(digits))
  const isTrue = (digits: number) => Math.abs(cut(now, digits) - cut(was, digits) - (now - was)) <= CUT_ERROR * Math.abs(now - was)
  let digits = LEAST_DIGITS
  while (digits < ALL_DIGITS && !isTrue(digits)) {
    digits += 1
  }
  return { was: String(cut(was, digits)), now: String(cut(now, digits)) }
}

/** A row label as a reader sees it: an internal key loses the marks a model puts before it and reads as words. */
export const readableLabel = (label: string | null | undefined): string | null => {
  const text = label?.trim()
  if (!text) {
    return null
  }
  if (!INTERNAL_KEY.test(text)) {
    return text
  }
  const words = text.replace(KEY_PREFIX, '').split('_').map(word => (ACRONYMS.has(word) ? word.toUpperCase() : word)).join(' ')
  return words.charAt(0).toUpperCase() + words.slice(1)
}

export function storyCellOf(cell: ReportProposalCell, edited = false): StoryCell {
  const label = readableLabel(cell.row)
  const heading = cell.column?.trim() || null
  const now = cell.newShown ?? cell.newValue ?? null
  return {
    cell: cell.cell,
    ...placeOf(cell.cell),
    label,
    heading: heading === label ? null : heading,
    was: cell.oldShown ?? cell.oldValue ?? null,
    now,
    kind: kindOf(cell),
    formula: formulaChangeOf(cell),
    written: edited && now !== null ? (cell.newFormula ? 'formula' : 'typed') : null,
    kept: false,
    wasUnknown: false,
    stored: storedPairOf(cell),
  }
}

const byPlace = (a: StoryCell, b: StoryCell) => a.row - b.row || columnNumber(a.column) - columnNumber(b.column)

const grouped = (cells: readonly StoryCell[], key: (cell: StoryCell) => string) => {
  const groups = new Map<string, StoryCell[]>()
  for (const cell of cells) {
    groups.set(key(cell), [...(groups.get(key(cell)) ?? []), cell])
  }
  return [...groups].map(([name, inGroup]) => ({ name, cells: [...inGroup].sort(byPlace) }))
}

const columnsOf = (cells: readonly { column: string; heading: string | null }[]): StoryColumn[] => {
  const columns = new Map<string, string | null>()
  for (const { column, heading } of cells) {
    columns.set(column, columns.get(column) ?? heading)
  }
  return [...columns].map(([column, heading]) => ({ column, heading })).sort((a, b) => columnNumber(a.column) - columnNumber(b.column))
}

const isLong = (text: string | null) => (text?.length ?? 0) > LONG_TEXT

function newColumnOf(edits: readonly StoryCell[], workbook: ReportProposalWorkbook): NewColumn | null {
  const [first] = edits
  const beside = (workbook.beside ?? []).map(cell => ({ ...placeOf(cell.cell), shown: cell.shown, heading: cell.column?.trim() || null }))
  if (
    !first ||
    edits.length < NEW_COLUMN_CELLS ||
    beside.length === 0 ||
    edits.some(cell => cell.kind !== 'added' || cell.sheet !== first.sheet || cell.column !== first.column)
  ) {
    return null
  }
  const figures = edits.filter(cell => !isLong(cell.now))
  const inTable = beside.filter(cell => figures.some(figure => figure.row === cell.row))
  const heading = figures.find(cell => cell.heading)?.heading ?? null
  const before = columnsOf(inTable)
  const shownAt = new Map(inTable.map(cell => [`${cell.column}${cell.row}`, cell.shown]))
  const headingCell = figures.find(cell => cell.now === heading && before.some(column => column.heading !== null && shownAt.get(`${column.column}${cell.row}`) === column.heading))
  if (!headingCell) {
    return null
  }
  return {
    sheet: first.sheet,
    column: first.column,
    heading,
    before,
    rows: figures
      .filter(cell => cell !== headingCell)
      .sort(byPlace)
      .map(cell => ({ cell, before: before.map(column => shownAt.get(`${column.column}${cell.row}`) ?? null) })),
  }
}

export function storyOf(workbook: ReportProposalWorkbook): WorkbookStory {
  const edits = workbook.cells.map(cell => storyCellOf(cell, true))
  const keyResults = (workbook.keyResults ?? []).map(cell => storyCellOf(cell))
  const inList = new Set(workbook.movedResults.map(cell => cell.cell))
  const moved = [...workbook.movedResults.map(cell => storyCellOf(cell)), ...keyResults.filter(cell => !inList.has(cell.cell))]
  const keptOnly: StoryCell[] = []
  for (const kept of workbook.keptCells) {
    const listed = [...edits, ...moved, ...keyResults].filter(cell => cell.cell === kept.cell)
    listed.forEach(cell => {
      cell.kept = true
      if (cell.now !== kept.value) {
        cell.now = kept.value
        cell.kind = cell.was === kept.value ? 'same' : 'moved'
        cell.stored = null
      }
    })
    if (listed.length === 0) {
      keptOnly.push({ ...storyCellOf({ cell: kept.cell, newValue: kept.value }), kind: 'unknown', kept: true, wasUnknown: true })
    }
  }
  return {
    edits,
    allNew: edits.length > 0 && edits.every(cell => cell.kind === 'added'),
    newColumn: newColumnOf(edits, workbook),
    keyResults,
    sheets: grouped([...moved, ...keptOnly], cell => cell.sheet).map(({ name, cells }) => ({ sheet: name, cells })),
    listed: moved.length,
    unlisted: Math.max(0, workbook.movedResultCount - moved.length),
    kept: workbook.keptCells.map(cell => cell.cell),
  }
}

/** How Inia filled cells that were empty: all with formulas, all typed in, or some of each. Null when it filled no column or set of cells. */
export function filledWith(story: WorkbookStory): 'formulas' | 'typed' | 'some' | null {
  if (!story.allNew && !story.newColumn) {
    return null
  }
  const typed = story.edits.filter(cell => cell.written === 'typed' && cell.now !== story.newColumn?.heading && !isLong(cell.now)).length
  const formulas = story.edits.filter(cell => cell.written === 'formula').length
  if (typed === 0) {
    return formulas > 0 ? 'formulas' : null
  }
  return formulas === 0 ? 'typed' : 'some'
}

const BRIEF_EDITS = 3
const BRIEF_RESULTS = 3
const BRIEF_COLUMN_ROWS = 8
const BRIEF_COLUMNS_BEFORE = 2

/** The edits and results that matter most, and what is left out. */
export interface StoryBrief {
  edits: StoryCell[]
  moreEdits: number
  /** Of the edits left out, those that put a value in place of a formula. */
  moreReplaced: number
  column: NewColumn | null
  results: StoryCell[]
  /** The results that changed their text or show an error, those in `results` included. */
  striking: StoryCell[]
}

const isStriking = (cell: StoryCell) => cell.kind === 'error' || cell.kind === 'text'
/** True where a result turned into an error, or into a word that says its test is not met. */
export const turnsAdverse = (cell: StoryCell) => cell.kind === 'error' || (cell.kind === 'text' && isNotMet(cell.now) && !isNotMet(cell.was))
const changedSign = (cell: StoryCell) => cell.kind === 'turnedNegative' || cell.kind === 'turnedPositive'
/** False where the value before and the value now read the same, or neither is known. */
export const showsMove = (cell: StoryCell) => cell.kind !== 'hidden' && cell.kind !== 'same' && cell.kind !== 'unknown'
/** True where a cell shows only a symbol before and now, such as an arrow, a tick or a dot. A figure that turns into a dash still reads as a result. */
export const showsSymbol = ({ was, now }: Pick<StoryCell, 'was' | 'now'>) => {
  const shown = [was, now].filter(value => value?.trim())
  return shown.length > 0 && shown.every(value => !/[\p{L}\p{N}]/u.test(value!))
}

// One cell stands for its row: an error, a test no longer met, another text or another sign first, else the first period that shows a move.
const standsFor = (cells: readonly StoryCell[]): StoryCell =>
  cells.find(cell => cell.kind === 'error') ?? cells.find(turnsAdverse) ?? cells.find(isStriking) ?? cells.find(changedSign) ?? cells.find(showsMove) ?? cells[0]!

const rankOf = (cell: StoryCell, key: boolean): number => {
  if (isStriking(cell)) {
    return cell.kind === 'error' ? 0 : key ? 1 : 2
  }
  if (!showsMove(cell)) {
    return 7
  }
  if (key) {
    return changedSign(cell) ? 3 : 4
  }
  return changedSign(cell) ? 5 : 6
}

const rowKey = (cell: StoryCell) => `${cell.sheet}!${cell.row}`

/** One cell of each row whose result moved, the ones to read first at the start. A cell that shows only a symbol gives way to the figures of its row. */
export function rankedResultsOf(story: WorkbookStory, isSymbol: (cell: StoryCell) => boolean = showsSymbol): StoryCell[] {
  const keys = new Set(story.keyResults.map(rowKey))
  const readable = (cells: readonly StoryCell[]) => grouped(cells.filter(cell => !isSymbol(cell)), rowKey)
  const keyRows = readable(story.keyResults)
  const keyed = new Set(keyRows.map(row => row.name))
  return [...keyRows, ...readable(story.sheets.flatMap(sheet => sheet.cells)).filter(row => !keyed.has(row.name))]
    .map(row => ({ cell: standsFor(row.cells), key: keys.has(row.name) }))
    .map(({ cell, key }) => ({ cell, rank: rankOf(cell, key) }))
    .sort((a, b) => a.rank - b.rank)
    .map(({ cell }) => cell)
}

export function briefOf(story: WorkbookStory): StoryBrief {
  const editRank = (cell: StoryCell) => (cell.formula?.replacedBy ? 0 : isLong(cell.now) || isLong(cell.was) ? 2 : 1)
  const edits = [...story.edits].sort((a, b) => editRank(a) - editRank(b))
  const results = rankedResultsOf(story)
  const column = story.newColumn
  const rows = column?.rows.slice(0, BRIEF_COLUMN_ROWS) ?? []
  return {
    edits: column ? [] : edits.slice(0, BRIEF_EDITS),
    moreEdits: column ? story.edits.length - rows.length - 1 : Math.max(0, edits.length - BRIEF_EDITS),
    moreReplaced: column ? 0 : edits.slice(BRIEF_EDITS).filter(cell => cell.formula?.replacedBy).length,
    column: column && {
      ...column,
      before: column.before.slice(-BRIEF_COLUMNS_BEFORE),
      rows: rows.map(({ cell, before }) => ({ cell, before: before.slice(-BRIEF_COLUMNS_BEFORE) })),
    },
    results: results.slice(0, BRIEF_RESULTS),
    striking: results.filter(isStriking),
  }
}
