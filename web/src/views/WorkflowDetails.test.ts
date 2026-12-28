import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { AxiosError, AxiosHeaders } from 'axios'
import { WorkflowState } from '@/enums'

const { getDocumentPagesMock, conversationRef, conversationUpdatedAtRef, conversationListRef, executionRef, sectionsRef, sectionsErrorRef, sectionsFetchingRef, leaveGuards, dataOutputsRef, getExecutionLogsMock, tenantsRef, routeRef, refetchSectionsMock, exportReportMock, downloadBlobMock, toastMock, updateParagraphMock, deleteParagraphMock, roles, i18n } = vi.hoisted(() => ({
  getDocumentPagesMock: vi.fn(),
  conversationRef: { value: null as unknown },
  conversationUpdatedAtRef: { value: null as unknown },
  conversationListRef: { value: null as unknown },
  tenantsRef: { value: null as unknown },
  routeRef: { value: null as unknown },
  getExecutionLogsMock: vi.fn(),
  refetchSectionsMock: vi.fn(),
  roles: { superAdmin: false },
  executionRef: { value: null as unknown },
  sectionsRef: { value: null as unknown },
  sectionsErrorRef: { value: null as unknown },
  sectionsFetchingRef: { value: null as unknown },
  leaveGuards: [] as (() => unknown)[],
  dataOutputsRef: { value: null as unknown },
  exportReportMock: vi.fn(),
  downloadBlobMock: vi.fn(),
  toastMock: vi.fn(),
  updateParagraphMock: vi.fn(),
  deleteParagraphMock: vi.fn(),
  i18n: { translate: ((key: string) => key) as (key: string, values?: Record<string, unknown>) => string },
}))

vi.mock('@/api', async () => {
  const { ref: vueRef, computed: vueComputed } = await vi.importActual<typeof import('vue')>('vue')
  sectionsErrorRef.value = vueRef(null)
  sectionsFetchingRef.value = vueRef(false)
  executionRef.value = vueRef({ id: 'exec-1', workflowState: WorkflowState.Draft })
  sectionsRef.value = vueRef([])
  dataOutputsRef.value = vueRef([])
  tenantsRef.value = vueRef([])
  conversationRef.value = vueRef(undefined)
  conversationUpdatedAtRef.value = vueRef(0)
  conversationListRef.value = vueRef([])
  const noopQuery = () => ({ data: vueRef(undefined), isLoading: vueRef(false) })
  const noopMutation = () => ({ mutateAsync: vi.fn(), isPending: vueRef(false) })
  return {
    default: {
      WorkflowReports: {
        useGetWorkflowReportSections: () => ({
          data: sectionsRef.value,
          isLoading: vueRef(false),
          error: sectionsErrorRef.value,
          isError: vueComputed(() => (sectionsErrorRef.value as { value: unknown }).value !== null),
          isFetching: sectionsFetchingRef.value,
          refetch: refetchSectionsMock,
        }),
        useGetWorkflowReportData: () => ({ data: dataOutputsRef.value, refetch: vi.fn() }),
        useGetWorkflowReportById: () => ({
          data: executionRef.value,
          isLoading: vueRef(false),
          isError: vueRef(false),
        }),
        useUpdateReportParagraph: () => ({ mutateAsync: updateParagraphMock, isPending: vueRef(false) }),
        useExportWorkflowReport: () => ({ mutateAsync: exportReportMock, isPending: vueRef(false) }),
        useDeleteReportParagraph: () => ({ mutateAsync: deleteParagraphMock, isPending: vueRef(false) }),
        useGetReportFeedback: () => ({ data: vueRef([]), isError: vueRef(false) }),
        useGetWorkbookVersions: noopQuery,
        useGetWorkbookPreview: () => ({ ...noopQuery(), isFetched: vueRef(false), error: vueRef(null), refetch: vi.fn() }),
        useCreateReportFeedback: noopMutation,
        useUpdateReportFeedbackStatus: noopMutation,
        useDeleteReportFeedback: noopMutation,
      },
      Files: { useGetFile: noopMutation },
      Documents: { service: { getDocumentPages: getDocumentPagesMock } },
      WorkflowExecutions: {
        useCreateWorkflowExecution: noopMutation,
        useGetWorkflowExecutionLogs: getExecutionLogsMock,
      },
      Workflows: { useGetWorkflowSummaryByType: noopQuery },
      ReportConversation: {
        useGetConversation: () => ({ data: conversationRef.value, dataUpdatedAt: conversationUpdatedAtRef.value, isError: vueRef(false), refetch: vi.fn() }),
        useSendMessage: noopMutation,
        useCancelMessage: noopMutation,
        useDecideSet: noopMutation,
        useIsSendingMessage: () => vueRef(false),
        useStartConversation: noopMutation,
        useListConversations: () => ({ data: conversationListRef.value, isError: vueRef(false), refetch: vi.fn() }),
      },
      Users: {
        useResolveUsers: noopQuery,
        useGetTenants: () => ({ data: tenantsRef.value, isPending: vueRef(false) }),
      },
    },
  }
})

vi.mock('vue-i18n', async importOriginal => {
  const actual = await importOriginal<typeof import('vue-i18n')>()
  return {
    ...actual,
    useI18n: () => ({ t: (key: string, values?: Record<string, unknown>) => i18n.translate(key, values), locale: { value: 'en' } }),
  }
})

vi.mock('vue-router', async importOriginal => {
  const actual = await importOriginal<typeof import('vue-router')>()
  const { reactive } = await vi.importActual<typeof import('vue')>('vue')
  routeRef.value = reactive({ params: { id: 'exec-1' }, query: {} })
  const route = routeRef.value as { query: Record<string, string> }
  return {
    ...actual,
    useRouter: () => ({
      push: vi.fn(),
      replace: async ({ query }: { query: Record<string, string> }) => {
        route.query = query
      },
      currentRoute: { value: route },
    }),
    useRoute: () => route,
    onBeforeRouteLeave: (guard: () => unknown) => leaveGuards.push(guard),
    onBeforeRouteUpdate: () => {},
  }
})

vi.mock('@/components/ui/toast/use-toast', () => ({ useToast: () => ({ toast: toastMock }) }))

vi.mock('@/lib/downloadFile', async importOriginal => ({
  ...(await importOriginal<typeof import('@/lib/downloadFile')>()),
  downloadBlob: downloadBlobMock,
}))

vi.mock('@/components/ui/dropdown-menu', async () => {
  const { defineComponent } = await import('vue')
  const passthrough = (name: string) =>
    defineComponent({ name, template: '<div><slot /></div>' })
  return {
    DropdownMenu: passthrough('DropdownMenu'),
    DropdownMenuContent: passthrough('DropdownMenuContent'),
    DropdownMenuTrigger: passthrough('DropdownMenuTrigger'),
    DropdownMenuSeparator: passthrough('DropdownMenuSeparator'),
    DropdownMenuItem: defineComponent({
      name: 'DropdownMenuItem',
      emits: ['select'],
      template: '<button data-stub="menuitem" @click="$emit(\'select\')"><slot /></button>',
    }),
  }
})

vi.mock('@/composables/useCurrentUserRoles', async () => {
  const { ref: vueRef } = await vi.importActual<typeof import('vue')>('vue')
  return {
    useCurrentUserRoles: () => ({
      isSuperAdmin: vueRef(roles.superAdmin),
      isAdmin: vueRef(roles.superAdmin),
      isOperator: vueRef(false),
    }),
  }
})

vi.mock('@/composables/useDownloadExecutedWorkflow', () => ({
  useDownloadExecutedWorkflow: () => ({ download: vi.fn(), isPending: { value: false } }),
}))

vi.mock('@/composables/useCancelExecution', () => ({
  useCancelExecution: () => ({ showDialog: { value: false }, confirm: vi.fn(), prompt: vi.fn() }),
  isCancellableState: () => false,
}))

vi.mock('@/composables/useDeleteReport', () => ({
  useDeleteReport: () => ({
    showDialog: { value: false },
    confirm: vi.fn(),
    prompt: vi.fn(),
    isPending: { value: false },
  }),
}))

vi.mock('@/store/createWorkflowPrefill', () => ({ default: () => ({ set: vi.fn() }) }))

import { defineComponent, inject, ref, type Component } from 'vue'
import { OPEN_REPORT_FEEDBACK_KEY } from '@/components/organisms/ReportFeedback/injectionKeys'
import TiptapEditor from '@/components/organisms/TiptapEditor/TiptapEditor.vue'
import WorkflowDetails from './WorkflowDetails.vue'
import workflowDetailsMessages from '@/assets/locales/en/page/workflowDetails.json'
import { extensionPoints } from '@/modules/extensionPoints'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import { ACTIVE_ORGANIZATION, EVERY_CAPABILITY, WITH_INIA } from '@/test/helpers/capabilities'
import { INIA_ASK_EVENT, OPEN_INIA_KEY } from '@/lib/iniaWorkspace'

const setExecution = (patch: Record<string, unknown>) => {
  ;(executionRef.value as { value: Record<string, unknown> }).value = {
    id: 'exec-1',
    workflowState: WorkflowState.Draft,
    ...patch,
  }
}

const setSections = (sections: unknown[] | undefined) => {
  ;(sectionsRef.value as { value: unknown[] | undefined }).value = sections
}

const setDataOutputs = (outputs: unknown[]) => {
  ;(dataOutputsRef.value as { value: unknown[] }).value = outputs
}

const factory = ({ stubs = {}, ...options }: { attachTo?: HTMLElement; stubs?: Record<string, Component> } = {}) =>
  mount(WorkflowDetails, {
    ...options,
    global: {
      stubs: {
        WorkflowCredits: true,
        WorkflowElement: true,
        FilePreviewDialog: true,
        CancelExecutionDialog: true,
        DeleteReportDialog: true,
        RunCostDialog: true,
        ReRunChoiceDialog: true,
        ReplayProvenanceBadge: true,
        WorkflowStatusPill: true,
        WorkflowCredits2: true,
        IniaLoader: true,
        IniaIcon: true,
        ...stubs,
      },
    },
  })

describe('WorkflowDetails heading', () => {
  it('names the report by its workflow type when the report carries no title', () => {
    setExecution({ title: '', workflowTypeName: 'QA fixture' })

    const wrapper = factory()
    expect(wrapper.get('h1.page-title').text()).toBe('QA fixture')
    expect(wrapper.find('.workflow-type').exists()).toBe(false)
  })

  it('keeps the report title when it has one', () => {
    setExecution({ title: 'Hedge Fund Monitoring', workflowTypeName: 'Hedge Funds Monitoring' })

    const wrapper = factory()
    expect(wrapper.get('h1.page-title').text()).toBe('Hedge Fund Monitoring')
    expect(wrapper.get('.workflow-type').text()).toBe('Hedge Funds Monitoring')
  })
})

describe('WorkflowDetails classic activity line', () => {
  const workflowActivity = {
    schemaVersion: 1,
    currentStepIndex: 0,
    steps: [{ label: 'Reading the filings' }, { label: 'Extracting the figures' }],
  }

  it('names the current step while the run is live', () => {
    setExecution({ workflowState: WorkflowState.Running, workflowActivity })

    expect(factory().text()).toContain('Reading the filings')
  })

  it('drops the line once the run is no longer running', () => {
    setExecution({ workflowState: WorkflowState.Draft, workflowActivity })

    expect(factory().text()).not.toContain('Reading the filings')
  })
})

describe('WorkflowDetails while the run finishes', () => {
  it('loads the report sections again when the run leaves its running state', async () => {
    setExecution({ workflowState: WorkflowState.Running })
    factory()
    refetchSectionsMock.mockClear()

    setExecution({ workflowState: WorkflowState.Draft })
    await flushPromises()

    expect(refetchSectionsMock).toHaveBeenCalledOnce()
  })
})

describe('WorkflowDetails report export', () => {
  const WORD_LABEL = 'page.workflowDetails.actions.exportWord'
  const MARKDOWN_LABEL = 'page.workflowDetails.actions.exportMarkdown'

  afterEach(() => {
    exportReportMock.mockReset()
    downloadBlobMock.mockReset()
    toastMock.mockReset()
  })

  const clickExport = async (label: string) => {
    const wrapper = factory()
    const item = wrapper
      .findAll('[data-stub="menuitem"]')
      .find(candidate => candidate.text().trim() === label)
    expect(item).toBeTruthy()
    await item!.trigger('click')
    await flushPromises()
  }

  it.each([
    [WORD_LABEL, 'word', 'Credit Review - Acme Holdings - 2026-10-20.docx'],
    [MARKDOWN_LABEL, 'markdown', 'Credit Review - Acme Holdings - 2026-10-20.md'],
  ])('%s exports the %s file and downloads it under the server-sent filename', async (label, format, filename) => {
    exportReportMock.mockResolvedValueOnce({ blob: new Blob(['report']), filename })

    await clickExport(label)

    expect(exportReportMock).toHaveBeenCalledExactlyOnceWith(format)
    expect(downloadBlobMock).toHaveBeenLastCalledWith(expect.any(Blob), filename)
  })

  it.each([
    [WORD_LABEL, 'workflow-exec-1.docx'],
    [MARKDOWN_LABEL, 'workflow-exec-1.md'],
  ])('%s falls back to the id-based name when the server sends none', async (label, fallback) => {
    exportReportMock.mockResolvedValueOnce({ blob: new Blob(['report']), filename: null })

    await clickExport(label)

    expect(downloadBlobMock).toHaveBeenLastCalledWith(expect.any(Blob), fallback)
  })

  it.each([WORD_LABEL, MARKDOWN_LABEL])('%s tells the reader when the export fails', async label => {
    exportReportMock.mockRejectedValueOnce(new Error('export failed'))

    await clickExport(label)

    expect(downloadBlobMock).not.toHaveBeenCalled()
    expect(toastMock).toHaveBeenCalledExactlyOnceWith({
      description: 'page.workflowDetails.actions.exportFailed',
      variant: 'destructive',
    })
  })
})

describe('WorkflowDetails report actions', () => {
  afterEach(() => {
    extensionPoints.reportActions.length = 0
    extensionPoints.reportMenuItems.length = 0
    extensionPoints.reportNotices.length = 0
  })

  it('renders each notice a module registers under the report title', () => {
    extensionPoints.reportNotices.push(defineComponent({ template: '<p data-testid="module-notice">A notice</p>' }))
    setExecution({ isBaseline: false })

    expect(factory().find('[data-testid="module-notice"]').text()).toBe('A notice')
  })

  it('renders each Actions menu item a module registers, with the report', () => {
    extensionPoints.reportMenuItems.push(
      defineComponent({
        props: { report: { type: Object, default: undefined } },
        template: '<span data-testid="module-menu-item">{{ report?.id }}</span>',
      }),
    )
    setExecution({ isBaseline: false })

    expect(factory().find('[data-testid="module-menu-item"]').text()).toBe('exec-1')
  })

  it('shows no baseline star without the validation module', () => {
    setExecution({ isBaseline: true, baselineVerified: true })

    expect(factory().find('[data-testid="baseline-star"]').exists()).toBe(false)
  })

  it('renders each action a module registers, with the report', () => {
    extensionPoints.reportActions.push(
      defineComponent({
        props: { report: { type: Object, default: undefined } },
        template: '<span data-testid="module-action">{{ report?.id }}</span>',
      }),
    )
    setExecution({ isBaseline: false })

    expect(factory().find('[data-testid="module-action"]').text()).toBe('exec-1')
  })
})

describe('WorkflowDetails section navigation', () => {
  afterEach(() => {
    setSections([])
  })

  const TWO_SECTIONS = [
    { id: 's1', title: 'QA FIGURES FROM THE PAGE', paragraphs: [{ id: 'p1', subtitle: 'Revenue' }] },
    { id: 's2', title: 'QA SUMMARY OF THE FIGURES', paragraphs: [{ id: 'p2', subtitle: 'Totals' }] },
  ]

  const mountWithSections = (sections: unknown[] = TWO_SECTIONS) => {
    setExecution({})
    setSections(sections)
    return factory({ attachTo: document.body })
  }

  it('offers every section entry as a keyboard-focusable button in a named navigation', () => {
    const wrapper = mountWithSections()

    const nav = wrapper.get('nav.sidebar-nav')
    expect(nav.attributes('aria-label')).toBe('page.workflowDetails.sectionNav.label')
    const entries = nav.findAll('.nav-section-link')
    expect(entries.map(entry => entry.text())).toEqual(['QA FIGURES FROM THE PAGE', 'QA SUMMARY OF THE FIGURES'])
    for (const entry of entries) {
      expect(entry.element.tagName).toBe('BUTTON')
      expect(entry.attributes('type')).toBe('button')
      ;(entry.element as HTMLButtonElement).focus()
      expect(document.activeElement).toBe(entry.element)
    }
    wrapper.unmount()
  })

  it('marks the shown section and switches to the one the user activates', async () => {
    const wrapper = mountWithSections()
    const entries = () => wrapper.findAll('.nav-section-link')

    expect(entries()[0]!.attributes('aria-current')).toBe('true')
    expect(entries()[1]!.attributes('aria-current')).toBeUndefined()
    expect(wrapper.get('.section-heading').text()).toBe('QA FIGURES FROM THE PAGE')

    await entries()[1]!.trigger('click')

    expect(wrapper.get('.section-heading').text()).toBe('QA SUMMARY OF THE FIGURES')
    expect(entries()[1]!.attributes('aria-current')).toBe('true')
    expect(entries()[0]!.attributes('aria-current')).toBeUndefined()
    wrapper.unmount()
  })

  it('shows a newly chosen section from its top, wherever the reader had scrolled the last one', async () => {
    const main = document.body.appendChild(document.createElement('main'))
    Object.defineProperty(main, 'scrollTop', { value: 900, writable: true })
    setExecution({})
    setSections(TWO_SECTIONS)
    const wrapper = factory({ attachTo: main })
    await flushPromises()
    vi.spyOn(wrapper.get('.content-layout').element, 'getBoundingClientRect').mockReturnValue({ top: -900 } as DOMRect)

    await wrapper.findAll('.nav-section-link')[1]!.trigger('click')
    await flushPromises()

    expect(main.scrollTop).toBe(0)
    wrapper.unmount()
    main.remove()
  })

  it('offers every subsection entry as a keyboard-focusable button', () => {
    const wrapper = mountWithSections()

    const subsections = wrapper.findAll('.subsection-link')
    expect(subsections.map(entry => entry.text())).toEqual(['Revenue', 'Totals'])
    for (const entry of subsections) {
      expect(entry.element.tagName).toBe('BUTTON')
      expect(entry.attributes('type')).toBe('button')
    }
    wrapper.unmount()
  })

  it('offers the long-list expand toggle as a button that says whether the list is expanded', async () => {
    const wrapper = mountWithSections(
      Array.from({ length: 6 }, (_, index) => ({ id: `s${index}`, title: `Section ${index}`, paragraphs: [{ id: `p${index}` }] })),
    )

    const toggle = wrapper.get('.nav-expand-toggle')
    expect(toggle.element.tagName).toBe('BUTTON')
    expect(toggle.attributes('type')).toBe('button')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(toggle.text()).toBe('page.workflowDetails.sectionNav.expand')

    await toggle.trigger('click')

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(toggle.text()).toBe('page.workflowDetails.sectionNav.collapse')
    wrapper.unmount()
  })
})

describe('WorkflowDetails data outputs', () => {
  afterEach(() => {
    setSections([])
    setDataOutputs([])
  })

  const SECTION = { id: 's1', title: 'Balance Sheet', paragraphs: [{ id: 'p1', subtitle: 'Assets' }] }
  const OUTPUTS = [
    { name: 'facilities', data: { limit: 120000 }, citations: [], citedSourcesByBlock: [] },
    { name: 'financialTool', data: { cash: { FY0: 96410 } }, citations: [], citedSourcesByBlock: [] },
  ]

  const mountWith = (sections: unknown[], outputs: unknown[]) => {
    setExecution({})
    setSections(sections)
    setDataOutputs(outputs)
    return factory({ attachTo: document.body })
  }

  it('lists each data output under a Data entry after the report sections', () => {
    const wrapper = mountWith([SECTION], OUTPUTS)

    const group = wrapper.get('.nav-data-group')
    expect(group.get('.nav-section-link').text()).toBe('page.workflowDetails.dataOutputs.title')
    expect(group.findAll('.subsection-link').map(entry => entry.text())).toEqual(['facilities', 'financialTool'])
    expect(wrapper.get('.section-heading').text()).toBe('Balance Sheet')
    wrapper.unmount()
  })

  it('opens a data output in the section panel, and a section takes the panel back', async () => {
    const wrapper = mountWith([SECTION], OUTPUTS)
    const outputEntry = () => wrapper.get('.nav-data-group').findAll('.subsection-link')[1]!

    await outputEntry().trigger('click')

    expect(wrapper.get('.section-heading').text()).toBe('page.workflowDetails.dataOutputs.title')
    expect(wrapper.get('.data-output__name').text()).toBe('financialTool')
    expect(wrapper.get('.data-output__json').text()).toBe(JSON.stringify(OUTPUTS[1]!.data, null, 2))
    expect(outputEntry().classes()).toContain('subsection-active')
    expect(wrapper.get('.nav-data-group .nav-section-link').attributes('aria-current')).toBe('true')

    await wrapper.findAll('.nav-section-link')[0]!.trigger('click')

    expect(wrapper.get('.section-heading').text()).toBe('Balance Sheet')
    expect(wrapper.find('.data-output').exists()).toBe(false)
    wrapper.unmount()
  })

  it('opens a run that wrote only data on its first data output', () => {
    const wrapper = mountWith([], OUTPUTS)

    expect(wrapper.get('.data-output__name').text()).toBe('facilities')
    wrapper.unmount()
  })

  it('keeps two outputs that share a name both reachable', async () => {
    const twins = [
      { name: 'facility', data: { limit: 1 }, citations: [], citedSourcesByBlock: [] },
      { name: 'facility', data: { limit: 2 }, citations: [], citedSourcesByBlock: [] },
    ]
    const wrapper = mountWith([SECTION], twins)

    await wrapper.get('.nav-data-group').findAll('.subsection-link')[1]!.trigger('click')

    expect(wrapper.get('.data-output__json').text()).toBe(JSON.stringify({ limit: 2 }, null, 2))
    wrapper.unmount()
  })

  it('shows no Data entry for a run without data outputs', () => {
    const wrapper = mountWith([SECTION], [])

    expect(wrapper.find('.nav-data-group').exists()).toBe(false)
    wrapper.unmount()
  })
})

describe('WorkflowDetails exports label', () => {
  const PAGE_KEYS = 'page.workflowDetails.'

  afterEach(() => {
    setSections([])
    i18n.translate = key => key
  })

  it('shows a label that covers every export', () => {
    const messages = workflowDetailsMessages as Record<string, unknown>
    i18n.translate = key => (key.startsWith(PAGE_KEYS) ? (messages[key.slice(PAGE_KEYS.length)] as string | undefined) : undefined) ?? key
    setExecution({})
    setSections([{ id: 's1', title: 'QA DEBUG TRACE', excludeFromWordExport: true, paragraphs: [{ id: 'p1' }] }])

    const label = factory().get('[data-testid="not-in-exports"]')

    expect(label.text()).toBe('Not in exports')
    expect(label.attributes('title')).toBe('This section shows here but is left out of the Word and Markdown exports')
  })

  it('labels the section the exports leave out, and no other section', async () => {
    setExecution({})
    setSections([
      { id: 's1', title: 'QA DEBUG TRACE', excludeFromWordExport: true, paragraphs: [{ id: 'p1' }] },
      { id: 's2', title: 'QA SUMMARY', excludeFromWordExport: false, paragraphs: [{ id: 'p2' }] },
    ])
    const wrapper = factory({ attachTo: document.body })

    expect(wrapper.get('.section-heading').text()).toBe('QA DEBUG TRACE')
    expect(wrapper.get('[data-testid="not-in-exports"]').text()).toBe('page.workflowDetails.notInExports')

    await wrapper.findAll('.nav-section-link')[1]!.trigger('click')

    expect(wrapper.get('.section-heading').text()).toBe('QA SUMMARY')
    expect(wrapper.find('[data-testid="not-in-exports"]').exists()).toBe(false)
    wrapper.unmount()
  })
})

describe('WorkflowDetails feedback', () => {
  const closeMenu = async (wrapper: ReturnType<typeof factory>) => {
    const menuClosing = new Event('focus', { cancelable: true })
    wrapper.findComponent({ name: 'DropdownMenuContent' }).vm.$emit('closeAutoFocus', menuClosing)
    await flushPromises()
    return menuClosing
  }

  const chooseFeedback = async (wrapper: ReturnType<typeof factory>) => {
    await wrapper.get('[data-testid="feedback-menu-item"]').trigger('click')
    return closeMenu(wrapper)
  }

  it('moves focus into the feedback panel when Feedback is chosen from the Actions menu', async () => {
    const wrapper = factory({ attachTo: document.body })

    const menuClosing = await chooseFeedback(wrapper)

    expect(menuClosing.defaultPrevented).toBe(true)
    expect(wrapper.get('[data-testid="report-feedback"]').element.contains(document.activeElement)).toBe(true)
    wrapper.unmount()
  })

  it('returns focus to the Actions button when the panel closes', async () => {
    const wrapper = factory({ attachTo: document.body })
    await chooseFeedback(wrapper)

    const close = wrapper
      .get('[data-testid="report-feedback"]')
      .findAll('button')
      .find(button => button.text() === 'page.workflowDetails.feedback.close')!
    await close.trigger('click')
    await flushPromises()

    expect(document.activeElement?.textContent?.trim()).toBe('Actions')
    wrapper.unmount()
  })

  it('takes focus into the panel from the highlight popup, and gives it to the Actions button once the popup is gone', async () => {
    setExecution({})
    setSections([{ id: 's1', title: 'QA FIGURES', paragraphs: [{ id: 'p1', subtitle: 'Revenue' }] }])
    const HighlightPopup = defineComponent({
      setup: () => {
        const open = inject(OPEN_REPORT_FEEDBACK_KEY)!
        const shown = ref(true)
        const choose = () => {
          open('Revenue was 12m')
          shown.value = false
        }
        return { shown, choose }
      },
      template: '<button v-if="shown" data-testid="highlight-feedback" @click="choose">Feedback</button>',
    })
    const wrapper = factory({ attachTo: document.body, stubs: { WorkflowElement: HighlightPopup } })
    await flushPromises()

    await wrapper.get('[data-testid="highlight-feedback"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('[data-testid="report-feedback"]').element.contains(document.activeElement)).toBe(true)

    const close = wrapper
      .get('[data-testid="report-feedback"]')
      .findAll('button')
      .find(button => button.text() === 'page.workflowDetails.feedback.close')!
    await close.trigger('click')
    await flushPromises()

    expect(document.activeElement?.textContent?.trim()).toBe('Actions')
    setSections([])
    wrapper.unmount()
  })

  it('leaves focus where the menu puts it after any other action', async () => {
    const wrapper = factory({ attachTo: document.body })

    const menuClosing = await closeMenu(wrapper)

    expect(menuClosing.defaultPrevented).toBe(false)
    wrapper.unmount()
  })
})

describe('WorkflowDetails run cost', () => {
  afterEach(() => {
    roles.superAdmin = false
  })

  it('offers the run cost to a super admin, behind a closed dialog', () => {
    roles.superAdmin = true

    const wrapper = factory()

    expect(wrapper.find('[data-testid="run-cost-menu-item"]').exists()).toBe(true)
    const dialog = wrapper.findComponent({ name: 'RunCostDialog' })
    expect(dialog.exists()).toBe(true)
    expect(dialog.attributes('open')).toBe('false')
  })

  it('opens the run cost dialog from the menu', async () => {
    roles.superAdmin = true

    const wrapper = factory()
    await wrapper.get('[data-testid="run-cost-menu-item"]').trigger('click')

    expect(wrapper.findComponent({ name: 'RunCostDialog' }).attributes('open')).toBe('true')
  })

  it('shows no run cost to anyone else', () => {
    const wrapper = factory()

    expect(wrapper.find('[data-testid="run-cost-menu-item"]').exists()).toBe(false)
    expect(wrapper.findComponent({ name: 'RunCostDialog' }).exists()).toBe(false)
  })
})

describe('WorkflowDetails model refusals', () => {
  it('leaves refusals to the execution logs, so the report neither loads the logs nor flags a refused step', () => {
    getExecutionLogsMock.mockClear()
    setExecution({ title: 'NomCorporates1' })

    const wrapper = factory()

    expect(getExecutionLogsMock).not.toHaveBeenCalled()
    expect(wrapper.html()).not.toContain('modelRefusal')
  })
})

describe('WorkflowDetails report the server will not show', () => {
  const failWith = (status: number, data: unknown) => {
    setSections(undefined)
    ;(sectionsErrorRef.value as { value: unknown }).value = new AxiosError('refused', String(status), undefined, undefined, {
      status,
      statusText: '',
      data,
      headers: {},
      config: { headers: new AxiosHeaders() },
    })
  }

  afterEach(() => {
    setSections([])
    ;(sectionsErrorRef.value as { value: unknown }).value = null
  })

  it('shows the reason the server gives for a failed run, not a not-found message', async () => {
    const reason = 'This report did not finish, so it has nothing to show. Its credits were returned, so you can run it again.'
    failWith(403, { title: 'Report not available', status: 403, detail: reason })

    const wrapper = factory({ stubs: { RouterLink: true } })
    await flushPromises()

    expect(wrapper.get('h1').text()).toBe('page.workflowDetails.contentRefused')
    expect(wrapper.get('[data-testid="report-content-refusal"]').text()).toBe(reason)
    expect(wrapper.text()).not.toContain('page.workflowDetails.loadErrorHint')
  })

  it('shows why a failed run stopped beside the reason the server gives for hiding it', async () => {
    const detail = 'The report stopped because the platform found no text to read in its documents. Check that each file opens and is not blank, then start the report again.'
    setExecution({ workflowState: WorkflowState.Failed, failureKind: 'NoReadableDocuments', failureDetail: detail })
    failWith(403, { title: 'Report not available', status: 403, detail: 'This report did not finish, so it has nothing to show. Its credits were returned, so you can run it again.' })

    const wrapper = factory({ stubs: { RouterLink: true } })
    await flushPromises()

    const notice = wrapper.get('.error-container .run-failure-notice')
    expect(notice.text()).toContain(detail)
    expect(wrapper.get('[data-testid="report-content-refusal"]').exists()).toBe(true)
  })

  it('keeps the not-found message for a report that cannot be read', async () => {
    failWith(404, { title: 'Not Found', status: 404 })

    const wrapper = factory({ stubs: { RouterLink: true } })
    await flushPromises()

    expect(wrapper.get('h1').text()).toBe('page.workflowDetails.loadError')
    expect(wrapper.text()).toContain('page.workflowDetails.loadErrorHint')
    expect(wrapper.find('[data-testid="report-content-refusal"]').exists()).toBe(false)
  })
})

describe('WorkflowDetails Inia workspace', () => {
  const route = () => routeRef.value as { query: Record<string, string> }
  const setTenantCapabilities = (capabilities: readonly string[]) => {
    ;(tenantsRef.value as { value: unknown[] }).value = [{ id: ACTIVE_ORGANIZATION, name: 'Acme', capabilities: [...capabilities] }]
  }
  const translateKeys = i18n.translate
  const english = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })
  const PARAGRAPH = defineComponent({ template: '<div><p class="paragraph-text">Revenue was <fact>12m<fact_source label="Annual report">Revenue 12,000,000</fact_source></fact></p></div>' })

  const press = (init: KeyboardEventInit) => {
    const event = new KeyboardEvent('keydown', { bubbles: true, cancelable: true, ...init })
    window.dispatchEvent(event)
    return event
  }

  const mountReport = async (stubs: Record<string, Component> = {}) => {
    const wrapper = factory({ attachTo: document.body, stubs })
    await flushPromises()
    return wrapper
  }

  const box = () => document.querySelector<HTMLTextAreaElement>('[data-testid="inia-box"]')
  const button = () => document.querySelector<HTMLButtonElement>('[data-testid="inia-button"]')
  const onPlatform = (platform: string) => Object.defineProperty(navigator, 'platform', { value: platform, configurable: true })
  const openLayer = () => {
    const layer = document.body.appendChild(document.createElement('div'))
    layer.setAttribute('role', 'dialog')
    layer.getClientRects = () => ({ length: 1 }) as DOMRectList
    return layer
  }

  beforeEach(() => {
    onPlatform('MacIntel')
    localStorage.setItem('selectedOrgId', ACTIVE_ORGANIZATION)
    setTenantCapabilities(WITH_INIA)
    setExecution({ title: 'Acme credit review', workflowTypeName: 'Credit Review', workflowState: WorkflowState.Draft })
    setSections([{ id: 's1', title: 'Capital Adequacy', paragraphs: [{ id: 'p1', subtitle: 'Net capital', content: '<p>x</p>' }] }])
    route().query = {}
  })

  afterEach(() => {
    Reflect.deleteProperty(navigator, 'platform')
    i18n.translate = translateKeys
    setSections([])
    localStorage.removeItem('selectedOrgId')
    window.getSelection()?.removeAllRanges()
    document.body.innerHTML = ''
  })

  it.each([WorkflowState.Draft, WorkflowState.Confirmed])('offers the Inia button with its shortcut on a %s report where Inia is on', async workflowState => {
    setExecution({ workflowState })
    const wrapper = await mountReport()

    const inia = wrapper.get('[data-testid="inia-button"]')
    expect(inia.element.tagName).toBe('BUTTON')
    expect(inia.text()).toContain('shared.inia.button')
    expect(inia.text()).toContain('shared.inia.shortcutApple')
    expect(inia.attributes('aria-keyshortcuts')).toBe('Meta+K')
    wrapper.unmount()
  })

  it('names Ctrl K as the one shortcut off Apple platforms', async () => {
    onPlatform('Win32')
    const wrapper = await mountReport()

    const inia = wrapper.get('[data-testid="inia-button"]')
    expect(inia.text()).toContain('shared.inia.shortcutOther')
    expect(inia.attributes('aria-keyshortcuts')).toBe('Control+K')
    wrapper.unmount()
  })

  it.each([WorkflowState.Queued, WorkflowState.ProcessingDocuments, WorkflowState.Running, WorkflowState.Failed, WorkflowState.Cancelled])(
    'offers no Inia button and no shortcut on a %s report',
    async workflowState => {
      setExecution({ workflowState })
      const wrapper = await mountReport()

      expect(wrapper.find('[data-testid="inia-button"]').exists()).toBe(false)
      expect(press({ key: 'k', metaKey: true }).defaultPrevented).toBe(false)
      await flushPromises()
      expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
      wrapper.unmount()
    },
  )

  it('offers no Inia button where the organization has no Inia', async () => {
    setTenantCapabilities(EVERY_CAPABILITY)
    const wrapper = await mountReport()

    expect(wrapper.find('[data-testid="inia-button"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it.each([
    ['MacIntel', { metaKey: true }],
    ['Win32', { ctrlKey: true }],
  ])('opens the workspace on %s with %o and K, focuses the box and keeps it in the address', async (platform, modifier) => {
    onPlatform(platform)
    const wrapper = await mountReport()

    expect(press({ key: 'k', ...modifier }).defaultPrevented).toBe(true)
    await flushPromises()

    expect(wrapper.find('.workflow-header-section').exists()).toBe(false)
    expect(wrapper.findAll('h1').map(heading => heading.text())).toEqual(['Acme credit review'])
    expect(wrapper.get('[data-testid="inia-panel"]').element.tagName).toBe('SECTION')
    expect(wrapper.get('[data-testid="inia-panel"]').attributes('aria-labelledby')).toBeTruthy()
    expect(document.activeElement).toBe(box())
    expect(route().query.inia).toBe('open')
    expect(wrapper.find('[data-testid="inia-button"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it.each([
    ['MacIntel', { ctrlKey: true }],
    ['Win32', { metaKey: true }],
  ])('leaves the other platform\'s key alone on %s', async (platform, modifier) => {
    onPlatform(platform)
    const wrapper = await mountReport()

    expect(press({ key: 'k', ...modifier }).defaultPrevented).toBe(false)
    await flushPromises()
    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('ignores the shortcut while a dialog is open', async () => {
    const wrapper = await mountReport()
    openLayer()

    expect(press({ key: 'k', metaKey: true }).defaultPrevented).toBe(false)
    await flushPromises()
    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('opens the workspace from the address, so a reload keeps it open', async () => {
    route().query = { inia: 'open' }
    const wrapper = await mountReport()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(true)
    wrapper.unmount()
  })

  it.each([
    ['Escape', () => press({ key: 'Escape' })],
    ['Report', () => document.querySelector<HTMLButtonElement>('[data-testid="inia-back"]')!.click()],
    ['close', () => document.querySelector<HTMLButtonElement>('[data-testid="inia-close"]')!.click()],
  ])('closes the workspace on %s and gives focus back to the Inia button', async (_name, leave) => {
    const wrapper = await mountReport()
    button()!.click()
    await flushPromises()
    expect(document.activeElement).toBe(box())

    leave()
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    expect(wrapper.find('.workflow-header-section').exists()).toBe(true)
    expect(route().query.inia).toBeUndefined()
    expect(document.activeElement).toBe(button())
    wrapper.unmount()
  })

  it('closes on Escape past a closed drawer, which is inert', async () => {
    route().query = { inia: 'open' }
    const wrapper = await mountReport()
    const drawer = document.createElement('div')
    drawer.setAttribute('role', 'dialog')
    drawer.setAttribute('inert', '')
    document.body.appendChild(drawer)

    press({ key: 'Escape' })
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('leaves the workspace open when Escape closes a dialog first', async () => {
    route().query = { inia: 'open' }
    const wrapper = await mountReport()
    openLayer()

    press({ key: 'Escape' })
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('brings selected words with Cmd K as a place named by section and subheading, and outlines the paragraph', async () => {
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    const wrapper = await mountReport({ WorkflowElement: PARAGRAPH })
    const range = document.createRange()
    range.selectNodeContents(document.querySelector('.paragraph-text')!.firstChild!)
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)

    press({ key: 'k', metaKey: true })
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe('“Revenue was” in Capital Adequacy · Net capital')
    expect(box()!.placeholder).toBe('Ask, or say what to change here')
    expect(document.getElementById('subsection-p1')!.classList).toContain('inia-place')
    expect(document.activeElement).toBe(box())

    await wrapper.get('[aria-label="Ask about the whole report instead"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-place"]').exists()).toBe(false)
    expect(box()!.placeholder).toBe('Ask, or tell Inia what to change')
    expect(document.getElementById('subsection-p1')!.classList).not.toContain('inia-place')
    expect(document.activeElement).toBe(box())
    wrapper.unmount()
  })

  it('opens without a place for words selected outside any paragraph', async () => {
    const wrapper = await mountReport({ WorkflowElement: PARAGRAPH })
    const range = document.createRange()
    range.selectNodeContents(document.querySelector('.sidebar-nav')!)
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)

    press({ key: 'k', metaKey: true })
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="inia-place"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('scrolls the place into view as it opens, and puts the reader back where they were as it closes', async () => {
    const main = document.body.appendChild(document.createElement('main'))
    Object.defineProperty(main, 'scrollTop', { value: 320, writable: true })
    const wrapper = factory({ attachTo: main, stubs: { WorkflowElement: PARAGRAPH } })
    await flushPromises()
    const paragraph = document.getElementById('subsection-p1')!
    const scrolled = vi.spyOn(paragraph, 'scrollIntoView')
    const range = document.createRange()
    range.selectNodeContents(document.querySelector('.paragraph-text')!.firstChild!)
    window.getSelection()!.removeAllRanges()
    window.getSelection()!.addRange(range)

    press({ key: 'k', metaKey: true })
    await flushPromises()
    expect(scrolled).toHaveBeenCalledWith({ block: 'center' })
    main.scrollTop = 0

    press({ key: 'Escape' })
    await flushPromises()
    expect(main.scrollTop).toBe(320)
    wrapper.unmount()
  })

  it('closes the workspace, without taking focus to the Inia button, when Feedback is chosen in it', async () => {
    const Popup = defineComponent({
      setup: () => ({ feedback: inject(OPEN_REPORT_FEEDBACK_KEY)! }),
      template: '<button type="button" data-testid="popup-feedback" @click="feedback(\'Revenue was 12m\')">Feedback</button>',
    })
    route().query = { inia: 'open' }
    const wrapper = await mountReport({ WorkflowElement: Popup })

    await wrapper.get('[data-testid="popup-feedback"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    expect(route().query.inia).toBeUndefined()
    expect(wrapper.get('[data-testid="report-feedback"]').element.contains(document.activeElement)).toBe(true)
    wrapper.unmount()
  })

  it('shortens a long quote in the place and never names a paragraph number', async () => {
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    const Popup = defineComponent({
      setup: () => ({ inia: inject(OPEN_INIA_KEY)! }),
      template: '<button type="button" data-testid="popup-inia" @click="inia.open({ quote: \'The firm reported net capital of $421.6m at 30 September, well above the minimum\', paragraphId: \'p1\' })">Inia</button>',
    })
    const wrapper = await mountReport({ WorkflowElement: Popup })

    await wrapper.get('[data-testid="popup-inia"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe('“The firm reported net capital of $421.6m at 30…” in Capital Adequacy · Net capital')
    wrapper.unmount()
  })

  it('opens with the figure and its source page when the page preview asks Inia about it', async () => {
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    const wrapper = await mountReport({ WorkflowElement: PARAGRAPH })
    const fact = document.querySelector<HTMLElement>('fact')!

    window.dispatchEvent(new CustomEvent(INIA_ASK_EVENT, { detail: { fact, page: { documentId: 'doc-1', documentName: 'Annual report.pdf', page: 3 } } }))
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe('“12m” in Capital Adequacy · Net capital, from page 3 of Annual report.pdf')
    expect(document.activeElement).toBe(box())
    wrapper.unmount()
  })

  it.each([
    ['the page of the file the platform names for it', [{ id: 'page-15', pageNumber: 15, filePageNumber: 16 }], 16],
    ['no page when the file has no page of its own for it', [{ id: 'page-15', pageNumber: 15, filePageNumber: 0 }], null],
    ['no page when the page cannot be read', null, null],
  ])('takes, for a citation that knows only the page of the run, %s', async (_name, pages, page) => {
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    getDocumentPagesMock.mockResolvedValue(pages && { value: pages })
    const wrapper = await mountReport({ WorkflowElement: PARAGRAPH })
    const fact = document.querySelector<HTMLElement>('fact')!

    window.dispatchEvent(new CustomEvent(INIA_ASK_EVENT, { detail: { fact, page: { documentId: 'doc-1', documentName: 'FOCUS.pdf', page: 15, runPage: 15 } } }))
    await flushPromises()

    expect(getDocumentPagesMock).toHaveBeenCalledExactlyOnceWith('doc-1', { $filter: 'pageNumber eq 15', $top: 1 })
    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe(`“12m” in Capital Adequacy · Net capital${page ? `, from page ${page} of FOCUS.pdf` : ''}`)
    expect(document.activeElement).toBe(box())
    getDocumentPagesMock.mockReset()
    wrapper.unmount()
  })

  it('opens at once while it looks up the page of the file, says so, and adds the page once it is known', async () => {
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    let answer: (pages: unknown) => void = () => {}
    getDocumentPagesMock.mockImplementation(() => new Promise(resolve => { answer = resolve }))
    const wrapper = await mountReport({ WorkflowElement: PARAGRAPH })
    const ask = async () => {
      window.dispatchEvent(new CustomEvent(INIA_ASK_EVENT, { detail: { fact: document.querySelector('fact')!, page: { documentId: 'doc-1', documentName: 'FOCUS.pdf', page: 15, runPage: 15 } } }))
      await flushPromises()
    }
    await ask()

    expect(document.activeElement).toBe(box())
    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe('“12m” in Capital Adequacy · Net capital Finding the page…')
    answer({ value: [{ id: 'page-15', pageNumber: 15, filePageNumber: 16 }] })
    await flushPromises()
    expect(wrapper.get('[data-testid="inia-place"]').text()).toBe('“12m” in Capital Adequacy · Net capital, from page 16 of FOCUS.pdf')

    await ask()
    wrapper.get<HTMLButtonElement>('[data-testid="inia-place"] button').element.click()
    await flushPromises()
    answer({ value: [{ id: 'page-15', pageNumber: 15, filePageNumber: 16 }] })
    await flushPromises()
    expect(wrapper.find('[data-testid="inia-place"]').exists()).toBe(false)
    getDocumentPagesMock.mockReset()
    wrapper.unmount()
  })

  it('ignores a page preview that asks about a figure outside this report', async () => {
    const wrapper = await mountReport()
    const fact = document.createElement('fact')
    fact.textContent = '12m'
    document.body.appendChild(fact)

    window.dispatchEvent(new CustomEvent(INIA_ASK_EVENT, { detail: { fact, page: { documentId: 'doc-1', documentName: 'Annual report.pdf', page: 3 } } }))
    await flushPromises()

    expect(wrapper.find('[data-testid="inia-panel"]').exists()).toBe(false)
    wrapper.unmount()
  })
})

describe('WorkflowDetails paragraph writes', () => {
  const CHANGED = 'This paragraph changed after you opened it, so it was not removed.'
  const refusal = (title: string) =>
    new AxiosError('Conflict', '409', undefined, undefined, {
      status: 409,
      statusText: 'Conflict',
      data: { title, code: 'ReportParagraph.Changed', baseSha256: 'base-2' },
      headers: {},
      config: { headers: new AxiosHeaders() },
    })

  const reportWithOneParagraph = () => {
    setSections([{ id: 's1', title: 'Summary', paragraphs: [{ id: 'p1', kind: 'Paragraph', content: 'Revenue', baseSha256: 'base-1' }] }])
    return factory()
  }

  afterEach(() => {
    toastMock.mockReset()
    updateParagraphMock.mockReset()
    deleteParagraphMock.mockReset()
  })

  it('sends the base with a save, and hands back nothing when the save is written', async () => {
    updateParagraphMock.mockResolvedValueOnce(undefined)
    const save = reportWithOneParagraph().findComponent({ name: 'WorkflowElement' }).props('onSave') as (
      save: unknown,
    ) => Promise<string | undefined>

    const refused = await save({ id: 'p1', content: 'Revenue grew', baseSha256: 'base-1' })

    expect(refused).toBeUndefined()
    expect(updateParagraphMock).toHaveBeenCalledExactlyOnceWith({
      id: 'exec-1',
      paragraphId: 'p1',
      params: { content: 'Revenue grew', baseSha256: 'base-1' },
    })
  })

  it('keeps a paragraph with an open editor on the page after another window removes it', async () => {
    const wrapper = reportWithOneParagraph()
    wrapper.findComponent({ name: 'WorkflowElement' }).vm.$emit('editing', true)

    setSections([{ id: 's1', title: 'Summary', paragraphs: [{ id: 'p2', kind: 'Paragraph', order: 1, content: 'Other', baseSha256: 'base-2' }] }])
    await flushPromises()

    expect(wrapper.findAllComponents({ name: 'WorkflowElement' }).map(element => element.props('element').id)).toEqual(['p1', 'p2'])
  })

  it('lets a removed paragraph go once its editor has left the page', async () => {
    const wrapper = reportWithOneParagraph()
    const element = wrapper.findComponent({ name: 'WorkflowElement' })
    element.vm.$emit('editing', true)
    element.vm.$emit('editing', false)

    setSections([{ id: 's1', title: 'Summary', paragraphs: [{ id: 'p2', kind: 'Paragraph', order: 1, content: 'Other', baseSha256: 'base-2' }] }])
    await flushPromises()

    expect(wrapper.findAllComponents({ name: 'WorkflowElement' }).map(shown => shown.props('element').id)).toEqual(['p2'])
  })

  it('sends an image on the page’s own origin as a relative address', async () => {
    updateParagraphMock.mockResolvedValueOnce(undefined)
    const save = reportWithOneParagraph().findComponent({ name: 'WorkflowElement' }).props('onSave') as (
      save: unknown,
    ) => Promise<string | undefined>

    await save({ id: 'p1', content: `<p><img src="${window.location.origin}/api/v1/files/42"></p>`, baseSha256: 'base-1' })


    expect(updateParagraphMock).toHaveBeenCalledWith(
      expect.objectContaining({ params: { content: '<p><img src="/api/v1/files/42"></p>', baseSha256: 'base-1' } }),
    )
  })

  it('hands back the platform message when a save is refused', async () => {
    updateParagraphMock.mockRejectedValueOnce(refusal('This paragraph changed after you opened it.'))
    const save = reportWithOneParagraph().findComponent({ name: 'WorkflowElement' }).props('onSave') as (
      save: unknown,
    ) => Promise<string | undefined>

    expect(await save({ id: 'p1', content: 'Mine', baseSha256: 'base-1' })).toEqual({
      message: 'This paragraph changed after you opened it.',
      currentBase: 'base-2',
    })
  })

  it('sends the base of the paragraph with a remove, and shows the message when the remove is refused', async () => {
    deleteParagraphMock.mockRejectedValueOnce(refusal(CHANGED))
    const element = reportWithOneParagraph().findComponent({ name: 'WorkflowElement' })

    element.vm.$emit('remove')
    await flushPromises()

    expect(deleteParagraphMock).toHaveBeenCalledExactlyOnceWith({ id: 'exec-1', paragraphId: 'p1', baseSha256: 'base-1' })
    expect(toastMock).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ description: CHANGED, variant: 'destructive' }))
  })
})

describe('WorkflowDetails changes Inia proposed', () => {
  const english = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })
  const translateKeys = i18n.translate
  const route = () => routeRef.value as { query: Record<string, string> }
  const TWO_SECTIONS = [
    { id: 's1', title: 'Capital Adequacy', paragraphs: [{ id: 'p1', subtitle: 'Net capital', content: '<p>Net capital was $421.6m.</p>' }] },
    { id: 's2', title: 'Liquidity', paragraphs: [{ id: 'p2', subtitle: 'Funding', content: '<p>Funding was $90m.</p>' }] },
  ]
  const item = (paragraphId: string, oldText: string, newText: string) => ({
    id: `item-${paragraphId}`,
    kind: 'paragraph',
    paragraphId,
    oldText,
    newText,
    explanation: 'Took the figure from page 14.',
    sources: [],
  })
  const setConversation = (items: unknown[], state = 'open') => {
    ;(conversationRef.value as { value: unknown }).value = {
      executionId: 'exec-1',
      enabled: true,
      turns: [
        {
          id: 'turn-1',
          number: 1,
          message: 'Fix net capital.',
          status: 'completed',
          answer: 'Done.',
          citations: [],
          steps: [],
          createdAt: '2026-12-09T10:00:00Z',
          proposalSet: { id: 'set-1', state, version: 'v1', summary: '', items },
        },
      ],
    }
  }
  const BOTH = [
    item('p1', '<p>Net capital was $421.6m.</p>', '<p>Net capital was $412.6m.</p>'),
    item('p2', '<p>Funding was $90m.</p>', '<p>Funding was $91m.</p>'),
  ]
  const shownSection = (wrapper: ReturnType<typeof factory>) => wrapper.get('.section-heading').text()
  const count = () => document.querySelector('[data-testid="inia-change-count"]')!.textContent!.trim()
  const previous = () => document.querySelector<HTMLButtonElement>('[data-testid="inia-change-previous"]')!
  const next = () => document.querySelector<HTMLButtonElement>('[data-testid="inia-change-next"]')!
  const changeIsShown = () => document.querySelector('[data-testid="inia-change-views"]') !== null
  const showInReport = (index: number) => document.querySelectorAll<HTMLButtonElement>('[data-testid="inia-set-where"]')[index]!.click()

  beforeEach(() => {
    localStorage.setItem('selectedOrgId', ACTIVE_ORGANIZATION)
    ;(tenantsRef.value as { value: unknown[] }).value = [{ id: ACTIVE_ORGANIZATION, name: 'Acme', capabilities: [...WITH_INIA] }]
    i18n.translate = (key, values) => english.global.t(key, values ?? {})
    setExecution({ title: 'Acme credit review', workflowState: WorkflowState.Draft })
    setSections(TWO_SECTIONS)
    route().query = {}
  })

  afterEach(() => {
    i18n.translate = translateKeys
    ;(conversationRef.value as { value: unknown }).value = undefined
    setSections([])
    localStorage.removeItem('selectedOrgId')
    document.body.innerHTML = ''
  })

  it.each([
    [[BOTH[0]], 'Inia · 1 to review'],
    [BOTH, 'Inia · 2 to review'],
  ])('counts the open changes on the corner button while the workspace is closed', async (items, label) => {
    setConversation(items)
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-button"]').text()).toContain(label)
    wrapper.unmount()
  })

  it('counts nothing to review once the set is accepted', async () => {
    setConversation(BOTH, 'accepted')
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-button"]').text()).not.toContain('to review')
    wrapper.unmount()
  })

  it('drops the marks once a hand edit of the paragraph is saved, and shows why only once the platform calls the set stale', async () => {
    setConversation(BOTH)
    const wrapper = factory({ attachTo: document.body, stubs: { WorkflowElement: false } })
    await flushPromises()
    expect(document.querySelectorAll('#subsection-p1 del, #subsection-p1 ins').length).toBeGreaterThan(0)
    const note = () => document.querySelector('#subsection-p1 [data-testid="inia-change-stale-note"]')
    refetchSectionsMock.mockClear()

    setSections([{ ...TWO_SECTIONS[0], paragraphs: [{ ...TWO_SECTIONS[0]!.paragraphs[0], content: '<p>Net capital was $400m.</p>' }] }, TWO_SECTIONS[1]])
    await flushPromises()

    expect(document.querySelectorAll('#subsection-p1 del, #subsection-p1 ins')).toHaveLength(0)
    expect(note()).toBeNull()
    expect(refetchSectionsMock).toHaveBeenCalledExactlyOnceWith({ cancelRefetch: false })
    expect(wrapper.get('[data-testid="inia-button"]').text()).toContain('Inia · 1 to review')

    setConversation(BOTH, 'stale')
    await flushPromises()

    expect(note()!.textContent!.replace(/\s+/g, ' ').trim()).toBe('Changed since Inia proposed this. The paragraph was edited by hand.')
    wrapper.unmount()
  })

  it('pins the draft above the message box, not on the message, and a change listed in it goes back to its place in the report', async () => {
    setConversation(BOTH)
    route().query = { inia: 'open' }
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()
    next().click()
    await flushPromises()
    next().click()
    await flushPromises()
    expect(shownSection(wrapper)).toBe('Liquidity')

    const bars = document.querySelectorAll('[data-testid="inia-set"]')
    expect(bars).toHaveLength(1)
    expect(bars[0]!.closest('.inia-panel__foot')).not.toBeNull()
    expect(bars[0]!.textContent).toContain('Accept all')
    showInReport(0)
    await flushPromises()

    expect(shownSection(wrapper)).toBe('Capital Adequacy')
    expect(count()).toBe('Change 1 of 2 in the text')
    wrapper.unmount()
  })

  it('takes Next to the first change mark in a paragraph of another section, in the middle of the view, and highlights it', async () => {
    setConversation(BOTH)
    route().query = { inia: 'open' }
    const main = document.body.appendChild(document.createElement('main'))
    const wrapper = factory({ attachTo: main, stubs: { WorkflowElement: false } })
    await flushPromises()
    next().click()
    await flushPromises()
    const scrolled = vi.spyOn(Element.prototype, 'scrollIntoView')

    next().click()
    await vi.waitFor(() => expect(scrolled).toHaveBeenCalled())

    const mark = document.querySelector<HTMLElement>('#subsection-p2 .change-marks del, #subsection-p2 .change-marks ins')!
    expect(shownSection(wrapper)).toBe('Liquidity')
    expect(scrolled.mock.contexts.at(-1)).toBe(mark)
    expect(scrolled).toHaveBeenLastCalledWith({ behavior: 'smooth', block: 'center' })
    expect(mark.classList).toContain('inia-change-flash')
    scrolled.mockRestore()
    wrapper.unmount()
  })

  it('shows every change as Changes, New text or Original from the switch at the top of the report, and the stepper still goes to each change', async () => {
    setConversation(BOTH)
    route().query = { inia: 'open' }
    const wrapper = factory({ attachTo: document.body, stubs: { WorkflowElement: false } })
    await flushPromises()
    const view = (name: string) => document.querySelector<HTMLButtonElement>(`[data-testid="inia-change-view-${name}"]`)!
    const shownText = (paragraphId: string) => document.querySelector(`#subsection-${paragraphId} .inia-change .workflow-content-text`)!.textContent!.trim()
    expect(document.querySelector('[data-testid="inia-change-views"]')!.getAttribute('aria-label')).toBe('Show the changes in the report as')
    expect(view('changes').getAttribute('aria-pressed')).toBe('true')
    expect(document.querySelector('#subsection-p1 del')!.textContent).toBe('removed: $421.6m')

    view('new').click()
    await flushPromises()

    expect(view('new').getAttribute('aria-pressed')).toBe('true')
    expect(view('changes').getAttribute('aria-pressed')).toBe('false')
    expect(document.querySelector('#subsection-p1 del')).toBeNull()
    expect(document.querySelector('#subsection-p1 ins')!.textContent).toBe('added: $412.6m')

    view('original').click()
    await flushPromises()

    expect(document.querySelectorAll('#subsection-p1 del, #subsection-p1 ins')).toHaveLength(0)
    expect(shownText('p1')).toBe('Net capital was $421.6m.')

    next().click()
    await flushPromises()
    next().click()
    await flushPromises()

    expect(count()).toBe('Change 2 of 2 in the text')
    expect(shownSection(wrapper)).toBe('Liquidity')
    expect(shownText('p2')).toBe('Funding was $90m.')
    expect(view('original').getAttribute('aria-pressed')).toBe('true')
    wrapper.unmount()
  })

  it('steps through the changes across two sections, switching section, and stops at each end', async () => {
    setConversation(BOTH)
    route().query = { inia: 'open' }
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()

    expect(count()).toBe('Change 1 of 2 in the text')
    expect(previous().getAttribute('aria-disabled')).toBe('true')
    expect(next().getAttribute('aria-disabled')).toBeNull()
    expect(previous().getAttribute('aria-label')).toBe('Previous change')

    next().click()
    await flushPromises()

    expect(count()).toBe('Change 1 of 2 in the text')
    expect(shownSection(wrapper)).toBe('Capital Adequacy')

    next().click()
    await flushPromises()

    expect(count()).toBe('Change 2 of 2 in the text')
    expect(shownSection(wrapper)).toBe('Liquidity')
    expect(next().getAttribute('aria-disabled')).toBe('true')

    next().click()
    await flushPromises()
    expect(count()).toBe('Change 2 of 2 in the text')

    previous().click()
    await flushPromises()
    expect(count()).toBe('Change 1 of 2 in the text')
    expect(shownSection(wrapper)).toBe('Capital Adequacy')
    wrapper.unmount()
  })

  it('goes to a change from its row in the draft bar, and the stepper at the top counts from it', async () => {
    setConversation(BOTH)
    route().query = { inia: 'open' }
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()

    showInReport(1)
    await flushPromises()

    expect(shownSection(wrapper)).toBe('Liquidity')
    expect(count()).toBe('Change 2 of 2 in the text')
    expect(next().getAttribute('aria-disabled')).toBe('true')

    previous().click()
    await flushPromises()

    expect(shownSection(wrapper)).toBe('Capital Adequacy')
    expect(count()).toBe('Change 1 of 2 in the text')
    wrapper.unmount()
  })

  it('offers the view switch and no stepper for one change', async () => {
    setConversation([BOTH[0]])
    route().query = { inia: 'open' }
    const wrapper = factory({ attachTo: document.body })
    await flushPromises()

    expect(document.querySelector('[data-testid="inia-change-views"]')).not.toBeNull()
    expect(document.querySelector('[data-testid="inia-change-stepper"]')).toBeNull()
    expect(document.querySelector('[data-testid="inia-change-next"]')).toBeNull()
    wrapper.unmount()
  })

  it('on a narrow screen, closes the panel over the report on each change it goes to, and hands focus to the Inia button, which says where the reader is', async () => {
    const original = window.matchMedia
    window.matchMedia = ((query: string) => ({
      matches: query.includes('max-width: 767px'),
      media: query,
      addEventListener: () => {},
      removeEventListener: () => {},
    })) as unknown as typeof window.matchMedia
    try {
      setConversation(BOTH)
      route().query = { inia: 'open' }
      const wrapper = factory({ attachTo: document.body })
      await flushPromises()

      showInReport(0)
      await flushPromises()

      expect(route().query.inia).toBeUndefined()
      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      const button = wrapper.get('[data-testid="inia-button"]')
      expect(document.activeElement).toBe(button.element)
      expect(button.text()).toContain('Inia · change 1 of 2 to review')

      await button.trigger('click')
      await flushPromises()
      expect(count()).toBe('Change 1 of 2 in the text')
      showInReport(1)
      await flushPromises()

      expect(route().query.inia).toBeUndefined()
      expect(shownSection(wrapper)).toBe('Liquidity')
      expect(document.activeElement).toBe(wrapper.get('[data-testid="inia-button"]').element)
      expect(wrapper.get('[data-testid="inia-button"]').text()).toContain('Inia · change 2 of 2 to review')
      wrapper.unmount()
    } finally {
      window.matchMedia = original
    }
  })

  describe('when an answer arrives', () => {
    const P1 = item('p1', '<p>Net capital was $421.6m.</p>', '<p>Net capital was $412.6m.</p>')
    const P2 = item('p2', '<p>Funding was $90m.</p>', '<p>Funding was $91m.</p>')
    const list = (ids: string[]) => {
      ;(conversationListRef.value as { value: unknown[] }).value = ids.map(conversationId => ({
        id: conversationId,
        firstMessage: 'Fix it.',
        messageCount: 2,
        startedAt: '2026-12-09T10:00:00Z',
        answering: false,
      }))
    }
    const turnOf = (id: string, status: string, setId: string, setState: string, items: unknown[]) => ({
      id,
      number: id.endsWith('1') ? 1 : 2,
      message: 'Fix it.',
      status,
      answer: status === 'completed' ? 'Done.' : null,
      citations: [],
      steps: [],
      createdAt: '2026-12-09T10:00:00Z',
      proposalSet: { id: setId, state: setState, version: 'v1', summary: '', items },
    })
    // A read of the conversation: the turn before the answer, and the answer in `status`.
    const read = (
      status: string,
      before: unknown[],
      after: unknown[],
      { conversation = 'c1', setState = 'open', fresh = true }: { conversation?: string; setState?: string; fresh?: boolean } = {},
    ) => {
      ;(conversationRef.value as { value: unknown }).value = {
        id: conversation,
        executionId: 'exec-1',
        enabled: true,
        turns: [
          turnOf(`${conversation}-turn-1`, 'completed', `${conversation}-set`, setState, before),
          turnOf(`${conversation}-turn-2`, status, `${conversation}-set`, setState, after),
        ],
      }
      ;(conversationUpdatedAtRef.value as { value: number }).value = fresh ? Date.now() : 1
    }
    const mountOpen = async () => {
      route().query = { inia: 'open' }
      const wrapper = factory({ attachTo: document.body })
      await flushPromises()
      return wrapper
    }
    const answer = async (before: unknown[], after: unknown[], options: { setState?: string } = {}) => {
      read('running', before, before)
      const wrapper = await mountOpen()
      read('running', before, before)
      await flushPromises()
      read('completed', before, after, options)
      await settled()
      return wrapper
    }
    const settled = async () => {
      await flushPromises()
      await new Promise(resolve => setTimeout(resolve))
      await flushPromises()
    }

    beforeEach(() => {
      list(['c1'])
      ;(conversationUpdatedAtRef.value as { value: number }).value = 0
    })

    afterEach(() => {
      list([])
    })

    const reviewToLast = async () => {
      read('completed', [P1, P2], [P1, P2], { fresh: false })
      const wrapper = await mountOpen()
      showInReport(1)
      await flushPromises()
      expect(count()).toBe('Change 2 of 2 in the text')
      return wrapper
    }
    const expectFreshStepper = () => {
      expect(count()).toBe('Change 1 of 2 in the text')
      expect(next().getAttribute('aria-disabled')).toBeNull()
    }

    it('starts the stepper again in another conversation, after a review in this one', async () => {
      const wrapper = await reviewToLast()

      list(['c2', 'c1'])
      read('completed', [P1, P2], [P1, P2], { conversation: 'c2', fresh: false })
      await flushPromises()

      expectFreshStepper()
      next().click()
      await flushPromises()
      expect(count()).toBe('Change 1 of 2 in the text')
      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      wrapper.unmount()
    })

    it('starts the stepper again on a new draft, after a review of the last one', async () => {
      const wrapper = await reviewToLast()

      ;(conversationRef.value as { value: unknown }).value = {
        id: 'c1',
        executionId: 'exec-1',
        enabled: true,
        turns: [turnOf('c1-turn-1', 'completed', 'c1-set', 'accepted', [P1, P2]), turnOf('c1-turn-2', 'completed', 'c1-next', 'open', [P1, P2])],
      }
      await flushPromises()

      expectFreshStepper()
      wrapper.unmount()
    })

    it('goes to the first change the answer made, switching section, and the stepper counts from it', async () => {
      const wrapper = await answer([P1], [P1, P2])

      expect(shownSection(wrapper)).toBe('Liquidity')
      expect(count()).toBe('Change 2 of 2 in the text')
      wrapper.unmount()
    })

    it('goes to a change the answer replaced', async () => {
      const wrapper = await answer([P1, P2], [P1, { ...P2, newText: '<p>Funding was $92m.</p>' }])

      expect(shownSection(wrapper)).toBe('Liquidity')
      expect(count()).toBe('Change 2 of 2 in the text')
      wrapper.unmount()
    })

    const editIn = async (wrapper: ReturnType<typeof factory>, text: string) => {
      ;(wrapper.get('#subsection-p1 button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
      await flushPromises()
      const editor = wrapper.getComponent(TiptapEditor)
      editor.vm.$emit('update:modelValue', text)
      await flushPromises()
    }
    const typedText = (wrapper: ReturnType<typeof factory>) => wrapper.getComponent(TiptapEditor).props('modelValue')
    const mountEditable = async () => {
      route().query = { inia: 'open' }
      const wrapper = factory({ attachTo: document.body, stubs: { WorkflowElement: false, AiPanel: defineComponent({ template: '<i />' }) } })
      await flushPromises()
      return wrapper
    }

    it('leaves the report where it is, and the typed text in its editor, when an answer arrives while a paragraph is being edited', async () => {
      read('running', [P2], [P2])
      const wrapper = await mountEditable()
      read('running', [P2], [P2])
      await flushPromises()
      await editIn(wrapper, '<p>Typed for minutes.</p>')

      read('completed', [P2], [{ ...P2, newText: '<p>Funding was $92m.</p>' }])
      await settled()

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')
      expect(document.querySelectorAll('[data-testid="inia-set-change"]')).toHaveLength(1)
      wrapper.unmount()
    })

    it.each<[string, (wrapper: ReturnType<typeof factory>) => void]>([
      ['a click on another section', wrapper => (wrapper.findAll('.nav-section-link')[1]!.element as HTMLElement).click()],
      ['a click on a subsection', wrapper => (wrapper.findAll('.subsection-link')[1]!.element as HTMLElement).click()],
      ['the stepper', () => next().click()],
      ['a change listed in the draft', () => showInReport(0)],
    ])('keeps the typed text through %s, says where it is, and goes back to it', async (_name, leave) => {
      const outlook = item('p3', '<p>The outlook is 2%.</p>', '<p>The outlook is 3%.</p>')
      setSections([TWO_SECTIONS[0], { ...TWO_SECTIONS[1], paragraphs: [...TWO_SECTIONS[1]!.paragraphs, { id: 'p3', subtitle: 'Outlook', content: outlook.oldText }] }])
      read('completed', [P2, outlook], [P2, outlook], { fresh: false })
      const wrapper = await mountEditable()
      await editIn(wrapper, '<p>Typed for minutes.</p>')
      const notice = () => wrapper.get('[data-testid="kept-edits"]')
      expect(notice().attributes('role')).toBe('status')
      expect(notice().text()).toBe('')

      leave(wrapper)
      await vi.waitFor(() => expect(shownSection(wrapper)).toBe('Liquidity'))

      expect(notice().text()).toContain('Your edit in Capital Adequacy is not saved yet. The text you typed is kept.')
      const back = notice().get('button')
      expect(back.text()).toBe('Go to your edit')
      expect(back.attributes('aria-label')).toBe('Go to your edit in Capital Adequacy')

      back.element.click()
      await settled()

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')
      expect(notice().text()).toBe('')
      await vi.waitFor(() => expect(wrapper.get('#subsection-p1').element.contains(document.activeElement)).toBe(true))
      wrapper.unmount()
    })

    it('makes Ask Inia to try again wait with Send while Inia answers in another conversation', async () => {
      const workbook = { documentId: 'wb-1', name: 'Spread.xlsx', paragraphIds: [], checked: true, passed: false, recalculated: true, pendingDocumentId: null, cells: [], movedResultCount: 0, movedResults: [], keptCells: [], headline: [] }
      read('completed', [], [{ ...P1, id: 'item-wb', kind: 'workbook', paragraphId: '', workbook }], { fresh: false })
      const wrapper = await mountOpen()
      const waits = (testId: string) => wrapper.get(`[data-testid="${testId}"]`).attributes('aria-disabled')
      expect([waits('inia-set-retry'), waits('inia-send')]).toEqual([undefined, undefined])

      const listed = conversationListRef.value as { value: unknown[] }
      listed.value = [...listed.value, { id: 'c2', firstMessage: 'Other.', messageCount: 1, startedAt: '2026-12-09T10:00:00Z', answering: true }]
      await flushPromises()

      expect([waits('inia-set-retry'), waits('inia-send')]).toEqual(['true', 'true'])
      const line = document.getElementById(wrapper.get('[data-testid="inia-set-retry"]').attributes('aria-describedby')!)
      expect(line!.textContent).toContain('Inia is answering in another of your conversations.')
      wrapper.unmount()
    })

    it('says nothing about an editor left open with nothing typed in it', async () => {
      const wrapper = await mountEditable()
      ;(wrapper.get('#subsection-p1 button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
      await flushPromises()
      ;(wrapper.findAll('.nav-section-link')[1]!.element as HTMLElement).click()
      await settled()

      expect(wrapper.get('[data-testid="kept-edits"]').text()).toBe('')
      wrapper.unmount()
    })

    it('goes back to a kept edit of a paragraph whose text a colleague cleared meanwhile', async () => {
      const wrapper = await mountEditable()
      await editIn(wrapper, '<p>Typed for minutes.</p>')
      ;(wrapper.findAll('.nav-section-link')[1]!.element as HTMLElement).click()
      await settled()
      setSections([{ ...TWO_SECTIONS[0], paragraphs: [{ ...TWO_SECTIONS[0]!.paragraphs[0], content: '' }] }, TWO_SECTIONS[1]])
      await flushPromises()

      wrapper.get('[data-testid="kept-edits"]').get('button').element.click()
      await settled()

      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')
      wrapper.unmount()
    })

    it.each([
      ['takes the base of the saved text for the next save', '<p>First words.</p>', 'base-2'],
      ['keeps the base it sent when a colleague wrote right after, so the next save cannot replace their text unseen', '<p>Their words.</p>', 'base-1'],
    ])('when more is typed while a save runs, %s', async (_name, inReport, base) => {
      const withContent = (content: string, baseSha256: string) => [{ ...TWO_SECTIONS[0], paragraphs: [{ ...TWO_SECTIONS[0]!.paragraphs[0], content, baseSha256 }] }, TWO_SECTIONS[1]]
      setSections(withContent('<p>Net capital was $421.6m.</p>', 'base-1'))
      const wrapper = await mountEditable()
      await editIn(wrapper, '<p>First words.</p>')
      let written: () => void = () => {}
      updateParagraphMock.mockImplementationOnce(() => new Promise<void>(resolve => { written = resolve })).mockResolvedValue(undefined)
      refetchSectionsMock.mockResolvedValue({ data: withContent(inReport, 'base-2'), isError: false })
      const save = () => wrapper.findAll('#subsection-p1 button').find(button => button.text() === 'Save')!.element as HTMLButtonElement
      save().click()
      await flushPromises()
      wrapper.getComponent(TiptapEditor).vm.$emit('update:modelValue', '<p>First words, and more.</p>')
      written()
      await settled()

      expect(typedText(wrapper)).toBe('<p>First words, and more.</p>')
      save().click()
      await settled()
      expect(updateParagraphMock).toHaveBeenLastCalledWith({ id: 'exec-1', paragraphId: 'p1', params: { content: '<p>First words, and more.</p>', baseSha256: base } })
      updateParagraphMock.mockReset()
      refetchSectionsMock.mockReset()
      wrapper.unmount()
    })

    it('asks before the reader leaves the report with text they typed, naming its section, and not when they typed nothing', async () => {
      leaveGuards.length = 0
      const wrapper = await mountEditable()
      const leaving = leaveGuards.at(-1)!
      const dialog = () => document.querySelector<HTMLElement>('[role="alertdialog"]')
      const choose = (name: string) => [...dialog()!.querySelectorAll('button')].find(button => button.textContent!.trim() === name)!.click()
      expect(leaving()).toBe(true)
      ;(wrapper.get('#subsection-p1 button[aria-label="Edit paragraph"]').element as HTMLButtonElement).click()
      await flushPromises()
      expect(leaving()).toBe(true)
      wrapper.getComponent(TiptapEditor).vm.$emit('update:modelValue', '<p>Typed for minutes.</p>')
      await flushPromises()

      const first = leaving() as Promise<boolean>
      await flushPromises()
      expect(dialog()!.textContent).toContain('Leave without saving?')
      expect(dialog()!.textContent).toContain('Your edit in Capital Adequacy is not saved. If you leave the report, the text you typed is lost.')
      await vi.waitFor(() => expect(document.activeElement?.textContent?.trim()).toBe('Stay on the report'))
      choose('Stay on the report')
      expect(await first).toBe(false)
      await flushPromises()
      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')

      const second = leaving() as Promise<boolean>
      await flushPromises()
      choose('Leave without saving')
      expect(await second).toBe(true)
      wrapper.unmount()
    })

    it('keeps the typed text through a data output, with no error', async () => {
      const errors = vi.spyOn(console, 'error').mockImplementation(() => {})
      const warnings = vi.spyOn(console, 'warn').mockImplementation(() => {})
      setDataOutputs([{ name: 'Figures', data: { total: 1 }, citations: [], citedSourcesByBlock: [] }])
      const wrapper = await mountEditable()
      await editIn(wrapper, '<p>Typed for minutes.</p>')
      warnings.mockClear()

      ;(wrapper.get('.nav-data-group .nav-section-link').element as HTMLElement).click()
      await settled()
      expect(wrapper.find('.data-output-panel').exists()).toBe(true)
      expect(errors).not.toHaveBeenCalled()
      expect(warnings.mock.calls.flat().filter(text => String(text).includes('Unhandled error'))).toEqual([])
      wrapper.get('[data-testid="kept-edits"]').get('button').element.click()
      await settled()

      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')
      setDataOutputs([])
      errors.mockRestore()
      warnings.mockRestore()
      wrapper.unmount()
    })

    it('keeps a paragraph another window removes while its edit is kept in a section the reader left', async () => {
      const wrapper = await mountEditable()
      await editIn(wrapper, '<p>Typed for minutes.</p>')
      ;(wrapper.findAll('.nav-section-link')[1]!.element as HTMLElement).click()
      await settled()

      setSections([{ ...TWO_SECTIONS[0], paragraphs: [{ id: 'p3', subtitle: 'Other', order: 1, content: '<p>Other</p>' }] }, TWO_SECTIONS[1]])
      await flushPromises()
      wrapper.get('[data-testid="kept-edits"]').get('button').element.click()
      await settled()

      expect(typedText(wrapper)).toBe('<p>Typed for minutes.</p>')
      wrapper.unmount()
    })

    describe('on a paragraph a colleague edited since the report was opened', () => {
      const NEWER = [TWO_SECTIONS[0], { ...TWO_SECTIONS[1], paragraphs: [{ ...TWO_SECTIONS[1]!.paragraphs[0], content: '<p>Funding was $95m.</p>' }] }]
      const ON_NEWER = item('p2', '<p>Funding was $95m.</p>', '<p>Funding was $96m.</p>')

      afterEach(() => {
        refetchSectionsMock.mockReset()
      })

      it('reads the report again, then goes to the change and shows it', async () => {
        read('running', [], [])
        const wrapper = await mountOpen()
        read('running', [], [])
        await flushPromises()
        refetchSectionsMock.mockImplementation(async () => {
          await new Promise(resolve => setTimeout(resolve))
          setSections(NEWER)
        })

        read('completed', [], [ON_NEWER])
        await flushPromises()
        expect(document.querySelector('[data-testid="inia-change-stale-note"]')).toBeNull()
        await vi.waitFor(() => expect(shownSection(wrapper)).toBe('Liquidity'))

        expect(refetchSectionsMock).toHaveBeenCalledWith()
        expect(changeIsShown()).toBe(true)
        wrapper.unmount()
      })

      it('reads the report again for a conversation opened after its answer arrived', async () => {
        refetchSectionsMock.mockImplementation(async () => setSections(NEWER))
        read('completed', [], [ON_NEWER], { fresh: false })
        const wrapper = await mountOpen()

        expect(changeIsShown()).toBe(true)
        wrapper.unmount()
      })

      describe('when reading the report again fails', () => {
        const notShown = () => document.querySelector('[data-testid="inia-set-unread"]')?.textContent?.trim()
        const readAgain = () => document.querySelector<HTMLButtonElement>('[data-testid="inia-set-read-again"]')
        const acceptAll = () => document.querySelector('[data-testid="inia-set-accept"]')
        const failRead = () => {
          ;(sectionsErrorRef.value as { value: unknown }).value = new Error('offline')
          return Promise.resolve({ isError: true })
        }

        afterEach(() => {
          ;(sectionsErrorRef.value as { value: unknown }).value = null
        })

        it('says so, offers no Accept all for changes it has not shown, and shows them once a retry reads the report', async () => {
          refetchSectionsMock.mockImplementation(failRead)
          read('completed', [], [ON_NEWER], { fresh: false })
          const wrapper = await mountOpen()

          await vi.waitFor(() => expect(notShown()).toBe('The report could not be read again, so these changes are not shown in it and cannot be accepted yet.'))
          expect(acceptAll()).toBeNull()
          expect(readAgain()!.textContent!.trim()).toBe('Read the report again')

          let finish: () => void = () => {}
          refetchSectionsMock.mockImplementation(() => new Promise(resolve => {
            ;(sectionsFetchingRef.value as { value: boolean }).value = true
            finish = () => {
              ;(sectionsErrorRef.value as { value: unknown }).value = null
              ;(sectionsFetchingRef.value as { value: boolean }).value = false
              setSections(NEWER)
              resolve({ isError: false })
            }
          }))
          readAgain()!.focus()
          readAgain()!.click()
          await flushPromises()
          expect(notShown()).toBe('Reading the report again to show these changes in it.')
          expect(readAgain()!.getAttribute('aria-disabled')).toBe('true')
          finish()
          await settled()

          await vi.waitFor(() => expect(notShown()).toBeUndefined())
          expect(changeIsShown()).toBe(true)
          expect(acceptAll()).not.toBeNull()
          await vi.waitFor(() => expect(document.activeElement).toBe(acceptAll()))
          wrapper.unmount()
        })

        it('reads the report again for the same changes when the conversation is read next', async () => {
          refetchSectionsMock.mockImplementation(failRead)
          read('completed', [], [ON_NEWER], { fresh: false })
          const wrapper = await mountOpen()
          expect(refetchSectionsMock).toHaveBeenCalledTimes(1)
          await settled()

          read('completed', [], [ON_NEWER], { fresh: false })
          await flushPromises()

          expect(refetchSectionsMock).toHaveBeenCalledTimes(2)
          wrapper.unmount()
        })

        it('offers no Accept all either when the report it read still differs from the text the changes were made on', async () => {
          refetchSectionsMock.mockResolvedValue({ isError: false })
          read('completed', [], [ON_NEWER], { fresh: false })
          const wrapper = await mountOpen()

          await vi.waitFor(() => expect(notShown()).toBe('These changes were made on a newer text than the report shows, so they are not shown in it and cannot be accepted yet.'))
          expect(acceptAll()).toBeNull()
          expect(readAgain()).not.toBeNull()
          wrapper.unmount()
        })
      })

      it('keeps the report on the page when reading it again fails', async () => {
        const wrapper = await mountOpen()
        ;(sectionsErrorRef.value as { value: unknown }).value = new Error('offline')
        await flushPromises()

        expect(shownSection(wrapper)).toBe('Capital Adequacy')
        ;(sectionsErrorRef.value as { value: unknown }).value = null
        wrapper.unmount()
      })
    })

    it('stays where the reader is when the answer changed nothing', async () => {
      const wrapper = await answer([P2], [P2])

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      wrapper.unmount()
    })

    it('stays where the reader is when the draft was discarded while the answer ran', async () => {
      const wrapper = await answer([P1], [P1, P2], { setState: 'discarded' })

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      wrapper.unmount()
    })

    it('does not go to a change again when the report is opened again after the answer', async () => {
      const first = await answer([P1], [P1, P2])
      expect(shownSection(first)).toBe('Liquidity')
      first.unmount()

      const again = await mountOpen()

      expect(shownSection(again)).toBe('Capital Adequacy')
      again.unmount()
    })

    it('does not go to earlier changes of another conversation opened while an answer runs', async () => {
      read('running', [P1], [P1])
      const wrapper = await mountOpen()
      read('running', [P1], [P1])
      await flushPromises()

      list(['c2', 'c1'])
      read('running', [P1], [P1], { conversation: 'c2', fresh: false })
      await flushPromises()
      read('completed', [P1], [P1, P2], { conversation: 'c2' })
      await flushPromises()

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      wrapper.unmount()
    })

    it('does not start from cached data of a conversation that was still working when it opened', async () => {
      read('completed', [P1], [P1])
      const wrapper = await mountOpen()

      list(['c2', 'c1'])
      await flushPromises()
      read('running', [P1], [P1], { conversation: 'c2', fresh: false })
      await flushPromises()
      read('completed', [P1], [P1, P2], { conversation: 'c2' })
      await flushPromises()

      expect(shownSection(wrapper)).toBe('Capital Adequacy')
      wrapper.unmount()
    })

    it('leaves the report alone on a narrow screen, where the panel covers it', async () => {
      const original = window.matchMedia
      window.matchMedia = ((query: string) => ({
        matches: query.includes('max-width: 767px'),
        media: query,
        addEventListener: () => {},
        removeEventListener: () => {},
      })) as unknown as typeof window.matchMedia
      try {
        const wrapper = await answer([P1], [P1, P2])

        expect(shownSection(wrapper)).toBe('Capital Adequacy')
        expect(route().query.inia).toBe('open')
        wrapper.unmount()
      } finally {
        window.matchMedia = original
      }
    })
  })
})

