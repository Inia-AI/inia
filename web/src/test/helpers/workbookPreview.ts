import type { WorkbookPreview, WorkbookPreviewCell, WorkbookPreviewSheet } from '@/api/workflowReports/schema'
import { columnNumber } from '@/lib/workbookStory'

type CellInput = string | (Partial<WorkbookPreviewCell> & { shown?: string })

const isFigure = (text: string | undefined) => /^\(?-?[\d.,]+[%x]?\)?$/.test(text ?? '')

/** A sheet of a preview from its cells by address, with every row and column up to the last one and the counts of its marks. */
export function previewSheet(name: string, cells: Record<string, CellInput>, overrides: Partial<WorkbookPreviewSheet> = {}): WorkbookPreviewSheet {
  const placed = Object.entries(cells).map(([address, input]) => {
    const [, letters, row] = /^([A-Z]+)(\d+)$/.exec(address)!
    const cell = typeof input === 'string' ? { shown: input } : input
    return { row: Number(row), cell: { column: columnNumber(letters!), isNumber: isFigure(cell.shown ?? cell.wasShown ?? undefined), ...cell } }
  })
  const upTo = (last: number) => Array.from({ length: last }, (_, index) => index + 1)
  const marked = (mark: string) => placed.filter(({ cell }) => cell.mark === mark).length
  return {
    name,
    edited: marked('edited'),
    moved: marked('moved'),
    columns: upTo(Math.max(0, ...placed.map(({ cell }) => cell.column))).map(index => ({ index, width: 10 })),
    rows: upTo(Math.max(0, ...placed.map(({ row }) => row))).map(index => ({
      index,
      cells: placed.filter(({ row }) => row === index).map(({ cell }) => cell).sort((a, b) => a.column - b.column),
    })),
    ...overrides,
  }
}

/** A sheet the preview lists without its rows, as the platform sends one where nothing changed. */
export const quietSheet = (name: string, overrides: Partial<WorkbookPreviewSheet> = {}) => previewSheet(name, {}, overrides)

export const previewWith = (...sheets: WorkbookPreviewSheet[]): WorkbookPreview => ({ sheets, styles: [{}, { bold: true, fill: '#1F3864', align: 'center' }, { wrap: true }] })
