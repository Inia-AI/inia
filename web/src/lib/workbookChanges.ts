import type {
  ReportProposalCell,
  ReportProposalItem,
  ReportProposalSet,
  ReportProposalWorkbook,
} from '@/api/reportConversation/schema'
import type { ReportWorkbookVersion, WorkflowExecutionDocument } from '@/api/workflowReports/schema'
import { fullFileName, readableFileNames } from '@/lib/fileName'

export const WORKBOOK_EXTENSIONS = ['xlsx', 'xlsm'] as const

export interface WorkbookChange {
  item: ReportProposalItem
  workbook: ReportProposalWorkbook
}

export interface FormulaChange {
  was: string | null
  now: string | null
  replacedBy: 'number' | 'value' | 'nothing' | null
}

export const workbookChanges = (set: ReportProposalSet): WorkbookChange[] =>
  set.items.flatMap(item => (item.kind === 'workbook' && item.workbook ? [{ item, workbook: item.workbook }] : []))

/** The readable name of each workbook of a set, by its full name. Two that would read the same keep their full names. */
export const workbookNamesOf = (set: ReportProposalSet) => readableFileNames(workbookChanges(set).map(change => change.workbook.name))

/** The headline warnings of the set's workbooks, with the readable name of each file they name. */
export function headlineWarnings(set: ReportProposalSet): string[] {
  const workbooks = workbookChanges(set).map(change => change.workbook)
  const lines = [...new Set(workbooks.flatMap(workbook => workbook.headline ?? []))]
  const shown = lines.length === 0 && set.headlineWarning ? [set.headlineWarning] : lines
  const names = [...workbookNamesOf(set)]
  return shown.map(line => names.reduce((text, [name, readable]) => text.replaceAll(name, readable), line))
}

export function splitCell(cell: string): { sheet: string; address: string } {
  const bang = cell.lastIndexOf('!')
  if (bang <= 0) {
    return { sheet: '', address: cell }
  }
  const quoted = cell.slice(0, bang)
  const sheet = quoted.length > 1 && quoted.startsWith("'") && quoted.endsWith("'") ? quoted.slice(1, -1).replaceAll("''", "'") : quoted
  return { sheet, address: cell.slice(bang + 1).replaceAll('$', '') }
}

const formulaText = (formula: string | null | undefined) => (formula ? `=${formula.replace(/^=/, '')}` : null)

const replacementOf = (value: string | null | undefined) => {
  if (value === null || value === undefined || value === '') {
    return 'nothing'
  }
  return value.trim() !== '' && Number.isFinite(Number(value)) ? 'number' : 'value'
}

export function formulaChangeOf(cell: Pick<ReportProposalCell, 'oldFormula' | 'newFormula' | 'newValue'>): FormulaChange | null {
  const was = formulaText(cell.oldFormula)
  const now = formulaText(cell.newFormula)
  if (was === now) {
    return null
  }
  return { was, now, replacedBy: now ? null : replacementOf(cell.newValue) }
}

/** The names of the workbooks that keep a set from being accepted, by why. */
export const blockedWorkbooksOf = (set: ReportProposalSet): { failed: string[]; unchecked: string[] } => {
  const workbooks = workbookChanges(set).map(change => change.workbook)
  return {
    failed: workbooks.filter(workbook => workbook.checked && !workbook.passed).map(workbook => workbook.name),
    unchecked: workbooks.filter(workbook => !workbook.checked).map(workbook => workbook.name),
  }
}

export const versionOfFile = (versions: readonly ReportWorkbookVersion[] | undefined, fileId: string | null | undefined) =>
  (fileId ? versions?.find(version => version.fileId === fileId) : undefined) ?? null

export const currentVersionOf = (versions: readonly ReportWorkbookVersion[] | undefined) => versions?.find(version => version.current) ?? null

const extensionOf = (document: WorkflowExecutionDocument) => (document.extension ?? '').replace(/^\./, '').toLowerCase()

export const isWorkbookDocument = (document: WorkflowExecutionDocument) =>
  typeof document.workbookVersion === 'number' || (WORKBOOK_EXTENSIONS as readonly string[]).includes(extensionOf(document))

export const outputWorkbooksOf = (documents: readonly WorkflowExecutionDocument[] | undefined) =>
  (documents ?? []).filter(document => document.isOutputDocument === true && document.shouldBeDisplayedInOutput !== false && isWorkbookDocument(document))

export function barWorkbooks(outputs: readonly WorkflowExecutionDocument[], draft: ReportProposalSet | null): string[] {
  const changed = new Set(draft ? workbookChanges(draft).map(change => change.workbook.documentId) : [])
  if (outputs.length === 1) {
    return [outputs[0]!.fileId]
  }
  return outputs.filter(document => changed.has(document.fileId) || (document.workbookVersion ?? 0) > 1).map(document => document.fileId)
}

export interface BarChip {
  key: string
  fileId: string
  name: string
  shownName: string
  proposed: ReportProposalWorkbook | null
}

export const workbookIdOf = (document: WorkflowExecutionDocument) => document.workbookVersions?.[0]?.fileId ?? document.fileId

export function barChipsOf(outputs: readonly WorkflowExecutionDocument[], draft: ReportProposalSet | null): BarChip[] {
  const proposed = new Map(draft ? workbookChanges(draft).map(change => [change.workbook.documentId, change.workbook]) : [])
  const shown = new Set(barWorkbooks(outputs, draft))
  const names = readableFileNames(outputs.map(fullFileName))
  return outputs
    .filter(document => shown.has(document.fileId))
    .map(document => {
      const name = fullFileName(document)
      return { key: workbookIdOf(document), fileId: document.fileId, name, shownName: names.get(name) ?? name, proposed: proposed.get(document.fileId) ?? null }
    })
}
