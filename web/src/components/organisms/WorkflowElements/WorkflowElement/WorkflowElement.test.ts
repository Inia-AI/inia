import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { defineComponent, reactive } from 'vue'
import { createI18n } from 'vue-i18n'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { EN } from '@/assets/locales/en'
import WorkflowElement from './WorkflowElement.vue'
import { PARAGRAPH_EDITS_KEY, type ParagraphEdit } from '@/lib/paragraphEdits'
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

  const HistoryStub = defineComponent({
    name: 'ParagraphHistoryDialog',
    props: ['open', 'place', 'paragraphId', 'baseSha256'],
    emits: ['closed', 'update:open'],
    template: '<div v-if="open" data-testid="history-stub"></div>',
  })

  const mountFor = async (capabilities: readonly string[]) => {
    answerCapabilities(capabilities)
    const wrapper = mount(WorkflowElement, {
      props: {
        sectionId: 's1',
        sectionTitle: 'Capital Adequacy',
        executionId: 'run-1',
        element: { id: 'p1', content: '<p>Revenue grew.</p>', replacementTag: 'summary', baseSha256: 'base-1' },
      },
      global: {
        plugins: [i18n, [VueQueryPlugin, { queryClient: new QueryClient() }]],
        stubs: { AiPanel: true, TiptapEditor: true, DynamicChartRenderer: true, ParagraphHistoryDialog: HistoryStub },
      },
      attachTo: document.body,
    })
    await flushPromises()
    return wrapper
  }

  const stripLabels = (wrapper: Awaited<ReturnType<typeof mountFor>>) =>
    wrapper.findAll('button.ai-trace-button, button.element-action').map(button => button.attributes('aria-label'))

  it('offers Edit, Copy and Remove paragraph and no Explore Analysis where the organization has Inia', async () => {
    const wrapper = await mountFor(WITH_INIA)

    expect(stripLabels(wrapper)).toEqual(['Edit paragraph', 'Copy paragraph', 'History of Capital Adequacy', 'Remove paragraph'])
    expect(wrapper.findComponent({ name: 'AiPanel' }).exists()).toBe(false)
    wrapper.unmount()
  })

  it('offers Explore Analysis before the other actions, and opens the panel with it, where the organization can explore and refine', async () => {
    const wrapper = await mountFor(EVERY_CAPABILITY)

    expect(stripLabels(wrapper)).toEqual(['Explore Analysis', 'Edit paragraph', 'Copy paragraph', 'History of Capital Adequacy', 'Remove paragraph'])
    await wrapper.get('button[aria-label="Explore Analysis"]').trigger('click')
    expect(wrapper.findComponent({ name: 'AiPanel' }).props('isOpen')).toBe(true)
    wrapper.unmount()
  })

  it('opens History for the paragraph, and gives focus back to History when it closes', async () => {
    const wrapper = await mountFor(WITH_INIA)
    const history = wrapper.get('button[aria-label="History of Capital Adequacy"]')

    await history.trigger('click')
    const dialog = wrapper.findComponent(HistoryStub)
    expect(dialog.props()).toMatchObject({ open: true, place: 'Capital Adequacy', paragraphId: 'p1', baseSha256: 'base-1' })
    expect(history.attributes('aria-expanded')).toBe('true')

    dialog.vm.$emit('update:open', false)
    dialog.vm.$emit('closed')
    await flushPromises()

    expect(document.activeElement).toBe(history.element)
    wrapper.unmount()
  })
})

describe('WorkflowElement kept edits', () => {
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false, fallbackWarn: false })
  const FIELDS = [
    { field: 'heading', label: 'Heading text', edit: 'Edit heading', cleared: { subtitle: '' }, value: 'Net revenue' },
    { field: 'body', label: 'Paragraph text', edit: 'Edit paragraph', cleared: { content: null }, value: '<p>Typed for minutes.</p>' },
  ]

  it.each(FIELDS)('keeps the $field editor and its text when a colleague clears that $field, and lets it go on Cancel with focus in the paragraph', async ({ label, edit, cleared, value }) => {
    const edits = reactive(new Map<string, ParagraphEdit>())
    const element = { id: 'p1', subtitle: 'Revenue', content: '<p>Revenue grew.</p>', baseSha256: 'base-1' }
    const TiptapStub = defineComponent({ name: 'TiptapEditor', props: ['modelValue', 'label'], template: '<textarea :aria-label="label" :value="modelValue" />' })
    const wrapper = mount(WorkflowElement, {
      props: { sectionId: 's1', executionId: 'run-1', element },
      global: {
        plugins: [i18n, [VueQueryPlugin, { queryClient: new QueryClient() }]],
        stubs: { AiPanel: true, TiptapEditor: TiptapStub, DynamicChartRenderer: true },
        provide: { [PARAGRAPH_EDITS_KEY as symbol]: edits },
      },
      attachTo: document.body,
    })
    ;(wrapper.get(`button[aria-label="${edit}"]`).element as HTMLButtonElement).click()
    await flushPromises()
    ;[...edits.values()][0]!.text = value

    await wrapper.setProps({ element: { ...element, ...cleared } })
    await flushPromises()

    expect((wrapper.get(`[aria-label="${label}"]`).element as HTMLInputElement).value).toBe(value)
    const cancel = wrapper.findAll('button').find(button => button.text() === 'Cancel')!.element
    cancel.focus()
    cancel.click()
    await flushPromises()
    expect(wrapper.find(`[aria-label="${label}"]`).exists()).toBe(false)
    expect(document.activeElement).toBe(wrapper.element)
    wrapper.unmount()
  })
})
