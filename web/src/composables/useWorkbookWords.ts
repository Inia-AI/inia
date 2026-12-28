import { useI18n } from 'vue-i18n'
import type { WorkbookPreviewCell } from '@/api/workflowReports/schema'
import type { StoryCell, StoryColumn, WorkbookStory } from '@/lib/workbookStory'

/** A workbook change in one line: what changed and, for a single cell, its values. */
export interface WorkbookLine {
  name: string
  cell: StoryCell | null
}

/** The two values of a change, and what changed where they read the same. */
export type WorkbookValue = Pick<StoryCell, 'was' | 'now' | 'wasUnknown' | 'stored'> & { reason: string | null }

/** The words for a workbook change: the name of a cell and the change in one line, for the draft card and the changes view. */
export function useWorkbookWords() {
  const { t, locale } = useI18n()

  const placeOf = (cell: Pick<StoryCell, 'sheet' | 'address'>) =>
    cell.sheet ? t('shared.inia.workbook.names.place', { sheet: cell.sheet, address: cell.address }) : cell.address

  const nameOf = (cell: StoryCell) => {
    if (cell.label && cell.heading) {
      return t('shared.inia.workbook.names.withHeading', { label: cell.label, heading: cell.heading })
    }
    return cell.label ?? cell.heading ?? placeOf(cell)
  }

  const nameOfColumn = (column: StoryColumn) => column.heading ?? t('shared.inia.workbook.names.column', { column: column.column })

  /** The names of the cells a short list shows. Two cells that would read the same also say where they are. */
  const distinctNames = (cells: readonly StoryCell[]): string[] => {
    const names = cells.map(nameOf)
    return cells.map((cell, index) => {
      const name = names[index]!
      const place = placeOf(cell)
      return name !== place && names.filter(other => other === name).length > 1 ? t('shared.inia.workbook.names.at', { name, place }) : name
    })
  }

  const columnTitle = (column: StoryColumn) => t('shared.inia.workbook.digest.addsColumn', { heading: column.heading })

  const lineOf = ({ edits, newColumn, allNew }: WorkbookStory): WorkbookLine => {
    const count = edits.length
    if (count === 1) {
      return { name: nameOf(edits[0]!), cell: edits[0]! }
    }
    if (newColumn) {
      return { name: columnTitle(newColumn), cell: null }
    }
    return { name: count === 0 ? t('shared.inia.workbook.digest.none') : t(`shared.inia.workbook.digest.${allNew ? 'adds' : 'changes'}`, { count }, count), cell: null }
  }

  const formulaReasonOf = ({ formula }: StoryCell) =>
    formula && t(`shared.inia.workbook.formula.same.${formula.replacedBy ?? (formula.was ? 'changed' : 'added')}`)

  const valueOf = (cell: StoryCell, shown: Pick<StoryCell, 'was' | 'now' | 'wasUnknown'> = cell): WorkbookValue => ({
    was: shown.was,
    now: shown.now,
    wasUnknown: shown.wasUnknown,
    reason: formulaReasonOf(cell),
    stored: cell.stored,
  })

  /** What a cell of the sheet shows now. A formula whose result the file does not store is not an empty cell. */
  const shownNow = (cell: WorkbookPreviewCell) => cell.shown ?? t(`shared.inia.workbook.value.${cell.formula ? 'newNotKnown' : 'emptyShort'}`)

  /** True where the value before is known and reads differently. A formula whose result the earlier file did not store was not an empty cell. */
  const showsBefore = ({ shown, wasShown, wasFormula }: WorkbookPreviewCell) => (wasShown ?? null) !== (shown ?? null) && !(wasShown == null && wasFormula)

  /** A changed cell of the sheet, read out: its value, the one before where it differs, and why it changed. */
  const readOut = (cell: WorkbookPreviewCell, stored: boolean) =>
    [
      shownNow(cell),
      showsBefore(cell) && t('shared.inia.workbook.preview.cell.was', { was: cell.wasShown ?? t('shared.inia.workbook.value.emptyShort') }),
      t(`shared.inia.workbook.preview.cell.${cell.mark === 'moved' && stored ? 'stored' : cell.mark}`),
    ]
      .filter(Boolean)
      .join(', ')

  const countText = (count: number) => new Intl.NumberFormat(locale.value).format(count)

  return { placeOf, nameOf, nameOfColumn, distinctNames, lineOf, columnTitle, valueOf, shownNow, showsBefore, readOut, countText }
}
