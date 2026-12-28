import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick, reactive, ref } from 'vue'
import { BASE_AFTER_SAVE_KEY, isEditChanged, PARAGRAPH_EDITS_KEY, type ParagraphEdit } from '@/lib/paragraphEdits'
import { OPEN_INIA_KEY, type IniaEntry } from '@/lib/iniaWorkspace'
import { INIA_REVIEW_KEY, type IniaReview, type ParagraphChange } from '@/lib/proposalSets'
import type { ChangeView } from '@/lib/proposalChanges'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import WorkflowContent from './WorkflowContent.vue'
import { OPEN_REPORT_FEEDBACK_KEY } from '@/components/organisms/ReportFeedback/injectionKeys'
import bankStatementCards from '@/components/organisms/TiptapEditor/fixtures/bankStatementCards.html?raw'
import type { Citation } from '@/api/workflows/schema'
import type { Editor } from '@tiptap/vue-3'
import { replaceWords } from '@/test/helpers/tiptapEditor'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { answerCapabilities, answerTenants, EVERY_CAPABILITY, resetCapabilities, WITH_INIA } from '@/test/helpers/capabilities'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false, fallbackWarn: false })
const queries = () => [VueQueryPlugin, { queryClient: new QueryClient() }] as const

beforeEach(() => {
  answerTenants(EVERY_CAPABILITY)
})

afterEach(resetCapabilities)

describe('WorkflowContent selection popup and the open workspace', () => {
  afterEach(() => {
    resetCapabilities()
    document.body.innerHTML = ''
  })

  it('hides the popup when the workspace opens another way, such as from the shortcut', async () => {
    answerCapabilities(WITH_INIA)
    const isOpen = ref(false)
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: '<p>Revenue was 12m</p>' },
      global: {
        plugins: [i18n, queries()],
        stubs: { AiPanel: true, TiptapEditor: true },
        provide: { [OPEN_INIA_KEY as symbol]: { canOpen: ref(true), isOpen, open: vi.fn() } satisfies IniaEntry },
      },
      attachTo: document.body,
    })
    await flushPromises()
    const range = document.createRange()
    range.selectNodeContents(wrapper.get('.workflow-content-text').element)
    range.getBoundingClientRect = () => ({ top: 100, left: 10, width: 50 }) as DOMRect
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)
    document.dispatchEvent(new MouseEvent('mouseup'))
    await nextTick()
    const popup = () => document.querySelector('.selection-explore-button')
    expect(popup()).not.toBeNull()

    isOpen.value = true
    await nextTick()

    expect(popup()).toBeNull()
    wrapper.unmount()
  })
})

describe('WorkflowContent applied refinement', () => {
  it('shows a refined text saved without edits without its scripts or event handlers, and saves it without them', async () => {
    const refined = '<p>Refined</p><img src=x onerror=alert(1)><script>alert(1)</script>'
    const onSave = vi.fn().mockResolvedValue(undefined)
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: '<p>Original</p>', onSave },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
    })

    await flushPromises()
    wrapper.findComponent({ name: 'AiPanel' }).vm.$emit('accept', refined)
    await nextTick()
    await wrapper.findAll('button').find(button => button.text() === 'Save')!.trigger('click')
    await flushPromises()

    const shown = wrapper.get('.workflow-content-text')
    expect(shown.text()).toContain('Refined')
    expect(shown.find('[onerror]').exists()).toBe(false)
    expect(shown.find('script').exists()).toBe(false)
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ id: 'p1', content: '<p>Refined</p><img src="x">&lt;script&gt;alert(1)&lt;/script&gt;' })
  })

  it('puts an accepted refinement into the paragraph editor without an image from another site', async () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: '<p>Original</p>', actions: ['edit'] },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })

    await flushPromises()
    wrapper.findComponent({ name: 'AiPanel' }).vm.$emit('accept', '<p>Refined</p><img src="https://outside.example/pixel.png?revenue=12m">')
    await flushPromises()

    const editor = (wrapper.findComponent({ name: 'TiptapEditor' }).vm as unknown as { editor: Editor }).editor
    expect(editor.getText()).toContain('Refined')
    expect(editor.getHTML()).not.toContain('outside.example')
    expect(document.querySelector('img[src*="outside.example"]')).toBeNull()
    wrapper.unmount()
  })

  it('copies an applied refinement without putting its event handlers into the page', async () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: '<p>Original</p>', actions: ['copy'] },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
    })
    await flushPromises()
    wrapper.findComponent({ name: 'AiPanel' }).vm.$emit('accept', '<p>Refined</p><img src=x onerror=alert(1)>')
    await nextTick()
    await wrapper.findAll('button').find(button => button.text() === 'Save')!.trigger('click')
    Object.assign(navigator, { clipboard: { writeText: vi.fn().mockResolvedValue(undefined) } })
    const attached: string[] = []
    const appendChild = vi.spyOn(document.body, 'appendChild').mockImplementation(node => {
      attached.push((node as HTMLElement).innerHTML)
      return node
    })
    vi.spyOn(document.body, 'removeChild').mockImplementation(node => node)

    wrapper.findComponent({ name: 'WorkflowElementWrapper' }).vm.$emit('copy')
    await flushPromises()

    expect(attached.join('')).toContain('Refined')
    expect(attached.join('')).not.toContain('onerror')
    appendChild.mockRestore()
  })
})

describe('WorkflowContent editor from the keyboard', () => {
  const editors: { kind: string; actions?: string[]; useEditor: boolean; editLabel: string; fieldName: string }[] = [
    { kind: 'paragraph', actions: ['edit'], useEditor: true, editLabel: 'Edit paragraph', fieldName: 'Paragraph text' },
    { kind: 'heading', actions: ['editHeading'], useEditor: false, editLabel: 'Edit heading', fieldName: 'Heading text' },
    { kind: 'heading beside every other action', useEditor: false, editLabel: 'Edit heading', fieldName: 'Heading text' },
  ]

  const openEditor = async ({ actions, useEditor, editLabel }: (typeof editors)[number]) => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: '<p>Revenue was 12m</p>', actions, useEditor },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })
    const edit = wrapper.get(`button[aria-label="${editLabel}"]`).element as HTMLButtonElement
    edit.focus()
    edit.click()
    await flushPromises()
    return wrapper
  }

  const textField = (name: string) => document.querySelector<HTMLElement>(`[aria-label="${name}"]`)

  it.each(editors)('opens the $kind editor as a named text field with focus inside it', async editor => {
    await openEditor(editor)

    await vi.waitFor(() => expect(textField(editor.fieldName)?.contains(document.activeElement)).toBe(true))
  })

  it('offers a heading for editing as its plain text, without the markup it is shown with', async () => {
    const onSave = vi.fn().mockResolvedValue(undefined)
    const wrapper = mount(WorkflowContent, {
      props: {
        elementId: 'h1',
        workflowId: 'run-1',
        content: 'Revenue and margin',
        actions: ['editHeading'],
        useEditor: false,
        baseSha256: 'base-1',
        onSave,
      },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })

    ;(wrapper.get('button[aria-label="Edit heading"]').element as HTMLButtonElement).click()
    await flushPromises()
    expect((textField('Heading text') as HTMLInputElement).value).toBe('Revenue and margin')

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    expect(onSave).toHaveBeenCalledExactlyOnceWith({ id: 'h1', content: 'Revenue and margin', baseSha256: 'base-1' })
  })

  it('offers a cited heading as its words, without the passage its citation carries', async () => {
    const content =
      'Revenue of <fact>12m<fact_source label="Annual report" page-id="p-3"><cited-text>Revenue 12,000,000</cited-text></fact_source></fact>'
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'h1', workflowId: 'run-1', content, actions: ['editHeading'], useEditor: false },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })

    ;(wrapper.get('button[aria-label="Edit heading"]').element as HTMLButtonElement).click()
    await flushPromises()

    expect((textField('Heading text') as HTMLInputElement).value).toBe('Revenue of 12m')
    wrapper.unmount()
  })

  it('opens a heading as its named text field with focus inside it when a refinement is accepted', async () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'h1', workflowId: 'run-1', content: 'Revenue', actions: ['editHeading'], useEditor: false },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })

    await flushPromises()
    wrapper.findComponent({ name: 'AiPanel' }).vm.$emit('accept', 'Revenue and margin')
    await flushPromises()

    expect(document.activeElement).toBe(textField('Heading text'))
  })

  it.each(editors.flatMap(editor => ['Cancel', 'Save'].map(leaveWith => ({ ...editor, leaveWith }))))(
    'returns focus to $editLabel when $leaveWith closes the $kind editor',
    async editor => {
      const wrapper = await openEditor(editor)
      await vi.waitFor(() => expect(textField(editor.fieldName)).not.toBeNull())

      wrapper.findAll('button').find(button => button.text() === editor.leaveWith)!.element.click()
      await flushPromises()

      expect(document.activeElement).toBe(wrapper.get(`button[aria-label="${editor.editLabel}"]`).element)
    },
  )
})

describe('WorkflowContent citations through an edit', () => {
  it('saves every citation of a section as stored, and shows them as working citations after the save', async () => {
    const citationIds = [...bankStatementCards.matchAll(/<fact id="(c\d+)">/g)].map(match => match[1]!)
    const citations = citationIds.map(id => ({ id, sources: [{ type: 'Document' }] })) as unknown as Citation[]
    const onSave = vi.fn().mockResolvedValue(undefined)
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: bankStatementCards, actions: ['edit'], citations, onSave },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })
    ;(wrapper.get('button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
    await flushPromises()
    const editor = (wrapper.findComponent({ name: 'TiptapEditor' }).vm as unknown as { editor: Editor }).editor
    replaceWords(editor, 'Period credits', 'Period inflows')
    await flushPromises()

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()

    const saved = (onSave.mock.calls[0]![0] as { content: string }).content
    expect(saved).toBe(bankStatementCards.trim().replace('Period credits', 'Period inflows'))
    const shownCitations = [...wrapper.get('.workflow-content-text').element.querySelectorAll('fact')]
    expect(shownCitations.map(fact => fact.id)).toEqual(citationIds)
    expect(shownCitations.every(fact => fact.getAttribute('role') === 'button')).toBe(true)
    wrapper.unmount()
  })
})

describe('WorkflowContent paragraph facts', () => {
  it('offers the paragraph sources as a control a keyboard user can reach', () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', content: '<p>Revenue was 12m</p>', sources: ['Annual report', 'Q3 filing'] },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
    })

    const counter = wrapper.get('button[aria-label="2 sources"]')
    expect(counter.text()).toBe('2')
    expect(counter.attributes('tabindex')).toBeUndefined()
  })

  it('opens the Sources dialog listing the paragraph sources when its counter is pressed, and closes it on Escape', async () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', content: '<p>Revenue was 12m</p>', sources: ['Annual report', 'Q3 filing'] },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
      attachTo: document.body,
    })
    const counter = wrapper.get('button[aria-label="2 sources"]')
    expect(counter.attributes('aria-haspopup')).toBe('dialog')
    expect(counter.attributes('aria-expanded')).toBe('false')

    ;(counter.element as HTMLButtonElement).focus()
    ;(counter.element as HTMLButtonElement).click()
    await flushPromises()

    const dialog = document.querySelector<HTMLElement>('[role="dialog"][aria-label="Sources"][data-state="open"]')
    expect(dialog).not.toBeNull()
    expect([...dialog!.querySelectorAll('li')].map(item => item.textContent?.trim())).toEqual(['Annual report', 'Q3 filing'])
    expect(counter.attributes('aria-expanded')).toBe('true')

    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }))
    await flushPromises()

    expect(document.querySelector('[role="dialog"][aria-label="Sources"][data-state="open"]')).toBeNull()
    expect(document.activeElement).toBe(counter.element)
    wrapper.unmount()
    document.body.innerHTML = ''
  })
})

describe('WorkflowContent highlight popup', () => {
  // The popup is teleported to the page body, outside the mounted wrapper.
  afterEach(() => {
    document.body.innerHTML = ''
  })

  const highlight = async (wrapper: ReturnType<typeof mount>) => {
    await flushPromises()
    const text = wrapper.get('.workflow-content-text').element
    const range = document.createRange()
    range.selectNodeContents(text)
    range.getBoundingClientRect = () => ({ top: 100, left: 10, width: 50 }) as DOMRect
    const selection = window.getSelection()!
    selection.removeAllRanges()
    selection.addRange(range)
    document.dispatchEvent(new MouseEvent('mouseup'))
    await nextTick()
  }

  it('offers Feedback beside Explore on the report page, and opens it with the highlighted text', async () => {
    const openFeedback = vi.fn()
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', replacementTag: 'summary', content: '<p>Revenue was 12m</p>' },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true }, provide: { [OPEN_REPORT_FEEDBACK_KEY as symbol]: openFeedback } },
      attachTo: document.body,
    })

    await highlight(wrapper)
    const buttons = [...document.querySelectorAll('.selection-explore-button button')].map(button => button.textContent?.trim())
    expect(buttons).toEqual(['Explore', 'Feedback'])

    ;(document.querySelector('[data-testid="selection-feedback-button"]') as HTMLButtonElement).click()
    expect(openFeedback).toHaveBeenCalledWith('Revenue was 12m')
    wrapper.unmount()
  })

  const exploreWithSelection = async (selected: string) => {
    const outside = document.body.appendChild(
      Object.assign(document.createElement('p'), { className: 'outside-paragraph', textContent: 'Unrelated' }),
    )
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', replacementTag: 'summary', content: '<p>Revenue was 12m</p>' },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
      attachTo: document.body,
    })
    await flushPromises()
    const range = document.createRange()
    range.selectNodeContents(document.querySelector(selected)!)
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)

    await wrapper.get('button[aria-label="Explore Analysis"]').trigger('click')

    const question = wrapper.findComponent({ name: 'AiPanel' }).props('initialQuestion') as string
    wrapper.unmount()
    outside.remove()
    return question
  }

  it('asks Explore Analysis about a passage selected in its paragraph without the mouse', async () => {
    expect(await exploreWithSelection('.workflow-content-text')).toContain('Revenue was 12m')
  })

  it('asks Explore Analysis no question about a passage selected elsewhere on the page', async () => {
    expect(await exploreWithSelection('.outside-paragraph')).toBe('')
  })

  it('offers no Feedback where the report page does not provide it', async () => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', replacementTag: 'summary', content: '<p>Revenue was 12m</p>' },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true, TiptapEditor: true } },
      attachTo: document.body,
    })

    expect(document.querySelectorAll('.selection-explore-button').length).toBe(0)
    await highlight(wrapper)
    expect(document.querySelectorAll('.selection-explore-button').length).toBe(1)
    expect(document.querySelector('[data-testid="selection-feedback-button"]')).toBeNull()
    wrapper.unmount()
  })
})

describe('WorkflowContent selection popup and Inia', () => {
  afterEach(() => {
    resetCapabilities()
    document.body.innerHTML = ''
  })

  const highlightFor = async (capabilities: readonly string[], inia?: IniaEntry, selected?: string) => {
    answerCapabilities(capabilities)
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', replacementTag: 'summary', content: '<p>Revenue was 12m</p>', actions: ['trace', 'edit'] },
      global: {
        plugins: [i18n, queries()],
        stubs: { AiPanel: true, TiptapEditor: true },
        provide: { [OPEN_REPORT_FEEDBACK_KEY as symbol]: vi.fn(), ...(inia ? { [OPEN_INIA_KEY as symbol]: inia } : {}) },
      },
      attachTo: document.body,
    })
    await flushPromises()
    const range = document.createRange()
    range.selectNodeContents(selected ? document.querySelector(selected)! : wrapper.get('.workflow-content-text').element)
    range.getBoundingClientRect = () => ({ top: 100, left: 10, width: 50 }) as DOMRect
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)
    document.dispatchEvent(new MouseEvent('mouseup'))
    await nextTick()
    return wrapper
  }

  const popupButtons = () => [...document.querySelectorAll<HTMLButtonElement>('.selection-explore-button button')]

  it('offers only Feedback on a selection, and never opens the Explore and Refine panel, where the organization has Inia', async () => {
    const wrapper = await highlightFor(WITH_INIA)

    expect(popupButtons().map(button => button.textContent?.trim())).toEqual(['Feedback'])
    expect(wrapper.find('button[aria-label="Explore Analysis"]').exists()).toBe(false)
    popupButtons().forEach(button => button.click())
    await nextTick()
    expect(wrapper.findComponent({ name: 'AiPanel' }).exists()).toBe(false)
    wrapper.unmount()
  })

  it('offers Inia beside Feedback on a completed report, and opens the workspace with the selected words and their paragraph', async () => {
    const open = vi.fn()
    const wrapper = await highlightFor(WITH_INIA, { canOpen: ref(true), isOpen: ref(false), open })

    expect(popupButtons().map(button => button.textContent?.trim())).toEqual(['Inia', 'Feedback'])
    ;(document.querySelector('[data-testid="selection-inia-button"]') as HTMLButtonElement).click()
    await flushPromises()

    expect(open).toHaveBeenCalledWith({ quote: 'Revenue was 12m', paragraphId: 'p1' })
    expect(wrapper.findComponent({ name: 'AiPanel' }).exists()).toBe(false)
    wrapper.unmount()
  })

  it('offers no Inia on a report Inia cannot open yet', async () => {
    const wrapper = await highlightFor(WITH_INIA, { canOpen: ref(false), isOpen: ref(false), open: vi.fn() })

    expect(popupButtons().map(button => button.textContent?.trim())).toEqual(['Feedback'])
    wrapper.unmount()
  })

  it('offers nothing for words selected outside the report body', async () => {
    const outside = document.body.appendChild(Object.assign(document.createElement('p'), { className: 'outside-paragraph', textContent: 'Unrelated' }))
    const wrapper = await highlightFor(WITH_INIA, { canOpen: ref(true), isOpen: ref(false), open: vi.fn() }, '.outside-paragraph')

    expect(popupButtons()).toEqual([])
    wrapper.unmount()
    outside.remove()
  })

  it('offers Explore beside Feedback on a selection, and opens the panel with it, where the organization can explore and refine', async () => {
    const wrapper = await highlightFor(EVERY_CAPABILITY)

    expect(popupButtons().map(button => button.textContent?.trim())).toEqual(['Explore', 'Feedback'])
    popupButtons()[0]!.click()
    await nextTick()
    expect(wrapper.findComponent({ name: 'AiPanel' }).props('isOpen')).toBe(true)
    wrapper.unmount()
  })
})

describe('WorkflowContent paragraph writes', () => {
  const CHANGED = 'This paragraph changed after you opened it, so your edit was not saved. Save again to replace the newer text, or cancel to read it first.'

  const openParagraphEditor = async (onSave: ReturnType<typeof vi.fn>) => {
    const wrapper = mount(WorkflowContent, {
      props: { elementId: 'p1', workflowId: 'run-1', content: 'Revenue', actions: ['edit', 'remove'], useEditor: false, baseSha256: 'base-1', onSave },
      global: { plugins: [i18n, queries()], stubs: { AiPanel: true } },
      attachTo: document.body,
    })
    ;(wrapper.get('button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
    await flushPromises()
    return wrapper
  }

  it('sends the base it was opened on with the typed text', async () => {
    const onSave = vi.fn().mockResolvedValue(undefined)
    const wrapper = await openParagraphEditor(onSave)
    await wrapper.get('input[aria-label="Paragraph text"]').setValue('Revenue grew')

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()

    expect(onSave).toHaveBeenCalledExactlyOnceWith({ id: 'p1', content: 'Revenue grew', baseSha256: 'base-1' })
    expect(wrapper.find('input[aria-label="Paragraph text"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('keeps the typed text in the open editor and shows why when the save is refused', async () => {
    const onSave = vi.fn().mockResolvedValue({ message: CHANGED })
    const wrapper = await openParagraphEditor(onSave)
    await wrapper.get('input[aria-label="Paragraph text"]').setValue('My careful rewrite')

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()

    expect((wrapper.get('input[aria-label="Paragraph text"]').element as HTMLInputElement).value).toBe('My careful rewrite')
    expect(wrapper.get('[role="alert"]').text()).toBe(CHANGED)
    wrapper.unmount()
  })

  it('shows the paragraph as the report is read again, and leaves an open editor alone', async () => {
    const wrapper = await openParagraphEditor(vi.fn().mockResolvedValue({ message: CHANGED }))
    await wrapper.get('input[aria-label="Paragraph text"]').setValue('My careful rewrite')

    await wrapper.setProps({ content: 'Revenue grew in the other window' })
    expect((wrapper.get('input[aria-label="Paragraph text"]').element as HTMLInputElement).value).toBe('My careful rewrite')

    wrapper.findAll('button').find(button => button.text() === 'Cancel')!.element.click()
    await flushPromises()
    expect(wrapper.get('.workflow-content-text').text()).toBe('Revenue grew in the other window')
    wrapper.unmount()
  })

  it('sends the base it was opened on, though the report is read again while the editor is open', async () => {
    const onSave = vi.fn().mockResolvedValue(undefined)
    const wrapper = await openParagraphEditor(onSave)
    await wrapper.setProps({ baseSha256: 'base-2' })

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()

    expect(onSave).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ baseSha256: 'base-1' }))
    wrapper.unmount()
  })

  it('takes the newer base a refusal gives, so a second Save replaces the newer text', async () => {
    const onSave = vi.fn().mockResolvedValueOnce({ message: CHANGED, currentBase: 'base-2' }).mockResolvedValueOnce(undefined)
    const wrapper = await openParagraphEditor(onSave)

    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()
    wrapper.findAll('button').find(button => button.text() === 'Save')!.element.click()
    await flushPromises()

    expect(onSave.mock.calls.map(([save]) => (save as { baseSha256: string }).baseSha256)).toEqual(['base-1', 'base-2'])
    wrapper.unmount()
  })

  it('has its alert in place before any message, so a reader hears the refusal', async () => {
    const wrapper = await openParagraphEditor(vi.fn())

    expect(wrapper.get('[role="alert"]').text()).toBe('')
    wrapper.unmount()
  })

  it('tells its paragraph the editor closed when it leaves the page while open', async () => {
    const wrapper = await openParagraphEditor(vi.fn())

    wrapper.unmount()

    expect(wrapper.emitted('editing')?.at(-1)).toEqual([false])
  })

  describe('when the page keeps the edits', () => {
    const mountIn = (edits: Map<string, ParagraphEdit>, onSave: ReturnType<typeof vi.fn> = vi.fn()) =>
      mount(WorkflowContent, {
        props: { elementId: 'p1', workflowId: 'run-1', content: 'Revenue', actions: ['edit'], useEditor: false, baseSha256: 'base-2', onSave },
        global: { plugins: [i18n, queries()], stubs: { AiPanel: true }, provide: { [PARAGRAPH_EDITS_KEY as symbol]: edits } },
        attachTo: document.body,
      })
    const typed = (wrapper: ReturnType<typeof mountIn>) => (wrapper.get('input[aria-label="Paragraph text"]').element as HTMLInputElement).value
    const press = async (wrapper: ReturnType<typeof mountIn>, name: string) => {
      wrapper.findAll('button').find(button => button.text() === name)!.element.click()
      await flushPromises()
    }
    const leaveWhileTyping = async (edits: Map<string, ParagraphEdit>, onSave: ReturnType<typeof vi.fn> = vi.fn()) => {
      const wrapper = mountIn(edits, onSave)
      ;(wrapper.get('button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
      await flushPromises()
      await wrapper.get('input[aria-label="Paragraph text"]').setValue('My careful rewrite')
      await wrapper.setProps({ baseSha256: 'base-3' })
      return wrapper
    }

    it('opens the editor again with the typed text and its first base after it left the page, without taking focus', async () => {
      const edits = reactive(new Map<string, ParagraphEdit>())
      ;(await leaveWhileTyping(edits)).unmount()
      const onSave = vi.fn().mockResolvedValue(undefined)

      const wrapper = mountIn(edits, onSave)
      await flushPromises()

      expect(typed(wrapper)).toBe('My careful rewrite')
      expect(wrapper.emitted('editing')).toEqual([[true]])
      expect(document.activeElement).toBe(document.body)
      await press(wrapper, 'Save')
      expect(onSave).toHaveBeenCalledExactlyOnceWith({ id: 'p1', content: 'My careful rewrite', baseSha256: 'base-2' })
      expect(edits.size).toBe(0)
      wrapper.unmount()
    })

    const PARTS = [
      { part: 'paragraph', field: 'Paragraph text', edit: 'Edit paragraph', props: {}, sent: 'content', nextBase: 'base-3' },
      { part: 'heading', field: 'Heading text', edit: 'Edit heading', props: { propKey: 'subtitle', actions: ['editHeading'] }, sent: 'subtitle', nextBase: 'base-2' },
    ]
    it.each(PARTS)('keeps the $part editor open on the new base when more was typed while its save was running, and sends the rest with the next save', async ({ field, edit, props, sent, nextBase }) => {
      const edits = reactive(new Map<string, ParagraphEdit>())
      let written: () => void = () => {}
      const onSave = vi.fn().mockImplementationOnce(() => new Promise<void>(resolve => { written = resolve })).mockResolvedValue(undefined)
      const baseAfterSave = vi.fn().mockResolvedValue('base-3')
      const wrapper = mount(WorkflowContent, {
        props: { elementId: 'p1', workflowId: 'run-1', content: 'Revenue', actions: ['edit'], useEditor: false, baseSha256: 'base-2', onSave, ...props },
        global: { plugins: [i18n, queries()], stubs: { AiPanel: true }, provide: { [PARAGRAPH_EDITS_KEY as symbol]: edits, [BASE_AFTER_SAVE_KEY as symbol]: baseAfterSave } },
        attachTo: document.body,
      })
      const box = () => wrapper.find<HTMLInputElement>(`input[aria-label="${field}"]`)
      ;(wrapper.get(`button[aria-label="${edit}"]`).element as HTMLButtonElement).click()
      await flushPromises()
      expect(wrapper.get('[data-testid="save-partly"]').text()).toBe('')
      await box().setValue('First words')
      await press(wrapper, 'Save')
      await box().setValue('First words and more')

      written()
      await flushPromises()

      expect(box().exists()).toBe(true)
      expect(box().element.value).toBe('First words and more')
      expect(wrapper.get('[data-testid="save-partly"]').text()).toBe('Saved up to the moment you pressed Save. What you typed after that is not saved yet: save again.')
      await press(wrapper, 'Save')
      expect(onSave).toHaveBeenLastCalledWith({ id: 'p1', [sent]: 'First words and more', baseSha256: nextBase })
      expect(edits.size).toBe(0)
      wrapper.unmount()
    })

    it('knows whether an open editor holds a change, so leaving asks only about real edits', async () => {
      const edits = reactive(new Map<string, ParagraphEdit>())
      const wrapper = mountIn(edits)
      ;(wrapper.get('button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
      await flushPromises()
      const kept = () => [...edits.values()][0]!

      expect(isEditChanged(kept())).toBe(false)
      await wrapper.get('input[aria-label="Paragraph text"]').setValue('My careful rewrite')
      expect(isEditChanged(kept())).toBe(true)
      await wrapper.get('input[aria-label="Paragraph text"]').setValue('Revenue')
      expect(isEditChanged(kept())).toBe(false)
      wrapper.unmount()
    })

    it('counts an accepted refinement as a change', async () => {
      answerCapabilities(EVERY_CAPABILITY)
      const edits = reactive(new Map<string, ParagraphEdit>())
      const wrapper = mountIn(edits)
      await flushPromises()
      wrapper.findComponent({ name: 'AiPanel' }).vm.$emit('accept', 'Refined')
      await flushPromises()

      expect(isEditChanged([...edits.values()][0]!)).toBe(true)
      wrapper.unmount()
    })

    it('lets the text go on Cancel', async () => {
      const edits = reactive(new Map<string, ParagraphEdit>())
      const wrapper = await leaveWhileTyping(edits)
      await press(wrapper, 'Cancel')

      expect(edits.size).toBe(0)
      wrapper.unmount()
    })

    it('closes the kept editor when its save is written after it left the page, and keeps the text with the reason when it is refused', async () => {
      for (const refusal of [undefined, { message: CHANGED, currentBase: 'base-9' }]) {
        const edits = reactive(new Map<string, ParagraphEdit>())
        let answer: (value: unknown) => void = () => {}
        const wrapper = await leaveWhileTyping(edits, vi.fn(() => new Promise(resolve => { answer = resolve })))
        await press(wrapper, 'Save')
        wrapper.unmount()
        const again = mountIn(edits)
        await flushPromises()

        answer(refusal)
        await flushPromises()

        expect(again.find('input').exists()).toBe(!!refusal)
        if (refusal) {
          expect(typed(again)).toBe('My careful rewrite')
          expect(again.get('[role="alert"]').text()).toBe(CHANGED)
          expect([...edits.values()][0]!.base).toBe('base-9')
        }
        again.unmount()
      }
    })
  })

  it('tells its paragraph when the editor opens and closes', async () => {
    const wrapper = await openParagraphEditor(vi.fn())

    wrapper.findAll('button').find(button => button.text() === 'Cancel')!.element.click()
    await flushPromises()

    expect(wrapper.emitted('editing')).toEqual([[true], [false]])
    wrapper.unmount()
  })

})

describe('WorkflowContent changes Inia proposed', () => {
  const CURRENT = '<p>Net capital was <fact id="c0">$421.6m</fact> at the year end.</p>'
  const PROPOSED = '<p>Net capital was <fact id="c0">$412.6m</fact> at the year end.</p>'
  const changeOf = (state: ParagraphChange['state'], staleReason: 'handEdit' | null = null): ParagraphChange => ({
    state,
    item: { id: 'item-1', kind: 'paragraph', paragraphId: 'p1', section: 'Capital Adequacy', subheading: 'Net capital', oldText: CURRENT, newText: PROPOSED, explanation: 'Page 14.', sources: [] },
    entry: {
      set: { id: 'set-1', state: state === 'open' ? 'open' : 'stale', staleReason, version: 'v1', summary: '1 paragraph', items: [] },
      request: { turnId: 'turn-7', message: 'Fix net capital.', place: null },
      cardTurnId: 'turn-7',
      incomplete: false,
      working: false,
    },
  })

  const mountWith = (change: ParagraphChange, content = CURRENT, view: ChangeView = 'changes') =>
    mount(WorkflowContent, {
      props: {
        elementId: 'p1',
        workflowId: 'run-1',
        content,
        actions: ['edit'],
        useEditor: false,
        citations: [{ id: 'c0', isNumerical: true } as Citation],
      },
      global: {
        plugins: [i18n, queries()],
        stubs: { AiPanel: true },
        provide: {
          [INIA_REVIEW_KEY as symbol]: {
            executionId: 'run-1',
            conversationId: () => 'conv-1',
            changeAt: id => (id === 'p1' ? change : null),
            entryOf: () => null,
            currentContentOf: () => null,
            goToParagraph: vi.fn(),
            draft: () => null,
            reviewDraft: vi.fn(),
            changeStep: () => null,
            stepChange: vi.fn(),
            changeView: () => view,
            setChangeView: vi.fn(),
          } satisfies IniaReview,
        },
      },
      attachTo: document.body,
    })

  afterEach(() => {
    document.body.innerHTML = ''
  })

  it('shows the proposed text in place, struck through and underlined, with the citation still working', async () => {
    const wrapper = mountWith(changeOf('open'))
    await flushPromises()

    const shown = wrapper.get('.workflow-content-text')
    expect(shown.get('del').text()).toBe('removed: $421.6m')
    expect(shown.get('ins').text()).toBe('added: $412.6m')
    expect(shown.get('del .sr-only').text()).toBe('removed:')
    expect(shown.get('ins .sr-only').text()).toBe('added:')
    expect(shown.get('ins fact').attributes('id')).toBe('c0')
    expect(shown.attributes('data-citations')).toContain('"c0"')
    wrapper.unmount()
  })

  it('shows the paragraph as it reads once accepted in the new text view, with no removed words', async () => {
    const wrapper = mountWith(changeOf('open'), CURRENT, 'new')
    await flushPromises()

    const shown = wrapper.get('.workflow-content-text')
    expect(shown.find('del').exists()).toBe(false)
    expect(shown.get('ins').text()).toBe('added: $412.6m')
    expect(wrapper.get('[data-testid="inia-change-open"]').classes()).toContain('change-marks--new')
    wrapper.unmount()
  })

  it('shows the report as it is today in the original view, with no marks', async () => {
    const wrapper = mountWith(changeOf('open'), CURRENT, 'original')
    await flushPromises()

    const shown = wrapper.get('.workflow-content-text')
    expect(shown.find('del, ins').exists()).toBe(false)
    expect(shown.text()).toBe('Net capital was $421.6m at the year end.')
    wrapper.unmount()
  })

  it('shows the change marks with no link or line under the paragraph', async () => {
    const wrapper = mountWith(changeOf('open'))
    await flushPromises()

    const change = wrapper.get('[data-testid="inia-change-open"]')
    expect(change.findAll('button')).toHaveLength(0)
    expect(change.element.children).toHaveLength(1)
    wrapper.unmount()
  })

  it('edits the current text, not the proposal', async () => {
    const wrapper = mountWith(changeOf('open'))
    await flushPromises()

    ;(wrapper.get('button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
    await flushPromises()

    expect((wrapper.get('input[aria-label="Paragraph text"]').element as HTMLInputElement).value).toBe('Net capital was $421.6m at the year end.')
    wrapper.unmount()
  })

  it('shows a stale change as the current text, with no marks, and says why under the paragraph', async () => {
    const wrapper = mountWith(changeOf('stale', 'handEdit'), '<p>Net capital was $400m.</p>')
    await flushPromises()

    expect(wrapper.find('del, ins').exists()).toBe(false)
    expect(wrapper.get('.workflow-content-text').text()).toBe('Net capital was $400m.')
    expect(wrapper.get('[data-testid="inia-change-stale-note"]').text()).toBe('Changed since Inia proposed this. The paragraph was edited by hand.')
    wrapper.unmount()
  })
})

