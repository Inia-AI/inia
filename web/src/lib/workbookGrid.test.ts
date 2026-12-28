import { describe, expect, it } from 'vitest'
import type { WorkbookPreviewSheet } from '@/api/workflowReports/schema'
import { previewSheet, previewWith } from '@/test/helpers/workbookPreview'
import { BODY_TEXT_RATIO, contrastRatio, toHex } from '@/test/helpers/themeColors'
import { addressOf, columnLetters, editsOf, firstPlaceOf, headingRowOf, inkOn, layoutOf, NUMBER_WIDTH, oldValueOf, placeIn, type GridCell, type GridColumn, type GridRow } from './workbookGrid'

const { styles } = previewWith()
const layout = (sheet: WorkbookPreviewSheet, options = {}) => layoutOf(sheet, styles, options)
const columnsOf = (sheet: WorkbookPreviewSheet, options = {}) => layout(sheet, options).columns.filter((column): column is GridColumn => column.kind === 'line')
const rowOf = (sheet: WorkbookPreviewSheet, index: number, options = {}) => layout(sheet, options).rows.find((row): row is GridRow => row.kind === 'line' && row.index === index)!
const cellOf = (sheet: WorkbookPreviewSheet, row: number, column: number) => rowOf(sheet, row).cells.find((cell): cell is GridCell => 'data' in cell && cell.column === column)

const MODEL = { A1: 'Assumption', B1: 'Year 1', A2: 'Revenue', B2: '49,164', A3: 'Revenue growth', B3: { shown: '10%', wasShown: '2%', mark: 'edited' as const } }

describe('the places of a preview', () => {
  it.each([[1, 'A'], [26, 'Z'], [27, 'AA'], [702, 'ZZ'], [703, 'AAA']])('names column %i %s', (column, letters) => {
    expect(columnLetters(column)).toBe(letters)
    expect(addressOf({ row: 4, column })).toBe(`${letters}4`)
  })

  it('finds a cell as the draft names it, and none outside the rows and columns shown', () => {
    const preview = previewWith(previewSheet("Director's view", MODEL))

    expect(placeIn(preview, "'Director''s view'!$B$3")).toEqual({ sheet: "Director's view", place: { row: 3, column: 2 } })
    expect(placeIn(preview, "'Director''s view'!B9")).toBeNull()
    expect(placeIn(preview, 'Other!B3')).toBeNull()
  })

  it('lists the changed cells in the order of the sheets, and opens a sheet on its first change, else on its first moved result', () => {
    const results = previewSheet('Results', { A1: 'DSCR', B4: { shown: '1.36x', wasShown: '1.13x', mark: 'moved' }, C2: { shown: '2', wasShown: '1', mark: 'moved' } })

    expect(editsOf(previewWith(previewSheet('Inputs', MODEL), results))).toEqual([{ sheet: 'Inputs', place: { row: 3, column: 2 } }])
    expect(firstPlaceOf(previewSheet('Inputs', MODEL))).toEqual({ row: 3, column: 2 })
    expect(firstPlaceOf(results)).toEqual({ row: 2, column: 3 })
    expect(firstPlaceOf(previewSheet('Notes', { A1: 'Basis' }))).toEqual({ row: 1, column: 1 })
  })

  it('finds the row of a heading above a cell, the nearest one, and none when the heading is not in the column', () => {
    const sheet = previewSheet('Cover', { B2: 'FY2027', B6: 'FY2027', C6: 'FY2028', B9: '1.36x' })

    expect(headingRowOf(sheet, [{ place: { row: 9, column: 3 }, heading: 'FY2027' }, { place: { row: 9, column: 2 }, heading: 'FY2027' }])).toBe(6)
    expect(headingRowOf(sheet, [{ place: { row: 9, column: 2 }, heading: 'FY2028' }])).toBeNull()
  })

  it('gives an old value only where the cell shows another one now', () => {
    expect(oldValueOf({ column: 1, shown: '10%', wasShown: '2%', mark: 'edited' })).toBe('2%')
    expect(oldValueOf({ column: 1, shown: '1.23', wasShown: '1.23', mark: 'moved' })).toBeNull()
    expect(oldValueOf({ column: 1, shown: '5', mark: 'edited' })).toBeNull()
  })
})

describe('layoutOf', () => {
  it('makes a column as wide as its figures, so none is cut', () => {
    const sheet = previewSheet('Results', { A1: 'Share', B1: '%', B2: { shown: '1,118,632', wasShown: '7%', mark: 'moved' } }, { columns: [{ index: 1, width: 30 }, { index: 2, width: 3 }] })

    expect(columnsOf(sheet)[1]!.size).toBeGreaterThanOrEqual(9 * 8)
  })

  it('fills the room with blank columns and rows, as an empty part of the sheet looks', () => {
    const { columns, rows, width } = layout(previewSheet('Inputs', MODEL), { room: 800 })

    expect(columns.length).toBeGreaterThan(5)
    expect(width).toBe(800)
    expect(rows.length).toBeGreaterThan(20)
  })

  it('keeps the frozen columns in view, and only the labels where the frozen ones would take half of the room', () => {
    const sheet = previewSheet('Inputs', MODEL, { frozenColumns: 2, columns: [{ index: 1, width: 25 }, { index: 2, width: 20 }] })
    const stuck = (room: number) => columnsOf(sheet, { room }).filter(column => column.stuckAt !== null).map(column => column.letters)

    expect(stuck(1000)).toEqual(['A', 'B'])
    expect(stuck(360)).toEqual(['A'])
    expect(columnsOf(previewSheet('Inputs', MODEL))[0]!.stuckAt).toBe(NUMBER_WIDTH)
  })

  it('narrows a wide label column on a phone', () => {
    const sheet = previewSheet('Inputs', MODEL, { columns: [{ index: 1, width: 40 }, { index: 2, width: 10 }] })

    expect(columnsOf(sheet, { room: 340 })[0]!.size).toBeLessThan(columnsOf(sheet, { room: 900 })[0]!.size)
  })

  it('keeps the frozen rows and the row of the headings in view, unless they would fill it', () => {
    const cells = Object.fromEntries(Array.from({ length: 12 }, (_, index) => [`A${index + 1}`, `Line ${index + 1}`]))
    const stuck = (overrides: Partial<WorkbookPreviewSheet>, headingRow: number | null) =>
      layout(previewSheet('Inputs', cells, overrides), { headingRow }).rows.flatMap(row => (row.kind === 'line' && row.stuckAt !== null ? [row.index] : []))

    expect(stuck({ frozenRows: 2 }, 5)).toEqual([1, 2, 5])
    expect(stuck({ frozenRows: 9 }, null)).toEqual([])
  })

  it('says where rows and columns are left out, and shows a hidden part with no change on it as a thin mark', () => {
    const sheet = previewSheet('Long', { A1: 'Top', A40: 'End' }, {
      rows: [{ index: 1, cells: [] }, { index: 40, cells: [] }],
      rowGaps: [{ first: 2, last: 39, edited: 0, moved: 7 }],
      columnGaps: [{ first: 2, last: 4, edited: 0, moved: 0, hidden: true }, { first: 5, last: 6, edited: 0, moved: 2, hidden: true }],
    })
    const { rows, columns } = layout(sheet)

    expect(rows.slice(0, 3).map(row => (row.kind === 'gap' ? [row.first, row.last, row.moved, row.quiet] : row.index))).toEqual([1, [2, 39, 7, false], 40])
    expect(columns.slice(0, 3).map(column => (column.kind === 'gap' ? [column.first, column.quiet] : column.letters))).toEqual(['A', [2, true], [5, false]])
  })

  it('spans a merged cell over the columns it covers, a hidden one between them too, and stops it above a row left out', () => {
    const sheet = previewSheet('Terms', { A1: 'Facility', A4: 'Notes' }, {
      columns: [{ index: 1, width: 10 }, { index: 3, width: 10 }],
      columnGaps: [{ first: 2, last: 2, edited: 0, moved: 0, hidden: true }],
      rows: [1, 2, 4, 5, 9].map(index => ({ index, cells: index === 1 ? [{ column: 1, shown: 'Facility' }] : [] })),
      rowGaps: [{ first: 6, last: 8, edited: 0, moved: 0 }],
      merges: ['A1:C2', 'A4:A9'],
    })

    expect(cellOf(sheet, 1, 1)).toMatchObject({ columnSpan: 3, rowSpan: 2, lastColumn: 3 })
    expect(rowOf(sheet, 1).cells).toHaveLength(1)
    expect(rowOf(sheet, 2).cells).toHaveLength(0)
    expect(cellOf(sheet, 4, 1)!.rowSpan).toBe(2)
    expect(cellOf(sheet, 9, 1)!.rowSpan).toBe(1)
  })

  it('lets a long text run over the empty cells after it, and never over one that holds something', () => {
    const sheet = previewSheet('Notes', {
      A1: 'Basis',
      B1: 'A note that is longer than its column',
      D1: 'Next',
      A2: 'Source',
      B2: 'A second long note over the row',
      D2: { shown: '', wasShown: '5', mark: 'edited' },
      B3: { shown: 'Centred over the band', style: 1 },
      B4: { shown: 'Wrapped text', style: 2 },
      B5: '12',
      A6: 'A label that is longer than its column',
      D6: '7',
    })
    const size = columnsOf(sheet)[1]!.size
    const reach = (row: number, column = 2) => cellOf(sheet, row, column)!.reach

    expect([reach(1), reach(2), reach(3)]).toEqual([size * 2, size * 2, size * 3])
    expect([reach(4), reach(5)]).toEqual([null, null])
    // The label column sticks to the side, so its text would lie over the figures that scroll under it.
    expect(reach(6, 1)).toBe(columnsOf(sheet)[0]!.size)
  })

  it('gives a row room for an old value above the new one only where both show', () => {
    const sheet = previewSheet('Results', { A1: { shown: '5', wasShown: '4', mark: 'moved' }, A2: { shown: '5', wasShown: '5', mark: 'moved' }, A3: { shown: '5', mark: 'edited' } })

    expect(rowOf(sheet, 1).size).toBeGreaterThan(rowOf(sheet, 2).size)
    expect(rowOf(sheet, 3).size).toBe(rowOf(sheet, 2).size)
  })
})

describe('inkOn', () => {
  it.each([['#1F3864', 'white'], ['#FFF2CC', 'black'], ['#808080', 'black'], ['#000000', 'white']])('writes on %s in %s', (fill, ink) => {
    expect(inkOn(fill)).toBe(ink)
  })

  it('clears WCAG AA for body text on any fill a workbook can hold', () => {
    const steps = Array.from({ length: 18 }, (_, index) => index / 17)
    const fills = steps.flatMap(r => steps.flatMap(g => steps.map(b => ({ r, g, b, a: 1 }))))
    const short = fills.filter(fill => {
      const level = inkOn(toHex(fill)) === 'white' ? 1 : 0
      return contrastRatio({ r: level, g: level, b: level, a: 1 }, fill) < BODY_TEXT_RATIO
    })

    expect(short).toEqual([])
  })
})
