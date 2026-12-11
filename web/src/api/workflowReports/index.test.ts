import { describe, expect, it, vi } from 'vitest'
import { defineComponent } from 'vue'
import { mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import WorkflowReports, { WORKFLOW_REPORT_QUERY_KEYS } from './index'

describe('WorkflowReports.useRestoreParagraphVersion', () => {
  it('posts the restore and makes the report sections and the paragraph history read again', async () => {
    const queryClient = new QueryClient()
    const versionsKey = [WORKFLOW_REPORT_QUERY_KEYS.paragraphVersions, 'exec-1', 'p1']
    const sectionsKey = [WORKFLOW_REPORT_QUERY_KEYS.sections, 'exec-1']
    const otherParagraphKey = [WORKFLOW_REPORT_QUERY_KEYS.paragraphVersions, 'exec-1', 'p2']
    queryClient.setQueryData(versionsKey, [])
    queryClient.setQueryData(sectionsKey, [])
    queryClient.setQueryData(otherParagraphKey, [])
    const reports = new WorkflowReports()
    const post = vi.fn().mockResolvedValue({ data: undefined })
    ;(reports.service as unknown as { instance: unknown }).instance = { post }
    let restore: ((variables: { id: string; paragraphId: string; number: number; baseSha256?: string }) => Promise<unknown>) | undefined
    mount(
      defineComponent({
        setup() {
          restore = reports.useRestoreParagraphVersion().mutateAsync
          return () => null
        },
      }),
      { global: { plugins: [[VueQueryPlugin, { queryClient }]] } },
    )

    await restore!({ id: 'exec-1', paragraphId: 'p1', number: 1, baseSha256: 'base-1' })

    expect(post).toHaveBeenCalledWith('api/v1/workflow-reports/exec-1/paragraphs/p1/versions/1/restore', { baseSha256: 'base-1' })
    expect(queryClient.getQueryState(versionsKey)?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(sectionsKey)?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(otherParagraphKey)?.isInvalidated).toBe(false)
  })
})
