import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { defineComponent } from 'vue'
import { EN } from '@/assets/locales/en'
import type { ReportProposalCell, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import { storyCellOf, storyOf } from '@/lib/workbookStory'
import { useWorkbookWords } from './useWorkbookWords'

const words = () => {
  let result: ReturnType<typeof useWorkbookWords>
  mount(defineComponent({ setup: () => ((result = useWorkbookWords()), () => null) }), {
    global: { plugins: [createI18n({ legacy: false, locale: 'en', messages: { en: EN } })] },
  })
  return result!
}

const cell = (address: string, was: [string, string] | null, now: [string, string] | null, overrides: Partial<ReportProposalCell> = {}): ReportProposalCell => ({
  cell: address,
  oldValue: was?.[0] ?? null,
  oldShown: was?.[1] ?? null,
  newValue: now?.[0] ?? null,
  newShown: now?.[1] ?? null,
  ...overrides,
})
const same = (value: string): [string, string] => [value, value]

const workbook = (overrides: Partial<ReportProposalWorkbook>): ReportProposalWorkbook => ({
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [],
  movedResultCount: 0,
  movedResults: [],
  keptCells: [],
  ...overrides,
})

describe('useWorkbookWords', () => {
  const { nameOf: nameOfCell, placeOf, lineOf, distinctNames } = words()

  it('names a cell by its labels, and by its place only when it has none', () => {
    const named = (overrides: Partial<ReportProposalCell>) => nameOfCell(storyCellOf(cell('Results!C5', same('1'), same('2'), overrides)))

    expect(named({ row: 'usd_is_net_profit', column: 'FY2027' })).toBe('Net profit, FY2027')
    expect([named({ row: 'Net profit' }), named({ column: 'FY2027' }), named({})]).toEqual(['Net profit', 'FY2027', 'Results, C5'])
    expect(placeOf({ sheet: '', address: 'C5' })).toBe('C5')
  })

  it('puts a workbook change in one line: the cell and its values for a single one, else how many cells or the new column', () => {
    const growth = cell('Inputs!E12', ['0.02', '2%'], ['0.1', '10%'], { row: 'Revenue growth', column: 'Year 1' })
    const other = cell('Inputs!E13', same('1'), same('2'))
    const filled = [cell('Ratios!G6', null, same('5'), { column: 'FY2027' }), cell('Ratios!G7', null, same('6'), { column: 'FY2027' })]
    const nameOf = (overrides: Partial<ReportProposalWorkbook>) => lineOf(storyOf(workbook(overrides))).name

    expect(lineOf(storyOf(workbook({ cells: [growth] })))).toMatchObject({ name: 'Revenue growth, Year 1', cell: { was: '2%', now: '10%' } })
    expect(lineOf(storyOf(workbook({ cells: [growth, other] })))).toEqual({ name: '2 cells changed', cell: null })
    expect(nameOf({ cells: filled })).toBe('2 empty cells filled')
    const beside = [{ cell: 'Ratios!F4', shown: 'FY2026', column: 'FY2026' }, { cell: 'Ratios!F6', shown: '4', column: 'FY2026' }]
    expect(nameOf({ cells: filled, beside })).toBe('2 empty cells filled')
    expect(nameOf({ cells: [cell('Ratios!G4', null, same('FY2027'), { column: 'FY2027' }), ...filled], beside })).toBe('New column, FY2027')
    expect(nameOf({ cells: [{ cell: 'Ratios!G6' }] })).toBe('Ratios, G6')
    expect(nameOf({})).toBe('No changed cells listed yet')
  })

  it('says where two cells are that a short list would name alike', () => {
    const profit = (address: string) => storyCellOf(cell(address, same('1'), same('2'), { row: 'Net profit' }))

    expect(distinctNames([profit('Results!C5'), profit('Summary!B4'), storyCellOf(cell('Results!C6', same('1'), same('2'), { row: 'Tax' }))])).toEqual([
      'Net profit (Results, C5)',
      'Net profit (Summary, B4)',
      'Tax',
    ])
  })
})
