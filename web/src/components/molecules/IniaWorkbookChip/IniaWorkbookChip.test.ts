import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportProposalWorkbook } from '@/api/reportConversation/schema'
import type { ReportWorkbookVersion } from '@/api/workflowReports/schema'
import { WORKFLOW_REPORT_QUERY_KEYS } from '@/api/workflowReports'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import IniaWorkbookChip from './IniaWorkbookChip.vue'


const version = (number: number, overrides: Partial<ReportWorkbookVersion> = {}): ReportWorkbookVersion => ({
  number,
  kind: 'original',
  by: null,
  at: '2026-12-09T09:00:00Z',
  fileId: `wb-${number}`,
  wordFileId: null,
  request: null,
  explanation: null,
  restoredVersion: null,
  cells: [],
  current: false,
  ...overrides,
})

const TWO = [
  version(3, { kind: 'restore', by: 'Analyst', restoredVersion: 1, current: true, cells: [{ cell: 'Inputs!B7', oldValue: '120', newValue: '100' }] }),
  version(2, { kind: 'accept', by: 'Analyst', request: 'Use 120 for revenue', cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120' }] }),
  version(1),
]

const PROPOSED: ReportProposalWorkbook = {
  documentId: 'wb-3',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'pending-1',
  cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '130' }],
  movedResultCount: 0,
  movedResults: [],
  keptCells: [],
}

let versions: ReportWorkbookVersion[]
let reportRequests: Sent[]
let fileRequests: Sent[]
let onRestore: () => Answer
let queryClient: QueryClient
let wrapper: VueWrapper | null = null

const mountChip = async (proposed: ReportProposalWorkbook | null = null, workbookId?: string) => {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  wrapper = mount(IniaWorkbookChip, {
    attachTo: document.body,
    props: { executionId: 'exec-1', fileId: 'wb-3', workbookId, name: 'Example spread.xlsx', proposed },
    global: {
      plugins: [[VueQueryPlugin, { queryClient }], createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })],
    },
  })
  await flushPromises()
}

const find = (testId: string) => wrapper!.find(`[data-testid="${testId}"]`)
const get = (testId: string) => wrapper!.get(`[data-testid="${testId}"]`)
const inDialog = (testId: string) => document.querySelector<HTMLElement>(`[data-testid="${testId}"]`)

describe('IniaWorkbookChip', () => {
  beforeEach(() => {
    versions = [version(1, { current: true })]
    onRestore = () => ({ status: 204 })
    reportRequests = answerService(API.WorkflowReports.service.instance, request =>
      request.method === 'GET' && request.url.endsWith('/versions') ? { status: 200, data: versions } : onRestore(),
    )
    fileRequests = answerService(API.Files.service.instance, () => ({ status: 200, data: 'bytes' }))
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    document.body.innerHTML = ''
  })

  it('reads Version 1 with a download of that version, and no History while there is one version', async () => {
    await mountChip()

    expect(get('workbook-chip').attributes('role')).toBe('group')
    expect(get('workbook-chip').attributes('aria-label')).toBe('Example spread.xlsx')
    expect(get('workbook-chip-name').text()).toBe('Example spread.xlsx')
    expect(get('workbook-chip-state').text()).toBe('Version 1')
    expect(find('workbook-chip-history').exists()).toBe(false)
    expect(find('workbook-chip-cells').exists()).toBe(false)
    expect(get('workbook-chip-download').attributes('aria-label')).toBe('Download Example spread.xlsx, version 1')

    await get('workbook-chip-download').trigger('click')
    await flushPromises()

    expect(fileRequests).toEqual([expect.objectContaining({ url: 'api/v1/files/wb-1', params: { disposition: 'download' } })])
  })

  it('reads Change proposed in words while an open set changes the workbook, and leaves the change itself to the draft', async () => {
    await mountChip(PROPOSED)

    const state = get('workbook-chip-state')
    expect(state.text()).toBe('Change proposed')
    expect(state.classes()).toContain('workbook-chip__state--proposed')
    expect(find('workbook-chip-cells').exists()).toBe(false)
  })

  it('shows the readable name it is given, with the full name as its title and on its download', async () => {
    const name = 'Example spread-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5.xlsx'
    await mountChip()
    await wrapper!.setProps({ name, shownName: 'Example spread.xlsx' })

    expect(get('workbook-chip-name').text()).toBe('Example spread.xlsx')
    expect(get('workbook-chip-name').attributes('title')).toBe(name)
    expect(get('workbook-chip-download').attributes('aria-label')).toContain(name)
  })

  it('offers History from two versions: newest first, Current on the newest, Restore on each earlier one', async () => {
    versions = TWO
    await mountChip()
    expect(get('workbook-chip-state').text()).toBe('Version 3')
    const history = get('workbook-chip-history')
    expect(history.attributes('aria-haspopup')).toBe('dialog')

    await history.trigger('click')
    await flushPromises()

    const dialog = inDialog('workbook-history')!
    expect(dialog.querySelector('h2')?.textContent?.trim()).toBe('Versions of Example spread.xlsx')
    expect(inDialog('workbook-history-description')?.textContent).toContain('Each accepted change stores a new file that points to the one it replaces.')
    expect(document.activeElement).toBe(inDialog('workbook-history-description'))
    const titles = [...dialog.querySelectorAll('h3')].map(title => title.textContent?.trim())
    expect(titles).toEqual(['Version 3 · Version 1 restored', 'Version 2 · Accepted from Inia: “Use 120 for revenue”', 'Version 1 · Made by the report'])
    expect(inDialog('workbook-version-3')?.querySelector('[data-testid="workbook-version-current"]')?.textContent?.trim()).toBe('Current')
    expect(inDialog('workbook-version-restore-3')).toBeNull()
    expect(inDialog('workbook-version-restore-2')?.getAttribute('aria-label')).toBe('Restore version 2 of Example spread.xlsx')
    expect(inDialog('workbook-version-2')?.querySelector('[data-testid="workbook-version-cells"]')?.textContent).toContain('Inputs, B7: 100 to 120')
  })

  it('shows in History a formula a version changed, when a number replaced it, and one value where both read the same', async () => {
    versions = [
      version(2, {
        kind: 'accept',
        current: true,
        cells: [
          { cell: 'Spread!D12', oldValue: '412618', newValue: '412700', oldFormula: 'SUM(D4:D11)', newFormula: null },
          { cell: 'Spread!D13', oldValue: '5', newValue: '5', oldFormula: 'A1+A2', newFormula: 'A1+A3' },
          { cell: 'Spread!D14', oldValue: '1', newValue: '2', oldFormula: null, newFormula: 'A1+A4' },
          { cell: 'Spread!D15', oldValue: '1', newValue: '2', oldFormula: null, newFormula: null },
          { cell: 'Spread!D16', oldValue: '0.18412', newValue: '0.18444', oldShown: '18.4%', newShown: '18.4%' },
        ],
      }),
      version(1),
    ]
    await mountChip()
    await get('workbook-chip-history').trigger('click')
    await flushPromises()

    expect([...inDialog('workbook-version-cells')!.querySelectorAll('li')].map(row => row.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Spread, D12: 412618 to 412700 Formula replaced by a number. It was =SUM(D4:D11)',
      'Spread, D13: 5 Formula: =A1+A2 to =A1+A3',
      'Spread, D14: 1 to 2 Formula added: =A1+A4',
      'Spread, D15: 1 to 2',
      'Spread, D16: 18.4% (0.1841 to 0.1844)',
    ])
  })

  it('restores an earlier version only from its confirm button, with the version seen as current, and reads the report again', async () => {
    versions = TWO
    await mountChip()
    queryClient.setQueryData([WORKFLOW_REPORT_QUERY_KEYS.reports, 'exec-1'], {})
    queryClient.setQueryData([WORKFLOW_REPORT_QUERY_KEYS.conversation, 'exec-1', 'conv-1'], {})
    await get('workbook-chip-history').trigger('click')
    await flushPromises()

    inDialog('workbook-version-restore-1')!.click()
    await flushPromises()
    expect(document.activeElement).toBe(inDialog('workbook-version-cancel'))
    inDialog('workbook-version-cancel')!.click()
    await flushPromises()
    expect(document.activeElement).toBe(inDialog('workbook-version-restore-1'))
    expect(reportRequests.filter(request => request.method === 'POST')).toEqual([])

    inDialog('workbook-version-restore-1')!.click()
    await flushPromises()
    expect(inDialog('workbook-version-confirm-restore')?.textContent?.trim()).toBe('Yes, restore version 1')
    inDialog('workbook-version-confirm-restore')!.click()
    await flushPromises()

    expect(reportRequests.filter(request => request.method === 'POST')).toEqual([
      expect.objectContaining({ url: 'api/v1/workflow-reports/exec-1/workbooks/wb-3/versions/1/restore', body: { currentVersion: 3 } }),
    ])
    expect(queryClient.getQueryState([WORKFLOW_REPORT_QUERY_KEYS.reports, 'exec-1'])?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState([WORKFLOW_REPORT_QUERY_KEYS.conversation, 'exec-1', 'conv-1'])?.isInvalidated).toBe(true)
    expect(inDialog('workbook-history-status')?.textContent).toBe('Version 1 is in use again, stored as a new version.')
  })

  it('keeps History open through a restore that changes the file in use, announces it and focuses the newest version', async () => {
    versions = TWO.slice(1).map((row, index) => ({ ...row, current: index === 0 }))
    onRestore = () => {
      versions = [version(3, { kind: 'restore', by: 'Analyst', restoredVersion: 1, fileId: 'wb-1', current: true }), ...versions.map(row => ({ ...row, current: false }))]
      return { status: 204 }
    }
    await mountChip(null, 'wb-1')
    await wrapper!.setProps({ fileId: 'wb-2' })
    await flushPromises()
    await get('workbook-chip-history').trigger('click')
    await flushPromises()

    inDialog('workbook-version-restore-1')!.click()
    await flushPromises()
    inDialog('workbook-version-confirm-restore')!.click()
    await flushPromises()
    await wrapper!.setProps({ fileId: 'wb-1' })
    await flushPromises()

    expect(reportRequests.filter(request => request.method === 'GET').every(request => request.url.endsWith('/workbooks/wb-1/versions'))).toBe(true)
    expect(reportRequests.filter(request => request.method === 'POST')).toEqual([
      expect.objectContaining({ url: 'api/v1/workflow-reports/exec-1/workbooks/wb-2/versions/1/restore', body: { currentVersion: 2 } }),
    ])
    expect(inDialog('workbook-history')).not.toBeNull()
    expect(inDialog('workbook-history-status')?.textContent).toBe('Version 1 is in use again, stored as a new version.')
    const newest = inDialog('workbook-version-3')?.querySelector('[data-version-heading]')
    expect(document.activeElement).toBe(newest)
    expect(get('workbook-chip-state').text()).toBe('Version 3')
  })

  it('offers History while a change is proposed to a workbook with two versions', async () => {
    versions = TWO
    await mountChip(PROPOSED)

    expect(get('workbook-chip-history').exists()).toBe(true)
  })

  it('names the cells of a version by row and column, with the values the cells show, when the platform sends them', async () => {
    versions = [
      version(2, {
        kind: 'accept',
        current: true,
        cells: [{ cell: 'Inputs!B7', oldValue: '0.02', newValue: '0.1', oldShown: '2%', newShown: '10%', row: 'Revenue growth', column: 'FY2027' }],
      }),
      version(1),
    ]
    await mountChip()
    await get('workbook-chip-history').trigger('click')
    await flushPromises()

    expect(inDialog('workbook-version-cells')!.textContent?.replace(/\s+/g, ' ').trim()).toContain('Revenue growth, FY2027 (Inputs, B7): 2% to 10%')
  })

  it('shows the refusal when the workbook changed since its versions opened', async () => {
    versions = TWO
    const refusal = 'The workbook changed after you opened its versions, so nothing was restored. Open its versions again, then restore if you still want to.'
    onRestore = () => ({ status: 409, data: { title: refusal, status: 409 } })
    await mountChip()
    await get('workbook-chip-history').trigger('click')
    await flushPromises()

    inDialog('workbook-version-restore-2')!.click()
    await flushPromises()
    inDialog('workbook-version-confirm-restore')!.click()
    await flushPromises()

    expect(inDialog('workbook-history-problem')?.textContent).toBe(refusal)
    expect(inDialog('workbook-history-problem')?.getAttribute('role')).toBe('alert')
  })
})
