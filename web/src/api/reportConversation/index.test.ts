import { describe, expect, it } from 'vitest'
import { defineComponent } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { WORKFLOW_REPORT_QUERY_KEYS } from '../workflowReports'
import { answerService } from '@/test/helpers/answerService'
import type { ReportProposalSet } from './schema'
import ReportConversation, { type SetDecision } from './index'

const SET: ReportProposalSet = { id: 'set-1', state: 'open', version: 'v1', summary: '1 workbook', items: [] }

const decideWith = (queryClient: QueryClient) => {
  const conversations = new ReportConversation()
  const sent = answerService(conversations.service.instance, () => ({ status: 204 }))
  let decide: ((variables: { decision: SetDecision; set: ReportProposalSet; confirmed?: boolean }) => Promise<unknown>) | undefined
  mount(
    defineComponent({
      setup() {
        decide = conversations.useDecideSet('exec-1').mutateAsync
        return () => null
      },
    }),
    { global: { plugins: [[VueQueryPlugin, { queryClient }]] } },
  )
  return { sent, decide: decide! }
}

const seeded = () => {
  const queryClient = new QueryClient()
  const keys = {
    report: [WORKFLOW_REPORT_QUERY_KEYS.reports, 'exec-1'],
    sections: [WORKFLOW_REPORT_QUERY_KEYS.sections, 'exec-1'],
    versions: [WORKFLOW_REPORT_QUERY_KEYS.workbookVersions, 'exec-1', 'wb-1'],
    otherReport: [WORKFLOW_REPORT_QUERY_KEYS.reports, 'exec-2'],
  }
  Object.values(keys).forEach(key => queryClient.setQueryData(key, {}))
  return { queryClient, keys }
}

describe('ReportConversation.useDecideSet', () => {
  it.each<SetDecision>(['accept', 'restore'])('reads the report, its sections and its workbook versions again after %s, so Continue takes the current workbook', async decision => {
    const { queryClient, keys } = seeded()
    const { decide } = decideWith(queryClient)

    await decide({ decision, set: SET })
    await flushPromises()

    expect(queryClient.getQueryState(keys.report)?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(keys.sections)?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(keys.versions)?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(keys.otherReport)?.isInvalidated).toBe(false)
  })

  it('sends the confirmation of a headline warning with Accept', async () => {
    const { queryClient } = seeded()
    const { sent, decide } = decideWith(queryClient)

    await decide({ decision: 'accept', set: SET, confirmed: true })

    expect(sent).toEqual([expect.objectContaining({ method: 'POST', url: 'api/v1/workflow-reports/exec-1/proposal-sets/set-1/accept', body: { version: 'v1', confirmed: true } })])
  })
})
