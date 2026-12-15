import { describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { computed, defineComponent, h, ref } from 'vue'
import type { Row } from '@tanstack/vue-table'
import DataTable from '@/components/organisms/DataTable/DataTable.vue'
import { accessibleName, tablePlugins } from '@/test/helpers/rowControls'
import { documentDetailsRoute } from '@/lib/routes'
import { formatDateTime, formatDateTimeSeconds } from '@/lib/utils'
import useDocumentsTable, { type DocumentRow } from './documents'

const document = (id: string, name: string, createdAt: string): DocumentRow => ({
  id,
  name,
  mediaType: 'ApplicationPdf',
  sizeBytes: 2048,
  extension: '.pdf',
  userId: 'u1',
  documentCategoryId: 'annual-report',
  workflowTypeId: null,
  class: null,
  processingState: 'Processed',
  processingError: null,
  createdAt,
  updatedAt: null,
  categoryName: 'Annual report',
  userName: 'Priya Nair',
  workflowTypeName: null,
})

const controlNamesByRow = (documents: DocumentRow[]) => {
  const wrapper = mount(
    defineComponent({
      setup() {
        const rows = ref(documents)
        const { columns } = useDocumentsTable({
          rows,
          selection: ref(new Set<string>()),
          allSelected: computed(() => 'off' as const),
          onToggleRow: vi.fn(),
          onToggleAll: vi.fn(),
          onPreview: vi.fn(),
          onDownload: vi.fn(),
          onEdit: vi.fn(),
          onDelete: vi.fn(),
          canDeleteDocuments: ref(true),
          canSelectAny: ref(true),
          canDelete: () => true,
        })
        return () =>
          h(DataTable, {
            columns: columns.value,
            data: rows.value,
            rowTo: (row: Row<DocumentRow>) => documentDetailsRoute(row.original.id),
          })
      },
    }),
    {
      global: {
        plugins: tablePlugins([{ name: 'DocumentDetails', path: '/documents/:id', component: { render: () => null } }]),
      },
    },
  )
  return wrapper
    .findAll('tbody tr')
    .map(row => row.findAll('a, button').map(control => accessibleName(control.element)))
}

describe('documents table row controls', () => {
  it('names each control of a document with a name of its own after that name alone', () => {
    const [annual] = controlNamesByRow([
      document('d1', 'annual-report-2025', '2026-11-30T19:13:05Z'),
      document('d2', 'fund-letter', '2026-11-30T19:13:41Z'),
    ])

    expect(annual).toEqual(
      expect.arrayContaining([
        'Select annual-report-2025',
        'Preview annual-report-2025',
        'Download annual-report-2025',
        'Edit annual-report-2025',
        'Delete annual-report-2025',
      ]),
    )
  })

  it('tells documents of one name apart by when each was uploaded, in every control of the row', () => {
    const names = controlNamesByRow([
      document('d1', 'qa-fixture_no_overview', '2026-11-30T19:13:05Z'),
      document('d2', 'qa-fixture_no_overview', '2026-11-30T19:13:41Z'),
      document('d3', 'qa-fixture_no_overview', '2026-11-30T18:47:00Z'),
      document('d4', 'fund-letter', '2026-11-30T19:13:05Z'),
    ])

    const earlier = `qa-fixture_no_overview, uploaded ${formatDateTime('2026-11-30T18:47:00Z')}`
    expect(names[2]).toEqual([
      `Select ${earlier}`,
      earlier,
      `Preview ${earlier}`,
      `Download ${earlier}`,
      `Edit ${earlier}`,
      `Delete ${earlier}`,
    ])
    expect(names[0]).toContain(`Download qa-fixture_no_overview, uploaded ${formatDateTimeSeconds('2026-11-30T19:13:05Z')}`)
    expect(names[1]).toContain(`Download qa-fixture_no_overview, uploaded ${formatDateTimeSeconds('2026-11-30T19:13:41Z')}`)
    expect(names[3]).toContain('Download fund-letter')
    const everyName = names.flat()
    expect(new Set(everyName).size).toBe(everyName.length)
  })
})
