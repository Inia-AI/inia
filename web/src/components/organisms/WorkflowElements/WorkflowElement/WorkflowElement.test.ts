import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { EN } from '@/assets/locales/en'
import WorkflowElement from './WorkflowElement.vue'
import { answerCapabilities, EVERY_CAPABILITY, resetCapabilities, WITH_INIA } from '@/test/helpers/capabilities'

describe('WorkflowElement actions', () => {
  it('gives the heading its own edit action, apart from the paragraph edit', () => {
    const wrapper = mount(WorkflowElement, {
      props: {
        sectionId: 's1',
        executionId: 'e1',
        element: { id: 'p1', subtitle: 'Revenue', content: 'Revenue grew.' },
      },
      global: { stubs: { WorkflowContent: true, DynamicChartRenderer: true } },
    })

    const [heading, paragraph] = wrapper.findAllComponents({ name: 'WorkflowContent' })
    expect(heading!.props('actions')).toEqual(['editHeading'])
    expect(paragraph!.props('actions')).toContain('edit')
    expect(paragraph!.props('actions')).not.toContain('editHeading')
  })
})

describe('WorkflowElement paragraph strip and Inia', () => {
  afterEach(resetCapabilities)

  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false, fallbackWarn: false })

  const mountFor = async (capabilities: readonly string[]) => {
    answerCapabilities(capabilities)
    const wrapper = mount(WorkflowElement, {
      props: {
        sectionId: 's1',
        executionId: 'run-1',
        element: { id: 'p1', content: '<p>Revenue grew.</p>', replacementTag: 'summary' },
      },
      global: {
        plugins: [i18n, [VueQueryPlugin, { queryClient: new QueryClient() }]],
        stubs: { AiPanel: true, TiptapEditor: true, DynamicChartRenderer: true },
      },
    })
    await flushPromises()
    return wrapper
  }

  const stripLabels = (wrapper: Awaited<ReturnType<typeof mountFor>>) =>
    wrapper.findAll('button.ai-trace-button, button.element-action').map(button => button.attributes('aria-label'))

  it('offers Edit, Copy and Remove paragraph and no Explore Analysis where the organization has Inia', async () => {
    const wrapper = await mountFor(WITH_INIA)

    expect(stripLabels(wrapper)).toEqual(['Edit paragraph', 'Copy paragraph', 'Remove paragraph'])
    expect(wrapper.findComponent({ name: 'AiPanel' }).exists()).toBe(false)
  })

  it('offers Explore Analysis before the other actions, and opens the panel with it, where the organization can explore and refine', async () => {
    const wrapper = await mountFor(EVERY_CAPABILITY)

    expect(stripLabels(wrapper)).toEqual(['Explore Analysis', 'Edit paragraph', 'Copy paragraph', 'Remove paragraph'])
    await wrapper.get('button[aria-label="Explore Analysis"]').trigger('click')
    expect(wrapper.findComponent({ name: 'AiPanel' }).props('isOpen')).toBe(true)
  })
})
