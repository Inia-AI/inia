import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { answerService } from '@/test/helpers/answerService'
import { EN } from '@/assets/locales/en'
import type { WorkflowExecutionDocument } from '@/api/workflowReports/schema'
import WorkflowCredits from './WorkflowCredits.vue'

const i18n = createI18n({
  legacy: false,
  locale: 'en',
  messages: { en: EN },
  missingWarn: false,
  fallbackWarn: false,
})

const DOCUMENTS = EN.page.workflowDetails.documents

const sourcePdf = (overrides: Partial<WorkflowExecutionDocument> = {}): WorkflowExecutionDocument => ({
  fileId: 'fSource',
  name: 'Annual_Report_2025',
  extension: '.pdf',
  documentClass: 'annual_report',
  documentClassDisplayName: 'Annual Report',
  sizeBytes: 12345,
  shouldBeDisplayedInOutput: true,
  isOutputDocument: false,
  ...overrides,
})

const generatedDocx = (overrides: Partial<WorkflowExecutionDocument> = {}): WorkflowExecutionDocument => ({
  fileId: 'fGenerated',
  name: 'Credit_Memo',
  extension: '.docx',
  documentClass: 'credit_memo',
  documentClassDisplayName: 'Credit Memo',
  sizeBytes: 4096,
  shouldBeDisplayedInOutput: true,
  isOutputDocument: true,
  ...overrides,
})

const droppedPng = (overrides: Partial<WorkflowExecutionDocument> = {}): WorkflowExecutionDocument => ({
  fileId: 'fDropped',
  name: 'holiday-photo',
  extension: '.png',
  documentClass: '',
  sizeBytes: 2048,
  isOutputDocument: false,
  excludedAt: '2026-09-22T10:00:00Z',
  exclusionReason: 'NotExpectedDocument',
  ...overrides,
})

let wrapper: VueWrapper | null = null

const mountCredits = async (executionData: Record<string, unknown>) => {
  wrapper = mount(WorkflowCredits, {
    attachTo: document.body,
    props: {
      users: { value: [] },
      executionData: { counterpartyName: 'Acme Corp', analystName: 'jdoe', ...executionData },
    },
    global: { plugins: [i18n, [VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }) }]] },
  })
  await flushPromises()
  return wrapper
}

const openSection = async (section: string) => {
  await wrapper!.get(`[data-testid="documents-trigger-${section}"] button`).trigger('click')
  await flushPromises()
}

const textOf = (ids: string | null) =>
  (ids ?? '')
    .split(/\s+/)
    .filter(Boolean)
    .map(id => document.getElementById(id)?.textContent?.trim() ?? `<missing #${id}>`)
    .join(' ')

const accessibleName = (element: Element) => element.getAttribute('aria-label')

const accessibleDescription = (element: Element) => textOf(element.getAttribute('aria-describedby'))

const rowButton = (fileId: string) => document.querySelector<HTMLElement>(`[data-testid="document-row-${fileId}"]`)!
const downloadButton = (fileId: string) =>
  document.querySelector<HTMLElement>(`[data-testid="document-download-${fileId}"]`)!

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

describe('WorkflowCredits document rows for assistive technology', () => {
  it('makes a source PDF row a native button named for its preview by the class and file name it shows', async () => {
    await mountCredits({ workflowExecutionDocuments: [sourcePdf()] })
    await openSection('source')

    const row = rowButton('fSource')
    expect(row.tagName).toBe('BUTTON')
    expect(row.getAttribute('type')).toBe('button')
    expect(accessibleName(row)).toBe('Preview Annual Report Annual_Report_2025.pdf')
    expect(row.hasAttribute('aria-describedby')).toBe(false)
  })

  it('names a generated row that is not a PDF for its download', async () => {
    await mountCredits({ workflowExecutionDocuments: [generatedDocx()] })

    expect(accessibleName(rowButton('fGenerated'))).toBe('Download Credit Memo Credit_Memo.docx')
  })

  it('describes a document the run did not use with the reason it was not used', async () => {
    await mountCredits({ excludedDocuments: [droppedPng()] })

    const row = rowButton('fDropped')
    expect(accessibleName(row)).toBe('Download holiday-photo.png')
    expect(accessibleDescription(row)).toBe(DOCUMENTS.exclusionReasons.NotExpectedDocument)
  })

  it('describes a source document that is hidden from the report as hidden', async () => {
    await mountCredits({ workflowExecutionDocuments: [sourcePdf({ shouldBeDisplayedInOutput: false })] })
    await openSection('source')

    expect(accessibleDescription(rowButton('fSource'))).toBe(DOCUMENTS.hiddenFromOutput)
  })

  it('puts the Download button beside the row button, not inside it, named for its file', async () => {
    await mountCredits({ workflowExecutionDocuments: [sourcePdf()] })
    await openSection('source')

    const row = rowButton('fSource')
    const download = downloadButton('fSource')
    expect(row.contains(download)).toBe(false)
    expect(row.querySelector('button, [role="button"], a, [tabindex]')).toBeNull()
    expect(row.closest('[role="button"]')).toBeNull()
    expect(download.getAttribute('type')).toBe('button')
    expect(download.getAttribute('aria-label')).toBe('Download Annual_Report_2025.pdf')
  })

  it('leaves no document row that is a scripted button', async () => {
    await mountCredits({
      workflowExecutionDocuments: [sourcePdf(), generatedDocx()],
      excludedDocuments: [droppedPng()],
    })
    await openSection('source')

    expect(document.querySelectorAll('li[role="button"], li[tabindex]')).toHaveLength(0)
    expect(document.querySelectorAll('[data-testid^="document-row-"]')).toHaveLength(3)
  })

  it('previews a PDF from its row button and downloads it from its Download button', async () => {
    const credits = await mountCredits({ workflowExecutionDocuments: [sourcePdf()] })
    await openSection('source')

    rowButton('fSource').click()
    downloadButton('fSource').click()
    await flushPromises()

    expect(credits.emitted('preview')).toHaveLength(1)
    expect(credits.emitted('download')).toHaveLength(1)
  })

  it('shows a deleted source document by its name as deleted, with nothing to open or download', async () => {
    await mountCredits({ workflowExecutionDocuments: [sourcePdf({ isDeleted: true })] })
    await openSection('source')

    const row = document.querySelector<HTMLElement>('[data-testid="document-deleted-fSource"]')!
    expect(row.textContent).toContain('Annual_Report_2025.pdf')
    expect(row.textContent).toContain(DOCUMENTS.deleted)
    expect(row.querySelector('button')).toBeNull()
    expect(rowButton('fSource')).toBeNull()
    expect(downloadButton('fSource')).toBeNull()
  })
})

describe('WorkflowCredits generated workbook that was edited', () => {
  const NAME = 'Credit_Model-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5'
  const workbook = (overrides: Partial<WorkflowExecutionDocument> = {}) =>
    generatedDocx({
      fileId: 'wb-2',
      name: NAME,
      extension: '.xlsx',
      documentClassDisplayName: 'Credit Model',
      workbookVersion: 2,
      workbookVersions: [{ number: 1, fileId: 'wb-1' }, { number: 2, fileId: 'wb-2' }],
      ...overrides,
    })
  const inPage = (testId: string) => document.querySelector<HTMLElement>(`[data-testid="${testId}"]`)

  it('says which version is listed, under a readable name with the full name as its title', async () => {
    await mountCredits({ id: 'exec-1', workflowExecutionDocuments: [workbook()] })

    expect(inPage('document-version-wb-2')?.textContent).toBe('Version 2, edited')
    expect(accessibleDescription(rowButton('wb-2'))).toBe('Version 2, edited')
    const name = document.querySelector('.meta-doc-name')!
    expect(name.textContent).toBe('Credit_Model.xlsx')
    expect(name.getAttribute('title')).toBe(`${NAME}.xlsx`)
  })

  it('says nothing about a version, and offers nothing to see, for a workbook as the run made it', async () => {
    await mountCredits({ id: 'exec-1', workflowExecutionDocuments: [workbook({ workbookVersion: 1 }), generatedDocx()] })

    expect(document.querySelector('[data-testid^="document-version-"]')).toBeNull()
    expect(document.querySelector('[data-testid^="document-history-"]')).toBeNull()
  })

  it('opens what changed from the row, asks for the versions of the workbook, and gives focus back', async () => {
    const requests = answerService(API.WorkflowReports.service.instance, () => ({
      status: 200,
      data: [
        { number: 2, kind: 'accept', by: 'Analyst', at: '2026-12-09T10:02:00Z', fileId: 'wb-2', wordFileId: null, request: 'Use 120', explanation: null, restoredVersion: null, cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120', row: 'Revenue' }], current: true },
        { number: 1, kind: 'original', by: null, at: '2026-12-09T09:00:00Z', fileId: 'wb-1', wordFileId: null, request: null, explanation: null, restoredVersion: null, cells: [], current: false },
      ],
    }))
    await mountCredits({ id: 'exec-1', workflowExecutionDocuments: [workbook()] })
    const see = inPage('document-history-wb-2')!
    expect(see.textContent?.trim()).toBe('See what changed')
    expect(see.getAttribute('aria-label')).toBe('See what changed in Credit_Model.xlsx')
    expect(requests).toEqual([])

    see.click()
    await flushPromises()

    expect(requests.map(request => request.url)).toEqual(['api/v1/workflow-reports/exec-1/workbooks/wb-1/versions'])
    expect(inPage('workbook-history')?.textContent).toContain('Revenue (Inputs, B7): 100 to 120')

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    await flushPromises()
    await flushPromises()

    expect(inPage('workbook-history')).toBeNull()
    expect(document.activeElement).toBe(see)
  })
})
