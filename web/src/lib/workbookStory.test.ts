import { describe, expect, it } from 'vitest'
import type { ReportProposalCell, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import { briefOf, filledWith, kindOf, rankedResultsOf, readableLabel, showsMove, storyCellOf, storyOf, turnsAdverse } from './workbookStory'

const cell = (address: string, oldValue: string | null, newValue: string | null, overrides: Partial<ReportProposalCell> = {}): ReportProposalCell => ({
  cell: address,
  oldValue,
  newValue,
  ...overrides,
})
const shown = (oldValue: string, newValue: string, oldShown: string, newShown: string) => cell('Sheet!C4', oldValue, newValue, { oldShown, newShown })

const workbook = (overrides: Partial<ReportProposalWorkbook> = {}): ReportProposalWorkbook => ({
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [cell('Inputs!B7', '100', '120', { row: 'Revenue' })],
  movedResultCount: 0,
  movedResults: [],
  keptCells: [],
  ...overrides,
})

describe('kindOf', () => {
  it.each([
    ['a number that moved', shown('0.02', '0.1', '2%', '10%'), 'moved'],
    ['a change of sign', shown('214', '-61', '214', '(61)'), 'turnedNegative'],
    ['a change of sign the other way', shown('-61', '214', '(61)', '214'), 'turnedPositive'],
    ['a change from zero, which changes no sign', shown('0', '12', '0', '12'), 'moved'],
    ['a move the cell does not show', shown('1.231', '1.232', '1.23', '1.23'), 'hidden'],
    ['a number whose format is not known', cell('Sheet!C4', '0.02', '0.1'), 'moved'],
    ['a text', cell('Sheet!C4', 'Pass', 'Breach'), 'text'],
    ['a result that is now an error', shown('5', '#DIV/0!', '5', '#DIV/0!'), 'error'],
    ['an error that is now a number', shown('#DIV/0!', '5', '#DIV/0!', '5'), 'text'],
    ['a cell that was empty', cell('Sheet!C4', null, '5'), 'added'],
    ['a cell that is now empty', cell('Sheet!C4', '5', null), 'cleared'],
    ['a formula that gives the same value', cell('Sheet!C4', '5', '5'), 'same'],
    ['a cell with no values', cell('Sheet!C4', null, null), 'unknown'],
  ])('reads %s', (_name, change, kind) => {
    expect(kindOf(change)).toBe(kind)
  })
})

describe('readableLabel', () => {
  it.each([
    ['usd_is_gross_profit', 'Gross profit'],
    ['eur_bs_total_assets', 'Total assets'],
    ['usd_is_ebitda', 'EBITDA'],
    ['net_debt', 'Net debt'],
    ['is_net_profit', 'Is net profit'],
    ['usd_revenue', 'Usd revenue'],
    ['Net_Debt', 'Net_Debt'],
    ['Revenue', 'Revenue'],
    ['هامش الربح', 'هامش الربح'],
  ])('reads %s as %s: only a known currency and statement before a key is left out', (label, readable) => {
    expect(readableLabel(label)).toBe(readable)
  })

  it('gives no label for an empty one', () => {
    expect([readableLabel('  '), readableLabel(undefined)]).toEqual([null, null])
  })
})

describe('storyOf', () => {
  const NEW_COLUMN = [
    cell('Ratios!G4', null, 'FY2027E', { row: 'Year', column: 'FY2027E' }),
    cell('Ratios!G6', null, '49646', { newShown: '49,646', row: 'Revenue', column: 'FY2027E', newFormula: 'F6*1.03' }),
    cell('Ratios!G9', null, '1290', { newShown: '1,290', row: 'usd_is_depreciation', column: 'FY2027E' }),
    cell('Ratios!G16', null, 'The new column carries on the margins of the last year, with the growth that the plan gives.', { row: 'Basis', column: 'FY2027E' }),
  ]
  const BESIDE = [
    { cell: 'Ratios!E6', shown: '46,900', column: 'FY2025' },
    { cell: 'Ratios!F6', shown: '48,200', column: 'FY2026' },
    { cell: 'Ratios!F9', shown: '1,250', column: 'FY2026' },
    { cell: 'Ratios!F4', shown: 'FY2026', column: 'FY2026' },
    { cell: 'Ratios!E4', shown: 'FY2025', column: 'FY2025' },
  ]

  it('shows a filled column beside the columns before it, its heading as a heading and its long text left out', () => {
    const { newColumn, allNew } = storyOf(workbook({ cells: NEW_COLUMN, beside: BESIDE }))

    expect(allNew).toBe(true)
    expect(newColumn).toMatchObject({ sheet: 'Ratios', column: 'G', heading: 'FY2027E' })
    expect(newColumn!.before.map(column => column.heading)).toEqual(['FY2025', 'FY2026'])
    expect(newColumn!.rows.map(({ cell: filled, before }) => [filled.label, before, filled.now, filled.written])).toEqual([
      ['Revenue', ['46,900', '48,200'], '49,646', 'formula'],
      ['Depreciation', [null, '1,250'], '1,290', 'typed'],
    ])
  })

  it('names a new column by its cell in the row of the headings, with an empty column before it and typed cells above', () => {
    const { newColumn } = storyOf(
      workbook({
        cells: [
          cell('Spread!O4', null, 'Growth (typed)'),
          cell('Spread!O5', null, '0.03', { newShown: '3.0%' }),
          cell('Spread!O6', null, 'Projection', { row: 'Basis' }),
          cell('Spread!O7', null, 'FY Mar-27', { row: 'USD 000' }),
          cell('Spread!O8', null, '124', { newShown: '124', row: 'Sales', column: 'FY Mar-27', newFormula: 'G8*(1+O5)' }),
        ],
        beside: [
          { cell: 'Spread!G7', shown: 'FY Mar-26' },
          { cell: 'Spread!F7', shown: 'FY Mar-25' },
          { cell: 'Spread!G8', shown: '120', column: 'FY Mar-26' },
          { cell: 'Spread!F8', shown: '110', column: 'FY Mar-25' },
        ],
      }),
    )

    expect(newColumn).toMatchObject({ sheet: 'Spread', column: 'O', heading: 'FY Mar-27' })
    expect(newColumn!.before.map(column => column.heading)).toEqual(['FY Mar-25', 'FY Mar-26'])
    expect(newColumn!.rows.map(({ cell: filled, before }) => [filled.now, before])).toEqual([
      ['Growth (typed)', [null, null]],
      ['3.0%', [null, null]],
      ['Projection', [null, null]],
      ['124', ['110', '120']],
    ])
  })

  it('shows no new column where a cell held a value before, the cells are in two columns, or the platform sent nothing beside them', () => {
    expect(storyOf(workbook({ cells: [...NEW_COLUMN, cell('Ratios!G20', '1', '2')], beside: BESIDE })).newColumn).toBeNull()
    expect(storyOf(workbook({ cells: [...NEW_COLUMN, cell('Ratios!H6', null, '2')], beside: BESIDE })).newColumn).toBeNull()
    expect(storyOf(workbook({ cells: NEW_COLUMN })).newColumn).toBeNull()
  })

  it('shows no new column where the column had its heading before, and Inia only filled empty cells in it', () => {
    const story = storyOf(workbook({ cells: NEW_COLUMN.slice(1), beside: BESIDE }))

    expect([story.newColumn, story.allNew, story.edits.length]).toEqual([null, true, 3])
  })

  it('counts a moved result the list leaves out, and lists a key result that is not in the list', () => {
    const story = storyOf(
      workbook({
        movedResultCount: 12,
        movedResults: [cell('Results!C4', '1', '2'), cell('Results!D4', '1', '2')],
        keyResults: [cell('Cover!C12', '1.1', '1.3', { row: 'DSCR' })],
      }),
    )

    expect([story.listed, story.unlisted]).toEqual([3, 9])
    expect(story.sheets.map(({ sheet, cells }) => [sheet, cells.length])).toEqual([['Results', 2], ['Cover', 1]])
    expect(story.keyResults.map(({ label }) => label)).toEqual(['DSCR'])
  })

  it('shows the number a kept cell stores, and lists one the recalculation did not name', () => {
    const story = storyOf(
      workbook({
        movedResultCount: 1,
        movedResults: [cell('Summary!$C$4', '0.18', '0.2', { oldShown: '18.0%', newShown: '20.0%' })],
        keptCells: [
          { cell: 'Summary!$C$4', value: '19.5%', calculated: '#NAME?' },
          { cell: "'Ratio sheet'!E2", value: '1.5', calculated: '#NAME?' },
        ],
      }),
    )

    expect(story.sheets.flatMap(({ cells }) => cells).map(found => [found.address, found.was, found.now, found.kind, found.kept, found.wasUnknown])).toEqual([
      ['C4', '18.0%', '19.5%', 'moved', true, false],
      ['E2', null, '1.5', 'unknown', true, true],
    ])
    expect(story.kept).toEqual(['Summary!$C$4', "'Ratio sheet'!E2"])
  })

  it('does not call a kept cell moved when it stores the value it showed before', () => {
    const story = storyOf(
      workbook({
        movedResultCount: 1,
        movedResults: [cell('Summary!C4', '0.18', '0.2', { oldShown: '18.0%', newShown: '20.0%' })],
        keptCells: [{ cell: 'Summary!C4', value: '18.0%', calculated: '#NAME?' }],
      }),
    )

    expect(story.sheets[0]!.cells[0]).toMatchObject({ was: '18.0%', now: '18.0%', kind: 'same', kept: true })
  })

  it('reads a draft stored before the headings and key results were sent', () => {
    const story = storyOf(workbook({ movedResultCount: 1, movedResults: [cell('Summary!C4', '0.18', '0.2')] }))

    expect(story).toMatchObject({ newColumn: null, keyResults: [], listed: 1, unlisted: 0 })
    expect(story.sheets[0]!.cells[0]).toMatchObject({ label: null, heading: null, was: '0.18', now: '0.2' })
  })
})

describe('the stored values of a cell that reads the same', () => {
  const storedOf = (was: string | null, now: string | null) => storyCellOf(cell('Inputs!B3', was, now, { oldShown: '18.4%', newShown: '18.4%' })).stored

  it.each([
    ['0.18410293', '0.18441187', { was: '0.1841', now: '0.1844' }],
    ['100.4', '100.3', { was: '100.4', now: '100.3' }],
    ['1234567.25', '1234567.5', { was: '1234567.25', now: '1234567.5' }],
  ])('cuts %s and %s to the digits that show how they differ', (was, now, stored) => {
    expect(storedOf(was, now)).toEqual(stored)
  })

  it('holds none for equal numbers and for a text', () => {
    expect([storedOf('5', '5.0'), storedOf('Pass', 'Breach'), storedOf(null, '5')]).toEqual([null, null, null])
  })
})

describe('filledWith', () => {
  const filled = (...formulas: (string | null)[]) =>
    filledWith(storyOf(workbook({ cells: formulas.map((newFormula, index) => cell(`Inputs!B${index + 2}`, null, '5', { newFormula })) })))

  it('says whether cells that were empty hold formulas, typed-in values or some of each, and nothing where a cell held a value', () => {
    expect([filled('A1', 'A2'), filled(null, null), filled('A1', null)]).toEqual(['formulas', 'typed', 'some'])
    expect(filledWith(storyOf(workbook()))).toBeNull()
  })

  it('counts neither the heading of a new column nor its long text as typed in', () => {
    const cells = [
      cell('Ratios!G4', null, 'FY2027', { column: 'FY2027' }),
      cell('Ratios!G6', null, '49,646', { column: 'FY2027', newFormula: 'F6*1.03' }),
      cell('Ratios!G16', null, 'The new column carries on the margins of the last year, with the growth that the plan gives.', { column: 'FY2027' }),
    ]
    const beside = [{ cell: 'Ratios!F4', shown: 'FY2026', column: 'FY2026' }, { cell: 'Ratios!F6', shown: '48,200', column: 'FY2026' }]

    expect(filledWith(storyOf(workbook({ cells, beside })))).toBe('formulas')
  })
})

describe('briefOf', () => {
  const edit = (row: number, overrides: Partial<ReportProposalCell> = {}) => cell(`Inputs!B${row}`, '1', '2', { oldShown: '1', newShown: '2', row: `Line ${row}`, ...overrides })
  const result = (address: string, was: string, now: string, row: string) => cell(address, was, now, { oldShown: was, newShown: now, row })
  const briefNames = (overrides: Partial<ReportProposalWorkbook>) => briefOf(storyOf(workbook(overrides))).results.map(found => found.label)

  it('puts every formula replaced by a value before the other edits, a long text last, and counts the rest', () => {
    const replaced = { oldFormula: 'SUM(B1:B4)', newFormula: null }
    const brief = briefOf(storyOf(workbook({ cells: [edit(1, { newShown: 'A security package over the plant, its land and its fixed equipment', newValue: 'x' }), edit(2), edit(3), edit(4, replaced), edit(5)] })))

    expect(brief.edits.map(found => found.row)).toEqual([4, 2, 3])
    expect([brief.moreEdits, brief.moreReplaced]).toEqual([2, 0])
  })

  it('says how many replaced formulas it leaves out', () => {
    const brief = briefOf(storyOf(workbook({ cells: [1, 2, 3, 4, 5].map(row => edit(row, { oldFormula: 'A1', newFormula: null })) })))

    expect([brief.edits.length, brief.moreEdits, brief.moreReplaced]).toEqual([3, 2, 2])
  })

  it('shows one period of each key result, in the order of the platform, before any other result', () => {
    const cover = [result('Cover!C12', '1.1', '1.3', 'DSCR'), result('Cover!D12', '1.2', '1.4', 'DSCR'), result('Cover!C13', '4', '5', 'Interest cover')]
    const brief = briefOf(storyOf(workbook({ movedResultCount: 5, movedResults: [result('P&L!C4', '100', '110', 'Revenue'), result('P&L!C5', '60', '66', 'Costs'), ...cover], keyResults: cover })))

    expect(brief.results.map(found => [found.label, found.address])).toEqual([
      ['DSCR', 'C12'],
      ['Interest cover', 'C13'],
      ['Revenue', 'C4'],
    ])
  })

  it('puts an error first, then a key result whose text changed, then any other changed text, before the sizes', () => {
    const keyResults = [result('Cover!C12', '1.1', '1.3', 'DSCR'), result('Cover!C20', 'Pass', 'Breach', 'Covenant test')]
    const movedResults = [result('P&L!C4', '100', '110', 'Revenue'), result('P&L!C9', 'Yes', 'No', 'Dividend allowed'), result('P&L!C11', '5', '#DIV/0!', 'Yield')]

    expect(briefNames({ movedResultCount: 5, movedResults, keyResults })).toEqual(['Yield', 'Covenant test', 'Dividend allowed'])
  })

  it('shows the period of a row that crosses a limit or changes sign, not the first one', () => {
    const covenant = [result('Cover!C20', '1.4', '1.3', 'Covenant test'), result('Cover!D20', 'Pass', 'Breach', 'Covenant test')]
    const cover = [result('Cover!C12', '1.1', '1.3', 'Net cash flow'), result('Cover!D12', '5', '-5', 'Net cash flow')]
    const brief = briefOf(storyOf(workbook({ movedResultCount: 4, movedResults: [], keyResults: [...cover, ...covenant] })))

    expect(brief.results.map(found => found.address)).toEqual(['D20', 'D12'])
  })

  it('shows the period of a row that now fails its test, not one that now passes it', () => {
    const covenant = [result('Cover!C20', 'Breach', 'Pass', 'Covenant test'), result('Cover!D20', 'Pass', 'Breach', 'Covenant test')]

    expect(briefOf(storyOf(workbook({ movedResultCount: 2, movedResults: covenant }))).results.map(found => found.address)).toEqual(['D20'])
  })

  it.each([
    ['Pass', 'Breach', true],
    ['OK', ' in breach ', true],
    ['1.12', 'FAIL', true],
    ['Compliant', 'Non-compliant', true],
    ['5', '#DIV/0!', true],
    ['Breach', 'Pass', false],
    ['Breach', 'Fail', false],
    ['BB', 'B', false],
    ['Yes', 'No', false],
    ['Pass', 'Failover plan', false],
    ['0.2', '-0.1', false],
  ])('knows a result that turns from %s to %s as one for caution: %s', (was, now, expected) => {
    expect(turnsAdverse(storyCellOf(result('Cover!C20', was, now, 'Covenant test')))).toBe(expected)
  })

  it('names every changed text and error, those it has no room for too', () => {
    const movedResults = [1, 2, 3, 4, 5].map(row => result(`Tests!C${row}`, 'Pass', 'Breach', `Test ${row}`))
    const brief = briefOf(storyOf(workbook({ movedResultCount: 5, movedResults })))

    expect([brief.results.length, brief.striking.length]).toEqual([3, 5])
  })

  it('leaves out a cell that shows only a symbol, for the figure of its row or else the next result', () => {
    const margin = [cell('P&L!C9', '0.184', '0.191', { oldShown: '18.4%', newShown: '19.1%', row: 'Operating margin' }), result('P&L!D9', '▼', '▲', 'Operating margin')]
    const movedResults = [...margin, result('P&L!D4', '●', '○', 'Status'), result('P&L!C5', '60', '66', 'Costs')]
    const plain = storyOf(workbook({ movedResultCount: 4, movedResults }))
    const older = storyOf(workbook({ movedResultCount: 4, movedResults, keyResults: [margin[1]!, movedResults[2]!] }))

    expect(rankedResultsOf(plain).map(found => found.cell)).toEqual(['P&L!C5', 'P&L!C9'])
    expect(rankedResultsOf(older).map(found => found.cell)).toEqual(['P&L!C9', 'P&L!C5'])
    expect([briefOf(plain).striking, briefOf(older).striking]).toEqual([[], []])
  })

  it.each([
    ['1.3x', '-', true],
    ['-', '1.3x', true],
    ['▲', 'Breach', true],
    ['①', '②', true],
    ['▼', '▲', false],
    ['✓', '✗', false],
    ['', '●', false],
  ])('reads %s to %s as a result: %s', (was, now, expected) => {
    expect(rankedResultsOf(storyOf(workbook({ movedResultCount: 1, movedResults: [result('P&L!C9', was, now, 'Line')] })))).toHaveLength(expected ? 1 : 0)
  })

  it('leaves a result that shows no move for last', () => {
    const movedResults = [cell('P&L!C4', '1.231', '1.232', { oldShown: '1.23', newShown: '1.23', row: 'Reserve' }), result('P&L!C5', '60', '66', 'Costs')]

    expect(briefNames({ movedResultCount: 2, movedResults })).toEqual(['Costs', 'Reserve'])
  })

  it('tells a result that shows a move from one that reads the same', () => {
    const hidden = cell('P&L!C4', '1.231', '1.232', { oldShown: '1.23', newShown: '1.23', row: 'Reserve' })
    const ranked = rankedResultsOf(storyOf(workbook({ movedResultCount: 2, movedResults: [hidden, result('P&L!C5', '60', '66', 'Costs')] })))

    expect(ranked.map(found => [found.label, showsMove(found)])).toEqual([['Costs', true], ['Reserve', false]])
  })

  it('shows the first 8 rows of a new column beside the last two columns before it, and counts the rest', () => {
    const figures = Array.from({ length: 10 }, (_, index) => cell(`Ratios!G${index + 5}`, null, '1', { row: `Line ${index}`, column: 'FY2027' }))
    const cells = [cell('Ratios!G4', null, 'FY2027', { column: 'FY2027' }), ...figures]
    const beside = [
      { cell: 'Ratios!F4', shown: 'Year F', column: 'Year F' },
      ...figures.flatMap(({ cell: address }) => ['D', 'E', 'F'].map(column => ({ cell: address.replace('G', column), shown: column, column: `Year ${column}` }))),
    ]
    const { column, edits, moreEdits } = briefOf(storyOf(workbook({ cells, beside })))

    expect(column!.before.map(before => before.heading)).toEqual(['Year E', 'Year F'])
    expect(column!.rows).toHaveLength(8)
    expect(column!.rows[0]!.before).toEqual(['E', 'F'])
    expect([edits.length, moreEdits]).toEqual([0, 2])
  })
})
