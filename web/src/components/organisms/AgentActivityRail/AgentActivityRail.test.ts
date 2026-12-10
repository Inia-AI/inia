import { beforeEach, describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import { WorkflowState } from '@/enums'
import { clearSignIn } from '@/lib/utils'
import useAgentActivityStore from '@/store/agentActivity'
import { answerService } from '@/test/helpers/answerService'
import AgentActivityRail from './AgentActivityRail.vue'

const RUNNING_REPORT = {
  id: 'exec-1',
  title: 'Part 1 - Corporates',
  workflowState: WorkflowState.Running,
  agentActivity: [{ blockId: 'block-1', blockName: 'Income Statement (AGT)', round: 1, settled: false, activity: null }],
}

const followRunningReport = async () => {
  answerService(API.WorkflowReports.service.instance, request =>
    request.url.endsWith('workflow-reports') ? { status: 200, data: { value: [RUNNING_REPORT], '@odata.count': 1 } } : { status: 200, data: RUNNING_REPORT },
  )
  const rail = mount(AgentActivityRail, {
    attachTo: document.body,
    global: {
      plugins: [[VueQueryPlugin, { queryClient: new QueryClient() }], createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })],
      stubs: { teleport: true, IniaIcon: true },
    },
  })
  await flushPromises()
  const store = useAgentActivityStore()
  expect(store.railEntries.map(entry => entry.executionId)).toEqual(['exec-1'])
  return { rail, store }
}

describe('AgentActivityRail', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('forgets the agents it followed once the sign-in ends, so the next account signed in on this tab never sees them', async () => {
    const { rail, store } = await followRunningReport()

    clearSignIn()

    expect(store.railEntries).toEqual([])
    expect(store.classicActivityOf('exec-1')).toBeNull()
    rail.unmount()
  })

  it('keeps them while the signed-in user opens a page that needs no sign-in, such as Cookies', async () => {
    const { rail, store } = await followRunningReport()

    rail.unmount()

    expect(store.railEntries.map(entry => entry.executionId)).toEqual(['exec-1'])
  })
})
