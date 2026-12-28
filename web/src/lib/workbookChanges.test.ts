import { describe, expect, it } from 'vitest'
import type { ReportProposalSet, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import type { WorkflowExecutionDocument } from '@/api/workflowReports/schema'
import { barChipsOf, barWorkbooks, formulaChangeOf, headlineWarnings, outputWorkbooksOf, splitCell } from './workbookChanges'

const workbook = (overrides: Partial<ReportProposalWorkbook> = {}): ReportProposalWorkbook => ({
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120', row: 'Revenue' }],
  movedResultCount: 3,
  movedResults: [{ cell: 'Summary!$C$4', oldValue: '0.18', newValue: '0.2', oldShown: '18.0%', newShown: '20.0%' }],
  keptCells: [{ cell: "'Ratio sheet'!E2", value: '1.5', calculated: '#NAME?' }],
  ...overrides,
})

const setWith = (books: ReportProposalWorkbook[], headlineWarning: string | null = null): ReportProposalSet => ({
  id: 'set-1',
  state: 'open',
  version: 'v1',
  summary: '',
  headlineWarning,
  items: books.map((book, index) => ({
    id: `item-${index}`,
    kind: 'workbook',
    paragraphId: '',
    newText: '',
    explanation: '',
    sources: [],
    workbook: book,
  })),
})

const output = (fileId: string, extension: string, overrides: Partial<WorkflowExecutionDocument> = {}): WorkflowExecutionDocument => ({
  fileId,
  name: fileId,
  extension,
  isOutputDocument: true,
  shouldBeDisplayedInOutput: true,
  ...overrides,
})

describe('workbookChanges', () => {
  it('shows a formula only where it changed, and names what replaced it', () => {
    const change = (oldFormula: string | null, newFormula: string | null, newValue: string | null = '412700') => formulaChangeOf({ oldFormula, newFormula, newValue })

    expect(change('SUM(D4:D11)', null)).toEqual({ was: '=SUM(D4:D11)', now: null, replacedBy: 'number' })
    expect(change('SUM(D4:D11)', null, 'n/a')).toEqual({ was: '=SUM(D4:D11)', now: null, replacedBy: 'value' })
    expect(change('SUM(D4:D11)', null, null)).toEqual({ was: '=SUM(D4:D11)', now: null, replacedBy: 'nothing' })
    expect(change('=SUM(D4:D11)', 'SUM(D4:D12)')).toEqual({ was: '=SUM(D4:D11)', now: '=SUM(D4:D12)', replacedBy: null })
    expect(change(null, 'SUM(D4:D12)')).toEqual({ was: null, now: '=SUM(D4:D12)', replacedBy: null })
    expect(change('SUM(D4:D11)', 'SUM(D4:D11)')).toBeNull()
    expect(change(null, null)).toBeNull()
  })

  it('reads a quoted sheet name and drops the absolute marks', () => {
    expect(splitCell("'It''s here'!$A$1")).toEqual({ sheet: "It's here", address: 'A1' })
    expect(splitCell('B2')).toEqual({ sheet: '', address: 'B2' })
  })

  it('takes each workbook\'s headline lines once, and the set\'s warning when no workbook gives lines', () => {
    const line = 'Rating (Scorecard!C7) moves from BB to B in Example spread.xlsx.'
    expect(headlineWarnings(setWith([workbook({ headline: [line] }), workbook({ headline: [line] })], line))).toEqual([line])
    expect(headlineWarnings(setWith([workbook()], 'A warning.'))).toEqual(['A warning.'])
    expect(headlineWarnings(setWith([workbook()]))).toEqual([])
  })

  it('names a file in a warning without the id a run adds', () => {
    const name = 'Example spread-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5.xlsx'

    expect(headlineWarnings(setWith([workbook({ name, headline: [`Rating moves from BB to B in ${name}.`] })]))).toEqual(['Rating moves from BB to B in Example spread.xlsx.'])
  })

  it('shows the only output workbook in the bar, and of several only those the open set changes', () => {
    const outputs = outputWorkbooksOf([
      output('wb-1', '.xlsx'),
      output('doc-1', '.docx'),
      output('wb-hidden', '.xlsm', { shouldBeDisplayedInOutput: false }),
      output('input-1', '.xlsx', { isOutputDocument: false }),
    ])
    expect(outputs.map(document => document.fileId)).toEqual(['wb-1'])
    expect(barWorkbooks(outputs, null)).toEqual(['wb-1'])

    const several = outputWorkbooksOf([output('wb-1', '.xlsx'), output('wb-3', 'xlsm')])
    expect(barWorkbooks(several, null)).toEqual([])
    expect(barWorkbooks(several, setWith([workbook({ documentId: 'wb-3' })]))).toEqual(['wb-3'])
  })

  it('keeps a workbook with more than one version in the bar of several after its change is accepted, so its History stays', () => {
    const several = [output('wb-1', '.xlsx', { workbookVersion: 1 }), output('wb-2', '.xlsx', { workbookVersion: 2 })]

    expect(barWorkbooks(several, null)).toEqual(['wb-2'])
    expect(barWorkbooks(several, setWith([workbook({ documentId: 'wb-1' })]))).toEqual(['wb-1', 'wb-2'])
  })

  it('keys a bar chip by the workbook\'s first version, so a restore that changes the file in use keeps the same chip', () => {
    const before = barChipsOf([output('wb-2', '.xlsx', { workbookVersion: 2, workbookVersions: [{ number: 1, fileId: 'wb-1' }, { number: 2, fileId: 'wb-2' }] })], null)
    const after = barChipsOf(
      [output('wb-1', '.xlsx', { workbookVersion: 3, workbookVersions: [{ number: 1, fileId: 'wb-1' }, { number: 2, fileId: 'wb-2' }, { number: 3, fileId: 'wb-1' }] })],
      null,
    )

    expect(before.map(chip => [chip.key, chip.fileId])).toEqual([['wb-1', 'wb-2']])
    expect(after.map(chip => [chip.key, chip.fileId])).toEqual([['wb-1', 'wb-1']])
    expect(barChipsOf([output('wb-9', '.xlsx')], null)[0]!.key).toBe('wb-9')
  })

  it('shows a workbook in the bar without the id a run adds to its name', () => {
    const id = '3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5'

    expect(barChipsOf([output('wb-1', '.xlsx', { name: `Spread-${id}` })], null)[0]).toMatchObject({ name: `Spread-${id}.xlsx`, shownName: 'Spread.xlsx' })
  })
})
