import { beforeEach, describe, expect, it, vi } from 'vitest'
import Service from './service'

describe('WorkflowReportsService.exportWorkflowReport', () => {
  let service: Service
  let getSpy: ReturnType<typeof vi.fn>

  beforeEach(() => {
    service = new Service({ base: 'http://test', withCredentials: false })
    getSpy = vi.fn()
    ;(service as unknown as { instance: { get: typeof getSpy } }).instance = { get: getSpy }
  })

  it.each([
    ['word', 'Credit Review - 2026-10-20.docx'],
    ['markdown', 'Credit Review - 2026-10-20.md'],
  ] as const)('GETs the %s export as a blob under the server-sent filename', async (format, filename) => {
    const blob = new Blob(['report'])
    getSpy.mockResolvedValue({
      data: blob,
      headers: { 'content-disposition': `attachment; filename="${filename}"` },
    })

    const result = await service.exportWorkflowReport('exec-1', format)

    expect(getSpy).toHaveBeenCalledWith(`api/v1/workflow-reports/exec-1/export/${format}`, {
      responseType: 'blob',
    })
    expect(result).toEqual({ blob, filename })
  })
})

describe('WorkflowReportsService paragraph writes', () => {
  let service: Service
  let putSpy: ReturnType<typeof vi.fn>
  let deleteSpy: ReturnType<typeof vi.fn>

  beforeEach(() => {
    service = new Service({ base: 'http://test', withCredentials: false })
    putSpy = vi.fn().mockResolvedValue({ data: undefined })
    deleteSpy = vi.fn().mockResolvedValue({ data: undefined })
    ;(service as unknown as { instance: unknown }).instance = { put: putSpy, delete: deleteSpy }
  })

  it('sends the base with a paragraph save', async () => {
    await service.updateReportParagraph('exec-1', 'p1', { content: 'Revenue grew', baseSha256: 'base-1' })

    expect(putSpy).toHaveBeenCalledWith('api/v1/workflow-reports/exec-1/paragraphs/p1', {
      content: 'Revenue grew',
      baseSha256: 'base-1',
    })
  })

  it('sends the base with a paragraph remove', async () => {
    await service.deleteReportParagraph('exec-1', 'p1', 'base-1')

    expect(deleteSpy).toHaveBeenCalledWith('api/v1/workflow-reports/exec-1/paragraphs/p1', {
      params: { baseSha256: 'base-1' },
    })
  })
})

describe('WorkflowReportsService paragraph history', () => {
  let service: Service
  let getSpy: ReturnType<typeof vi.fn>
  let postSpy: ReturnType<typeof vi.fn>

  beforeEach(() => {
    service = new Service({ base: 'http://test', withCredentials: false })
    getSpy = vi.fn().mockResolvedValue({ data: [] })
    postSpy = vi.fn().mockResolvedValue({ data: undefined })
    ;(service as unknown as { instance: unknown }).instance = { get: getSpy, post: postSpy }
  })

  it('reads the versions of a paragraph', async () => {
    await service.getParagraphVersions('exec-1', 'p1')

    expect(getSpy).toHaveBeenCalledWith('api/v1/workflow-reports/exec-1/paragraphs/p1/versions')
  })

  it('restores a version with the base the analyst saw', async () => {
    await service.restoreParagraphVersion('exec-1', 'p1', 2, 'base-1')

    expect(postSpy).toHaveBeenCalledWith('api/v1/workflow-reports/exec-1/paragraphs/p1/versions/2/restore', { baseSha256: 'base-1' })
  })
})
