import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportProposalCell, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import type { WorkbookPreview } from '@/api/workflowReports/schema'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import { readText } from '@/test/helpers/readText'
import { previewSheet, previewWith, quietSheet } from '@/test/helpers/workbookPreview'
import WorkbookChangesDialog from './WorkbookChangesDialog.vue'

const cell = (address: string, was: string | null, now: string | null, overrides: Partial<ReportProposalCell> = {}): ReportProposalCell => ({
  cell: address,
  oldValue: was,
  newValue: now,
  oldShown: was,
  newShown: now,
  ...overrides,
})

const COVER = [
  cell('Cover!C12', '1.10', '1.30', { row: 'DSCR', column: 'FY2027' }),
  cell('Cover!D12', '1.20', '1.50', { row: 'DSCR', column: 'FY2028' }),
]

const WORKBOOK: ReportProposalWorkbook = {
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [{ cell: 'Inputs!E12', oldValue: '0.02', newValue: '0.1', oldShown: '2%', newShown: '10%', row: 'Revenue growth', column: 'Year 1' }],
  movedResultCount: 3,
  movedResults: [...COVER, cell('Results!C5', '214', '-61', { newShown: '(61)', row: 'Net profit', column: 'FY2027' })],
  keptCells: [],
  keyResults: COVER,
  beside: [],
  headline: [],
}

const NOTE = 'The new column carries on the margins of the last year, with the growth of the plan. '.repeat(2).trim()
const NEW_COLUMN: Partial<ReportProposalWorkbook> = {
  cells: [
    cell('Ratios!G4', null, 'FY2027E', { row: 'Year', column: 'FY2027E' }),
    cell('Ratios!G6', null, '49,646', { row: 'Revenue', column: 'FY2027E', newFormula: 'F6*1.03' }),
    cell('Ratios!G9', null, '1,290', { row: 'usd_is_depreciation', column: 'FY2027E' }),
    cell('Ratios!G16', null, NOTE, { row: 'Basis', column: 'FY2027E' }),
  ],
  beside: [
    { cell: 'Ratios!F4', shown: 'FY2026', column: 'FY2026' },
    { cell: 'Ratios!F6', shown: '48,200', column: 'FY2026' },
    { cell: 'Ratios!F9', shown: '1,250', column: 'FY2026' },
  ],
  movedResults: [],
  movedResultCount: 0,
  keyResults: [],
}

let wrapper: VueWrapper | null = null
const show = async (workbook: Partial<ReportProposalWorkbook> = {}, props: Record<string, unknown> = {}) => {
  wrapper = mount(WorkbookChangesDialog, {
    attachTo: document.body,
    props: { open: true, workbook: { ...WORKBOOK, ...workbook }, state: 'open', reason: 'Set the growth you asked for.', acceptLabel: 'Accept', discardLabel: 'Discard', ...props },
    global: { plugins: [[VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }) }], createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })] },
  })
  await flushPromises()
}

const showDetail = async (workbook: Partial<ReportProposalWorkbook> = {}, props: Record<string, unknown> = {}) => {
  await show(workbook, props)
  one('workbook-see-detail')!.click()
  await flushPromises()
}

const all = (testId: string, within: ParentNode = document) => [...within.querySelectorAll<HTMLElement>(`[data-testid="${testId}"]`)]
const one = (testId: string) => all(testId)[0] ?? null
const textOf = readText

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

const linesOf = (testId: string) => all(testId).map(line => [...line.children].map(textOf))

describe('WorkbookChangesDialog, the short view without the sheets', () => {
  it('says the change, at most three results of one period each, one way to see more, and the decision, and nothing else', async () => {
    await show({ movedResultCount: 2412 })

    expect(linesOf('workbook-brief-edit')).toEqual([['Revenue growth, Year 1', '2% → to 10%']])
    expect(textOf(one('workbook-brief-label'))).toBe('As a result')
    expect(linesOf('workbook-brief-result')).toEqual([['DSCR, FY2027', '1.10 → to 1.30'], ['Net profit, FY2027', '214 → to (61)']])
    expect([...document.querySelectorAll('[role="dialog"] button')].map(textOf)).toEqual(['', '', 'See more of the 2,412 results', 'Accept', 'Discard'])
    expect(document.querySelector('[role="dialog"]')!.textContent).not.toMatch(/E12|C12|Inputs|Cover|points|Set the growth you asked for/)
    expect(one('workbook-changes-description')!.classList.contains('sr-only')).toBe(true)
  })

  it('opens the detail in place, takes focus there, and gives it back on Back', async () => {
    await show()
    expect(textOf(one('workbook-see-detail'))).toBe('See all 3 results')

    one('workbook-see-detail')!.click()
    await flushPromises()

    expect(one('workbook-brief')).toBeNull()
    expect(one('workbook-list')).not.toBeNull()
    expect(document.activeElement).toBe(one('workbook-back'))
    expect(one('workbook-back')!.getAttribute('aria-label')).toBe('Back to the short view')

    one('workbook-back')!.click()
    await flushPromises()

    expect(one('workbook-list')).toBeNull()
    expect(document.activeElement).toBe(one('workbook-see-detail'))
  })

  it('shows a formula replaced by a number first, says so, and gives the other edits one line', async () => {
    const cells = [1, 2, 3, 4].map(row => cell(`Inputs!B${row}`, '1', '2', { row: `Line ${row}` }))
    await show({ cells: [...cells, cell('Inputs!B9', '410', '385', { row: 'Other income', oldFormula: 'SUM(B4:B8)', newFormula: null })], movedResults: [], movedResultCount: 0, keyResults: [] })

    expect(linesOf('workbook-brief-edit').map(([name]) => name)).toEqual(['Other income Formula replaced by a number', 'Line 1', 'Line 2'])
    expect(textOf(one('workbook-brief-more-edits'))).toBe('and 2 more cells')
    expect(textOf(one('workbook-see-detail'))).toBe('See all 5 cells')
    expect(textOf(one('workbook-brief-none'))).toBe('No other result moved.')
  })

  it('leaves an arrow to the list, and still says that a result is not known', async () => {
    const movedResults = [cell('P&L!D9', '▼', '▲', { row: 'Operating margin' })]
    await show({ movedResults, movedResultCount: 1, keyResults: [], keptCells: [{ cell: 'P&L!D10', value: '▲', calculated: '#NAME?' }] })

    expect(all('workbook-brief-result')).toHaveLength(0)
    expect(one('workbook-brief-more-striking')).toBeNull()
    expect(textOf(one('workbook-brief-kept'))).toBe('1 result is not known until you open the file in Excel.')
    expect(textOf(one('workbook-see-detail'))).toBe('See the result that moved')
  })

  it('counts a changed text it has no room for', async () => {
    const movedResults = [1, 2, 3, 4].map(row => cell(`Tests!C${row}`, 'Pass', 'Breach', { row: `Test ${row}` }))
    await show({ movedResults, movedResultCount: 4, keyResults: [] })

    expect(textOf(one('workbook-brief-more-striking'))).toBe('1 more result changed its text or shows an error.')
  })

  it('shows a new column as a table of figures alone, and marks only the typed-in ones', async () => {
    await show(NEW_COLUMN)

    expect(textOf(one('workbook-brief-title'))).toBe('New column, FY2027E')
    expect([...one('workbook-new-column')!.querySelectorAll('thead th')].map(textOf)).toEqual(['Row', 'FY2026', 'FY2027E'])
    expect(linesOf('workbook-new-cell')).toEqual([['Revenue', '48,200', '49,646'], ['Depreciation', '1,250', '1,290 * typed in']])
    expect(textOf(one('workbook-brief-typed'))).toBe('* Typed in. The others are formulas.')
    expect(one('workbook-new-note')).toBeNull()
    expect(textOf(one('workbook-see-detail'))).toBe('See all 4 cells')
  })

  it('shows one value and the reason where a change reads the same before and after', async () => {
    const same = { oldShown: '18.4%', newShown: '18.4%' }
    await show({
      cells: [
        cell('Inputs!B1', '100', '100', { row: 'Typed over', oldFormula: 'SUM(B4:B8)', newFormula: null }),
        cell('Inputs!B2', '100', '100', { row: 'Other formula', oldFormula: 'A1', newFormula: 'A2' }),
        cell('Inputs!B3', '0.18412', '0.18444', { row: 'Margin', ...same }),
      ],
      movedResults: [cell('Results!C5', '1.231', '1.232', { oldShown: '1.23', newShown: '1.23', row: 'Reserve' })],
      movedResultCount: 1,
      keyResults: [],
    })

    expect(linesOf('workbook-brief-edit')).toEqual([
      ['Typed over Formula replaced by a number', '100'],
      ['Other formula', '100 (formula changed)'],
      ['Margin', '18.4% ( 0.1841 → to 0.1844 )'],
    ])
    expect(linesOf('workbook-brief-result')).toEqual([['Reserve', '1.23 ( 1.231 → to 1.232 )']])

    one('workbook-see-detail')!.click()
    await flushPromises()
    expect(linesOf('workbook-list-cell')).toEqual([
      ['Typed over Inputs, B1', '100', 'Formula replaced by a number. It was =SUM(B4:B8)'],
      ['Other formula Inputs, B2', '100', 'Formula: =A1 to =A2'],
      ['Margin Inputs, B3', '18.4%', '0.1841 → to 0.1844'],
      ['Reserve C5', '1.23', '1.231 → to 1.232'],
    ])
  })

  it.each([
    [{ newFormula: 'A1' }, 'All formulas.'],
    [{}, 'Typed in, not formulas.'],
  ])('says once how the cells were filled when all were filled alike, and drops the empty side', async (overrides, note) => {
    const cells = ['A2', 'B7'].map((address, index) => cell(`Inputs!${address}`, null, '5', { row: `Line ${index}`, ...overrides }))
    await show({ cells, movedResults: [], movedResultCount: 0, keyResults: [] })

    expect(textOf(one('workbook-brief-title'))).toBe('2 empty cells filled')
    expect(linesOf('workbook-brief-edit')).toEqual([['Line 0', '5'], ['Line 1', '5']])
    expect(textOf(one('workbook-brief-typed'))).toBe(note)
  })

  it.each([
    [{ headline: ['Rating (Scorecard!C7) moves from BB to B in Example spread.xlsx.'] }, 'workbook-changes-warning', 'Warning: Rating (Scorecard!C7) moves from BB to B.'],
    [{ passed: false, pendingDocumentId: null }, 'workbook-changes-failed', 'This file did not pass the workbook check, so it cannot be accepted.'],
    [{ checked: false, passed: false, cells: [{ cell: 'Inputs!E12' }] }, 'workbook-changes-unchecked', 'This file is not checked, so its values are not known and it cannot be accepted.'],
    [{ recalculated: false }, 'workbook-brief-label', 'Results stored in the file, not recalculated'],
    [{ keptCells: [{ cell: 'Results!C5', value: '(61)', calculated: '#NAME?' }] }, 'workbook-brief-kept', '1 result is not known until you open the file in Excel.'],
  ])('keeps every word of caution in the first view', async (workbook, testId, words) => {
    await show(workbook)

    expect(textOf(one(testId))).toBe(words)
  })

  it('says which version an accepted change made, and when a later one took its place', async () => {
    await show({}, { state: 'accepted', versionNumber: 2, replaced: true, acceptLabel: null, discardLabel: null })

    expect(textOf(one('workbook-changes-description'))).toBe("Accepted as version 2, no longer in use. The report's data download keeps the figures from the original run.")
    expect(one('workbook-changes-description')!.classList.contains('sr-only')).toBe(false)
  })

  it('says that a change was undone, and that one was never applied', async () => {
    await show({}, { state: 'restored', acceptLabel: null, discardLabel: null })
    expect(textOf(one('workbook-changes-description'))).toBe('Undone. The workbook is back as it was before this change.')

    wrapper!.unmount()
    await show({}, { state: 'discarded', acceptLabel: null, discardLabel: null })
    expect(textOf(one('workbook-changes-description'))).toBe('Not applied.')
  })
})

describe('WorkbookChangesDialog, the list without the sheets', () => {
  it('lists every changed cell with its place and formula, then the results sheet by sheet, and counts those it leaves out', async () => {
    await showDetail({
      cells: [WORKBOOK.cells[0]!, cell('Inputs!C9', '410', '385', { row: 'Other income', oldFormula: 'SUM(C4:C8)', newFormula: null })],
      movedResultCount: 2412,
    })

    expect(linesOf('workbook-list-cell')).toEqual([
      ['Revenue growth, Year 1 Inputs, E12', '2% → to 10%'],
      ['Other income Inputs, C9', '410 → to 385', 'Formula replaced by a number. It was =SUM(C4:C8)'],
      ['DSCR, FY2027 C12', '1.10 → to 1.30'],
      ['DSCR, FY2028 D12', '1.20 → to 1.50'],
      ['Net profit, FY2027 C5', '214 → to (61)'],
    ])
    expect([...document.querySelectorAll('h3')].map(textOf)).toEqual(['What Inia changed', 'Cover 2 results', 'Results 1 result'])
    expect([...document.querySelectorAll('section[aria-labelledby]')].map(section => textOf(document.getElementById(section.getAttribute('aria-labelledby')!)))).toEqual(['What Inia changed', 'Cover 2 results', 'Results 1 result'])
    expect(textOf(one('workbook-reason'))).toBe("Inia's reason: Set the growth you asked for.")
    expect(textOf(one('workbook-data-download'))).toBe("The report's data download keeps the figures from the original run.")
    expect(textOf(one('workbook-list-more'))).toBe('2,409 more results moved and are not listed here. Download the workbook to see them.')
  })

  it('names each sheet of the list by a heading a reader can reach, also where the name holds a space', async () => {
    await showDetail({ movedResults: [cell("'Debt cover'!C5", '1', '2')], movedResultCount: 1, keyResults: [] })

    const section = [...document.querySelectorAll('section[aria-labelledby]')].at(-1)!
    expect(textOf(document.getElementById(section.getAttribute('aria-labelledby')!))).toBe('Debt cover 1 result')
  })

  it('shortens a long text and offers all of it', async () => {
    await showDetail(NEW_COLUMN)

    const more = one('workbook-text-more')!
    expect(textOf(more)).toBe('Read all of it')
    more.click()
    await flushPromises()
    expect(more.getAttribute('aria-expanded')).toBe('true')
    expect(textOf(more)).toBe('Show less')
  })

  it('says which value is not known: one Excel recalculates, one that moved out of sight, and the new value of an unchecked cell', async () => {
    await showDetail({
      movedResults: [cell('Results!C5', '1.231', '1.232', { oldShown: '1.23', newShown: '1.23' })],
      movedResultCount: 1,
      keyResults: [],
      keptCells: [{ cell: "'Ratio sheet'!E2", value: '1.5', calculated: '#NAME?' }],
    })
    expect(linesOf('workbook-list-cell').slice(1)).toEqual([
      ['Results, C5', '1.23', '1.231 → to 1.232'],
      ['Ratio sheet, E2', '1.5', 'Not known until you open the file in Excel'],
    ])

    wrapper!.unmount()
    await showDetail({ checked: false, passed: false, cells: [{ cell: 'Inputs!E12' }], movedResults: [], movedResultCount: 0, keyResults: [] })
    expect(linesOf('workbook-list-cell')).toEqual([['Inputs, E12', 'new value not known']])
  })

  it('prints the address in a warning, because it has no sheet to open', async () => {
    await showDetail({ headline: ['Rating (Scorecard!C7) moves from BB to B in Example spread.xlsx.'] })

    expect(textOf(one('workbook-changes-warning'))).toBe('Warning: Rating (Scorecard!C7) moves from BB to B.')
  })

  it('shows a draft stored before headings and key results were sent, with the values it holds', async () => {
    await showDetail({
      cells: [{ cell: 'Inputs!E12', oldValue: '0.02', newValue: '0.1' }],
      movedResults: [{ cell: 'Results!C5', oldValue: '1', newValue: '2' }],
      movedResultCount: 1,
      keyResults: undefined,
      beside: undefined,
    })

    expect(linesOf('workbook-list-cell')).toEqual([['Inputs, E12', '0.02 → to 0.1'], ['Results, C5', '1 → to 2']])
  })
})

describe('WorkbookChangesDialog, the sheets', () => {
  const INPUTS = previewSheet('Inputs', { A12: 'Revenue growth', E1: 'Year 1', E12: { shown: '10%', wasShown: '2%', mark: 'edited' } })
  const COVER_SHEET = previewSheet('Cover', {
    A12: 'DSCR',
    C1: 'FY2027',
    C12: { shown: '1.30', wasShown: '1.10', mark: 'moved' },
    D12: { shown: '1.50', wasShown: '1.20', mark: 'moved' },
  })
  const RESULTS = previewSheet('Results', { A5: 'Net profit', C5: { shown: '(61)', wasShown: '214', mark: 'moved' } })
  const SHEETS = previewWith(INPUTS, COVER_SHEET, RESULTS, quietSheet('Notes'))
  let sent: Sent[]

  const showSheets = async (workbook: Partial<ReportProposalWorkbook> = {}, preview: WorkbookPreview = SHEETS, props: Record<string, unknown> = {}, answer?: () => Answer) => {
    sent = answerService(API.WorkflowReports.service.instance, answer ?? (() => ({ status: 200, data: preview })))
    await show(workbook, { executionId: 'exec-1', ...props })
    await flushPromises()
  }
  const press = async (testId: string) => {
    one(testId)!.click()
    await flushPromises()
  }
  const address = () => textOf(one('workbook-preview-address'))
  const openSheet = () => document.querySelector('[role="tab"][aria-selected="true"]')!.textContent

  it('shows one line, the sheet on the changed cell, its tabs and the decision, and reads the file once', async () => {
    await showSheets()

    expect(sent).toEqual([expect.objectContaining({ method: 'GET', url: 'api/v1/workflow-reports/exec-1/workbooks/wb-1/preview', params: { changedFileId: 'wb-2' } })])
    expect(linesOf('workbook-headline')).toEqual([['Revenue growth, Year 1 2% → to 10%', 'DSCR, FY2027 1.10 → to 1.30']])
    expect(one('workbook-headline-notes')).toBeNull()
    expect(address()).toBe('E12')
    expect(all('workbook-preview-tab').map(textOf)).toEqual(['Inputs 1', 'Cover', 'Results', 'Notes'])
    expect(one('workbook-brief')).toBeNull()
    expect([textOf(one('workbook-changes-accept')), textOf(one('workbook-changes-discard'))]).toEqual(['Accept', 'Discard'])
  })

  it('says Accept all where the draft holds other changes too', async () => {
    await showSheets({}, SHEETS, { acceptLabel: 'Accept all', discardLabel: 'Discard all' })

    expect([textOf(one('workbook-changes-accept')), textOf(one('workbook-changes-discard'))]).toEqual(['Accept all', 'Discard all'])
  })

  it('goes to the cell of a result pressed in the line, and gives it focus', async () => {
    await showSheets()

    await press('workbook-headline-result')

    expect([openSheet(), address()]).toEqual([expect.stringContaining('Cover'), 'C12'])
    expect((document.activeElement as HTMLElement).dataset.place).toBe('12:3')
  })

  it('opens the cell a warning names in place of its address, and keeps the address of one it does not show', async () => {
    const headline = [
      'Net profit (Results!C5) turns negative in Example spread.xlsx.',
      "Rating ('Score card'!C7) moves from BB to B.",
      'U.S. debt cover (LLCR) (Cover!C12) moves from 1.10 to 1.30. The request did not mention it.',
      'In Example spread.xlsx, Cover!D12 (from 1.20 to 1.50) moved though no cell the change touched feeds it.',
    ]
    await showSheets({ headline })

    expect(all('workbook-changes-warning').map(textOf)).toEqual([
      'Warning: Net profit turns negative.',
      "Warning: Rating ('Score card'!C7) moves from BB to B.",
      'Warning: U.S. debt cover (LLCR) moves from 1.10 to 1.30. The request did not mention it.',
      'Warning: In Example spread.xlsx, Cover!D12 (from 1.20 to 1.50) moved though no cell the change touched feeds it.',
    ])
    const links = [...document.querySelectorAll<HTMLElement>('[data-testid="workbook-changes-warning"] button')]
    expect(links.map(textOf)).toEqual(['Net profit', 'U.S. debt cover (LLCR)'])

    links[1]!.click()
    await flushPromises()
    expect([openSheet(), address()]).toEqual([expect.stringContaining('Cover'), 'C12'])
  })

  it('holds the line to the change, one caution and one result, and steps through the cells of each', async () => {
    const replaced = (address: string) => cell(address, '410', '385', { oldFormula: 'SUM(C4:C8)', newFormula: null })
    const movedResults = [cell('Tests!B1', 'Pass', 'Breach', { row: 'Leverage' }), cell('Tests!B2', 'Pass', 'Breach', { row: 'Cover' }), cell('Tests!B3', '5', '#DIV/0!', { row: 'Yield' })]
    const tests = previewSheet('Tests', Object.fromEntries(movedResults.map(({ cell: at, newShown, oldShown }) => [at.split('!')[1]!, { shown: newShown!, wasShown: oldShown, mark: 'moved' as const }])))
    const inputs = previewSheet('Inputs', { B1: { shown: '385', wasShown: '410', mark: 'edited' }, B2: { shown: '385', wasShown: '410', mark: 'edited' } })
    await showSheets({ cells: [replaced('Inputs!B1'), replaced('Inputs!B2')], movedResults, movedResultCount: 3, keyResults: [] }, previewWith(inputs, tests))

    expect(linesOf('workbook-headline')).toEqual([['2 cells changed', '2 formulas replaced by values', 'Yield 5 → to #DIV/0!']])
    expect(linesOf('workbook-headline-notes')).toEqual([['2 more results to check']])
    const places = []
    for (const part of ['replaced', 'replaced', 'replaced', 'striking', 'striking']) {
      await press(`workbook-headline-${part}`)
      places.push(address())
    }
    expect(places).toEqual(['B1', 'B2', 'B1', 'B1', 'B2'])

    wrapper!.unmount()
    await showSheets({ movedResults: movedResults.slice(0, 2), movedResultCount: 2, keyResults: [] }, previewWith(INPUTS, tests))
    expect(linesOf('workbook-headline')[0]!.slice(1)).toEqual(['Leverage Pass → to Breach', '1 more result to check'])
    expect(one('workbook-headline-notes')).toBeNull()
  })

  it.each([
    ['Pass', 'Breach', true],
    ['5', '#DIV/0!', true],
    ['Breach', 'Pass', false],
    ['BB', 'B', false],
    ['1.13x', '0.98x', false],
  ])('gives a result that turns from %s to %s the colour of a caution: %s', async (was, now, expected) => {
    const tests = previewSheet('Tests', { B1: { shown: now, wasShown: was, mark: 'moved' } })
    await showSheets({ movedResults: [cell('Tests!B1', was, now, { row: 'Covenant test' })], movedResultCount: 1, keyResults: [] }, previewWith(INPUTS, tests))

    expect(textOf(one('workbook-headline-result'))).toBe(`Covenant test ${was} → to ${now}`)
    expect(one('workbook-headline-result')!.classList.contains('headline__part--caution')).toBe(expected)
  })

  it('shows one value and the reason in the line where the change reads the same, and leaves out a result that shows no move', async () => {
    const inputs = previewSheet('Inputs', { B3: { shown: '18.4%', wasShown: '18.4%', mark: 'edited' } })
    const cover = previewSheet('Cover', { C12: { shown: '1.25x', wasShown: '1.25x', mark: 'moved' }, C13: { shown: '4.1', wasShown: '4.0', mark: 'moved' } })
    const margin = { cell: 'Inputs!B3', oldValue: '0.18412', newValue: '0.18444', row: 'Margin' }
    const movedResults = [cell('Cover!C12', '1.2512', '1.2519', { oldShown: null, newShown: null, row: 'DSCR' })]
    await showSheets({ cells: [margin], movedResults, movedResultCount: 1, keyResults: [] }, previewWith(inputs, cover))
    expect(linesOf('workbook-headline')).toEqual([['Margin 18.4% ( 0.1841 → to 0.1844 )']])

    wrapper!.unmount()
    const next = cell('Cover!C13', '4', '4.1', { oldShown: null, newShown: null, row: 'Interest cover' })
    await showSheets({ cells: [{ ...margin, oldFormula: 'B1/B2' }], movedResults: [...movedResults, next], movedResultCount: 2, keyResults: movedResults }, previewWith(inputs, cover))
    expect(linesOf('workbook-headline')).toEqual([['Margin 18.4%', 'Formula replaced by a number', 'Interest cover 4.0 → to 4.1']])
  })

  it('names the figure of a row and not the arrow beside it, in a draft that holds no shown values too', async () => {
    const pnl = previewSheet('P&L', {
      C9: { shown: '19.1%', wasShown: '18.4%', mark: 'moved' },
      D9: { shown: '▲', wasShown: '▼', mark: 'moved' },
      D4: { shown: '▼', wasShown: '▲', mark: 'moved' },
    })
    const stored = { oldShown: null, newShown: null }
    const arrows = [cell('P&L!D4', '0.1', '-0.1', { ...stored, row: 'Revenue' }), cell('P&L!D9', '▼', '▲', { ...stored, row: 'Operating margin' })]
    const margin = cell('P&L!C9', '0.184', '0.191', { ...stored, row: 'Operating margin' })
    await showSheets({ movedResults: [...arrows, margin], movedResultCount: 3, keyResults: [] }, previewWith(INPUTS, pnl))

    expect(linesOf('workbook-headline')[0]!.slice(1)).toEqual(['Operating margin 18.4% → to 19.1%'])
    expect(one('workbook-headline-notes')).toBeNull()

    wrapper!.unmount()
    await showSheets({ movedResults: arrows, movedResultCount: 2, keyResults: arrows }, previewWith(INPUTS, pnl))
    expect(linesOf('workbook-headline')[0]).toHaveLength(1)
    expect(one('workbook-headline-notes')).toBeNull()
  })

  it('says when nothing else moved, when results are only counted, and when Excel still has to recalculate one', async () => {
    await showSheets({ movedResults: [], movedResultCount: 0, keyResults: [] }, previewWith(INPUTS))
    expect(textOf(one('workbook-headline-notes'))).toBe('No other result moved.')

    wrapper!.unmount()
    await showSheets({ movedResultCount: 2412, keptCells: [{ cell: 'Results!C5', value: '(61)', calculated: '#NAME?' }] })
    expect(linesOf('workbook-headline-notes')).toEqual([['2,409 more results moved and are not marked here.', '1 result is not known until you open the file in Excel.']])

    wrapper!.unmount()
    await showSheets({ movedResults: [], movedResultCount: 0, keyResults: [] }, previewWith(INPUTS, quietSheet('Ledger', { unknown: 1300 })))
    expect(linesOf('workbook-headline-notes')).toEqual([['1,300 results had no stored value before, so they are not marked.']])

    wrapper!.unmount()
    await showSheets({ recalculated: false, movedResults: [], movedResultCount: 0, keyResults: [] }, previewWith(INPUTS))
    expect(one('workbook-headline-notes')).toBeNull()
    expect(textOf(one('workbook-changes-not-recalculated'))).toContain('could not be recalculated')
  })

  it('shows the values of the sheet in the line for a draft that holds none as the cell shows them', async () => {
    await showSheets({ cells: [{ cell: 'Inputs!E12', oldValue: '0.02', newValue: '0.1' }] })

    expect(textOf(one('workbook-headline-edit'))).toBe('Inputs, E12 2% → to 10%')
  })

  it('keeps the reason one step away, with what the data download keeps', async () => {
    await showSheets()
    expect([one('workbook-reason'), one('workbook-data-download')]).toEqual([null, null])

    await press('workbook-why')

    expect(textOf(one('workbook-reason'))).toBe('Set the growth you asked for.')
    expect(textOf(one('workbook-data-download'))).toBe("The report's data download keeps the figures from the original run.")
    expect(one('workbook-why')!.getAttribute('aria-expanded')).toBe('true')

    wrapper!.unmount()
    await showSheets({}, SHEETS, { state: 'accepted', versionNumber: 2, acceptLabel: null, discardLabel: null })
    await press('workbook-why')
    expect(one('workbook-data-download')).toBeNull()
  })

  it('opens the whole list from what the sheet leaves out, and goes back to the same cell', async () => {
    const inputs = { ...INPUTS, edited: 90, rowGaps: [{ first: 13, last: 300, edited: 89, moved: 0 }] }
    const cells = Array.from({ length: 90 }, (_, index) => cell(`Inputs!E${index + 12}`, '1', '2'))
    await showSheets({ cells, movedResultCount: 2412 }, previewWith(inputs, COVER_SHEET, RESULTS))
    await press('workbook-headline-result')
    document.querySelector<HTMLElement>('[role="tab"]')!.click()
    await flushPromises()

    await press('workbook-sheet-left-out')
    expect(all('workbook-list-cell').length).toBeGreaterThan(89)
    expect(document.activeElement).toBe(one('workbook-back'))
    expect(one('workbook-back')!.getAttribute('aria-label')).toBe('Back to the sheet')
    expect(textOf(one('workbook-changes-accept'))).toBe('Accept')

    await press('workbook-back')
    expect(one('workbook-list')).toBeNull()
    expect(document.activeElement).toBe(one('workbook-sheet-left-out'))
    expect(address()).toBe('E12')

    await press('workbook-headline-unmarked')
    expect(one('workbook-list')).not.toBeNull()
  })

  it('gives focus to the title on the way back when the draft changed while the list was open', async () => {
    const inputs = { ...INPUTS, rowGaps: [{ first: 13, last: 300, edited: 1, moved: 0 }] }
    await showSheets({}, previewWith(inputs, COVER_SHEET, RESULTS))
    await press('workbook-sheet-left-out')

    await wrapper!.setProps({ workbook: { ...WORKBOOK, pendingDocumentId: 'wb-3' } })
    await flushPromises()
    await press('workbook-back')

    expect(sent).toHaveLength(2)
    expect(one('workbook-preview')).not.toBeNull()
    expect(document.activeElement).toBe(one('workbook-changes-title'))
  })

  it.each([
    ['cannot be read', () => ({ status: 409, data: { detail: 'No preview.' } })],
    ['holds no rows to show', () => ({ status: 200, data: previewWith(quietSheet('Inputs', { edited: 1 })) })],
  ])('falls back to the short view when the file %s', async (_name, answer) => {
    await showSheets({}, SHEETS, {}, answer)

    expect(one('workbook-preview')).toBeNull()
    expect(linesOf('workbook-brief-edit')).toEqual([['Revenue growth, Year 1', '2% → to 10%']])
  })

  it('offers to try again when the platform is busy, and says nothing of it when the file has no sheet to show', async () => {
    let busy = true
    await showSheets({}, SHEETS, {}, () => (busy ? { status: 503, data: { title: 'Busy.' } } : { status: 200, data: SHEETS }))
    expect(textOf(one('workbook-not-opened'))).toBe('The workbook did not open as a sheet. Try again')
    expect(one('workbook-brief')).not.toBeNull()

    busy = false
    await press('workbook-try-again')
    await flushPromises()
    expect([one('workbook-not-opened'), one('workbook-brief')]).toEqual([null, null])
    expect(address()).toBe('E12')
    expect(document.activeElement).toBe(one('workbook-changes-title'))

    wrapper!.unmount()
    await showSheets({}, SHEETS, {}, () => ({ status: 409, data: { title: 'No preview.' } }))
    expect(one('workbook-not-opened')).toBeNull()
  })

  it('says it opens the workbook while it reads it, and moves no focus when it is ready', async () => {
    answerService(API.WorkflowReports.service.instance, () => ({ status: 200, data: SHEETS }))
    let release = () => {}
    const held = new Promise<void>(resolve => (release = resolve))
    const instance = API.WorkflowReports.service.instance
    const adapter = instance.defaults.adapter as (config: unknown) => Promise<never>
    instance.defaults.adapter = async config => {
      await held
      return adapter(config)
    }
    await show({}, { executionId: 'exec-1' })
    expect(textOf(one('workbook-opening'))).toBe('Opening the workbook')
    const status = one('workbook-status')!
    expect([status.getAttribute('role'), textOf(status)]).toEqual(['status', 'Opening the workbook'])
    expect(textOf(one('workbook-headline-edit'))).toBe('Revenue growth, Year 1 2% → to 10%')

    release()
    await flushPromises()
    await flushPromises()

    expect(one('workbook-preview')).not.toBeNull()
    expect([one('workbook-status') === status, textOf(status)]).toEqual([true, 'The workbook is open.'])
    expect(document.activeElement).toBe(one('workbook-changes-title'))
  })

  it.each([
    [{ passed: false, pendingDocumentId: null }, 'workbook-changes-failed'],
    [{ checked: false, passed: false, pendingDocumentId: null }, 'workbook-changes-unchecked'],
  ])('asks for no sheet of a file that is not ready, and offers no Accept and no download', async (workbook, warning) => {
    await showSheets(workbook, SHEETS, { acceptLabel: null })

    expect(sent).toEqual([])
    expect(one(warning)).not.toBeNull()
    expect(one('workbook-brief')).not.toBeNull()
    expect(textOf(one('workbook-changes-description'))).toBe('Proposed by Inia. The workbook in use is unchanged.')
    expect([one('workbook-changes-accept'), one('workbook-changes-download')]).toEqual([null, null])
    expect(one('workbook-changes-discard')).not.toBeNull()
  })

  it('shows the sheets of an accepted change with its version, and nothing to decide', async () => {
    await showSheets({}, SHEETS, { state: 'accepted', versionNumber: 2, acceptLabel: null, discardLabel: null })

    expect(address()).toBe('E12')
    expect(textOf(one('workbook-changes-description'))).toContain('Accepted as version 2.')
    expect(one('workbook-changes-download')).not.toBeNull()
    expect(document.querySelector('footer')).toBeNull()
  })
})
