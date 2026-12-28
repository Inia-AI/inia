import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ref, shallowRef } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportConversation, ReportConversationSummary, ReportProposalItem, ReportTurn } from '@/api/reportConversation/schema'
import { TURN_POLL_INTERVAL_MS } from '@/api/reportConversation'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import { clearAuthToken, setAuthToken } from '@/test/helpers/jwt'
import { cssRules } from '@/test/helpers/cssRules'
import { sourceOf } from '@/test/helpers/sourceFiles'
import { retryUnlessClientError } from '@/lib/queryRetry'
import { PAGE_PREVIEW_EVENT, type PagePreviewEventDetail } from '@/utils/pagePreviewEvents'
import type { IniaDraft, IniaPlace } from '@/lib/iniaWorkspace'
import { INIA_REVIEW_KEY, type IniaReview, type ProposalSetEntry } from '@/lib/proposalSets'
import IniaPanel from './IniaPanel.vue'

const ME = 'user-1'
const CONVERSATIONS_URL = 'api/v1/workflow-reports/exec-1/conversations'
const CONVERSATION_URL = `${CONVERSATIONS_URL}/c-1`
const MESSAGES_URL = `${CONVERSATION_URL}/messages`
const RUN_NOT_COMPLETED =
  "Inia answers questions on a completed report, and this report's run has not completed. Ask again when the report is ready to review."
const ALREADY_RUNNING = 'Another message in this conversation has not been answered yet. Wait for its answer, then send yours.'
const PARAGRAPH_NOT_FOUND =
  'The paragraph your message points at is not in this report. Select the text in the report again, then send the message.'
const INIA_OFF = 'Inia is not available on this deployment. Ask your administrator to turn Inia on.'
const CONTENT_HIDDEN = "This report's content is hidden from you. Ask an administrator for access."
const FAILED_REASON = 'Inia could not finish this answer. Send your message again.'
const CANCELLED_REASON = 'This message was stopped before Inia answered. Send it again to ask Inia.'
const SPENDING_REASON = 'Inia reached the spending limit for one message before answering. Ask a narrower question.'
const TIME_REASON = 'Inia reached the time limit for one message before answering. Ask a narrower question.'
const REFUSED_REASON = 'Inia declined this message. Reword it and send it again.'
const BUSY_LINE = 'Inia is answering. Stop it, or wait to send.'
const PARAGRAPH_PLACE: IniaPlace = { quote: '$421.6m', paragraphId: 'p-net' }
const PLACE_LABEL = '“$421.6m” in Capital Adequacy · Net capital'

const turn = (overrides: Partial<ReportTurn> = {}): ReportTurn => ({
  id: 'turn-1',
  number: 1,
  message: 'Where does net capital come from?',
  place: null,
  status: 'completed',
  reason: null,
  answer: 'Line 3750 gives net capital of $412,618,000.',
  citations: [],
  step: null,
  steps: [],
  createdAt: '2026-12-09T10:00:00Z',
  completedAt: '2026-12-09T10:01:00Z',
  ...overrides,
})

const conversationOf = (...turns: ReportTurn[]): ReportConversation => ({ id: 'c-1', executionId: 'exec-1', enabled: true, turns })

const summary = (overrides: Partial<ReportConversationSummary> = {}): ReportConversationSummary => ({
  id: 'c-1',
  firstMessage: null,
  messageCount: 0,
  startedAt: '2026-12-09T09:00:00Z',
  answering: false,
  ...overrides,
})

let thread: ReportConversation
let conversations: ReportConversationSummary[]
let otherThreads: Record<string, ReportConversation>
let onPost: (request: Sent) => Answer
let sent: Sent[]
let wrapper: VueWrapper | null = null
let draft: IniaDraft
const changes = shallowRef<ProposalSetEntry | null>(null)
const review: IniaReview = {
  executionId: 'exec-1',
  conversationId: () => 'c-1',
  changeAt: () => null,
  entryOf: () => changes.value,
  currentContentOf: () => null,
  goToParagraph: () => {},
  draft: () => changes.value,
  changeView: () => 'changes',
  unreadOf: () => null,
  readAgain: async () => {},
}

const answer = (request: Sent): Answer => {
  if (request.method === 'GET' && request.url === CONVERSATION_URL) {
    return { status: 200, data: thread }
  }
  if (request.method === 'GET' && request.url === CONVERSATIONS_URL) {
    return { status: 200, data: conversations }
  }
  if (request.method === 'GET' && request.url.startsWith(`${CONVERSATIONS_URL}/`)) {
    return { status: 200, data: otherThreads[request.url.slice(CONVERSATIONS_URL.length + 1)] }
  }
  return onPost(request)
}

const mountPanel = async (place: IniaPlace | null = null, placeLabel: string | null = null) => {
  draft = { text: ref(''), problem: ref(''), place: ref(place) }
  wrapper = mount(IniaPanel, {
    attachTo: document.body,
    props: { executionId: 'exec-1', draft, placeLabel },
    global: {
      provide: { [INIA_REVIEW_KEY as symbol]: review },
      plugins: [
        [VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: retryUnlessClientError, retryDelay: 0 } } }) }],
        createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false }),
      ],
    },
  })
  await flushPromises()
  return wrapper
}

const box = () => wrapper!.get<HTMLTextAreaElement>('[data-testid="inia-box"]')
const sendButton = () => wrapper!.get<HTMLButtonElement>('[data-testid="inia-send"]')
const problem = () => wrapper!.get('[data-testid="inia-problem"]')
const live = () => wrapper!.get('[data-testid="inia-live"]')
const posts = () => sent.filter(request => request.method === 'POST')
const gets = () => sent.filter(request => request.method === 'GET')

const typeAndPressEnter = async (text: string) => {
  await box().setValue(text)
  await box().trigger('keydown', { key: 'Enter' })
  await flushPromises()
}

const holdPosts = () => {
  let release: () => void = () => {}
  const held = new Promise<void>(resolve => {
    release = resolve
  })
  const adapter = API.ReportConversation.service.instance.defaults.adapter as (config: unknown) => Promise<unknown>
  API.ReportConversation.service.instance.defaults.adapter = async config => {
    if ((config as { method?: string }).method === 'post') {
      await held
    }
    return adapter(config) as never
  }
  return () => release()
}

describe('IniaPanel', () => {
  beforeEach(() => {
    setAuthToken({ role: 'User', sub: ME })
    thread = conversationOf()
    conversations = [summary()]
    otherThreads = {}
    localStorage.clear()
    onPost = request => {
      const created = turn({ id: 'turn-new', message: (request.body as { message: string }).message, status: 'waiting', answer: null, completedAt: null })
      thread = conversationOf(...thread.turns, created)
      return { status: 202, data: created }
    }
    sent = answerService(API.ReportConversation.service.instance, request => answer(request))
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    changes.value = null
    clearAuthToken()
    vi.useRealTimers()
  })

  it('sends the text and the place on Enter, shows the message once with its place, and keeps focus in the box', async () => {
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)
    const release = holdPosts()

    await box().setValue('Where does this come from?')
    await box().trigger('keydown', { key: 'Enter' })

    const shown = wrapper!.findAll('[data-testid="inia-turn"]')
    expect(shown).toHaveLength(1)
    expect(shown[0]!.text()).toContain('Where does this come from?')
    expect(shown[0]!.get('[data-testid="inia-turn-place"]').text()).toBe(PLACE_LABEL)
    expect(live().text()).toBe('Sending')
    expect(box().element.value).toBe('')
    release()
    await flushPromises()

    expect(posts()).toEqual([
      expect.objectContaining({ url: MESSAGES_URL, body: { message: 'Where does this come from?', place: { paragraphId: 'p-net', quote: '$421.6m' } } }),
    ])
    expect(wrapper!.findAll('[data-testid="inia-turn"]')).toHaveLength(1)
    expect(document.activeElement).toBe(box().element)
  })

  it('starts a new line on Shift+Enter without sending', async () => {
    await mountPanel()

    await box().setValue('First line')
    await box().trigger('keydown', { key: 'Enter', shiftKey: true })
    await flushPromises()

    expect(posts()).toEqual([])
  })

  it('turns Send into Stop in the same place while a message works, with the reason on one line above the box', async () => {
    thread = conversationOf(turn({ status: 'running', step: 'Reading FOCUS Part II.pdf, page 14', steps: ['Reading FOCUS Part II.pdf, page 14'], answer: null }))
    await mountPanel()

    const stop = sendButton()
    expect(stop.attributes('data-action')).toBe('stop')
    expect(stop.attributes('aria-label')).toBe('Stop')
    expect(stop.attributes('aria-disabled')).toBeUndefined()
    const reason = wrapper!.get('[data-testid="inia-busy"]')
    expect(reason.text()).toBe(BUSY_LINE)
    expect(stop.attributes('aria-describedby')).toBe(reason.attributes('id'))
    expect(box().attributes('aria-describedby')).toBe(reason.attributes('id'))
    await typeAndPressEnter('Another question')
    expect(posts()).toEqual([])
    expect(box().element.value).toBe('Another question')
  })

  it('shows Send as a spinner while the message is sent, waiting with a sending line in aria-describedby', async () => {
    await mountPanel()
    const release = holdPosts()

    await box().setValue('Is this right?')
    await box().trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(sendButton().attributes('aria-disabled')).toBe('true')
    expect(sendButton().attributes('aria-label')).toBe('Sending')
    expect(document.getElementById(sendButton().attributes('aria-describedby')!)?.textContent?.trim()).toBe('Sending your message to Inia.')
    release()
    await flushPromises()
  })

  it('puts the place inside the field above the text, and teaches Enter in the tooltip of Send', async () => {
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)

    const field = wrapper!.get('[data-testid="inia-field"]')
    const place = field.get('[data-testid="inia-place"]')
    expect(place.text()).toBe(PLACE_LABEL)
    expect(place.element.compareDocumentPosition(box().element) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(sendButton().attributes('title')).toBe('Send (Enter)')
    expect(sendButton().attributes('aria-keyshortcuts')).toBe('Enter')
    expect(wrapper!.text()).not.toContain('Shift+Enter')
  })

  it('moves focus to the box when Send is pressed with nothing typed, and sends nothing', async () => {
    await mountPanel()

    await sendButton().trigger('click')
    await flushPromises()

    expect(posts()).toEqual([])
    expect(document.activeElement).toBe(box().element)
  })

  it('names the step in one stable polite live region, polls the running message and stops polling when it ends', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', step: 'Reading FOCUS Part II.pdf, page 14', steps: ['Reading FOCUS Part II.pdf, page 14'], answer: null }))
    await mountPanel()

    const region = live().element
    expect(live().attributes('role')).toBe('status')
    expect(live().text()).toBe('Reading FOCUS Part II.pdf, page 14')
    expect(wrapper!.get('[data-testid="inia-turn-line"]').text()).toBe('Reading FOCUS Part II.pdf, page 14')
    expect(sendButton().attributes('data-action')).toBe('stop')

    thread = conversationOf(turn({ status: 'completed' }))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()
    const readsWhenEnded = gets().length

    expect(live().element).toBe(region)
    expect(live().text()).toBe('Inia answered.')
    expect(wrapper!.find('[data-testid="inia-turn-line"]').exists()).toBe(false)
    expect(wrapper!.find('[data-testid="inia-busy"]').exists()).toBe(false)
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS * 3)
    expect(gets().length).toBe(readsWhenEnded)
  })

  it('stops polling when a read is refused, so a removed report leaves no working line polling', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null }))
    await mountPanel()
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 404, data: {} }))

    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS * 3)

    expect(gets()).toHaveLength(1)
  })

  it('shows a message waiting for a slot as waiting to start', async () => {
    thread = conversationOf(turn({ status: 'waiting', answer: null }))
    await mountPanel()

    expect(live().text()).toBe('Waiting to start')
  })

  it('says Inia is reading the message and the report once it starts, before its first step', async () => {
    thread = conversationOf(turn({ status: 'running', answer: null }))
    await mountPanel()

    expect(wrapper!.get('[data-testid="inia-turn-line"]').text()).toBe('Reading your message and the report')
  })

  it('keeps the last line through a polling error, and announces the failure the poll finds as an alert', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', step: 'Searching FOCUS Part II.pdf', steps: ['Searching FOCUS Part II.pdf'], answer: null }))
    await mountPanel()
    const healthy = answer
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 503, data: {} }))

    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()
    expect(wrapper!.get('[data-testid="inia-turn-line"]').text()).toBe('Searching FOCUS Part II.pdf')

    thread = conversationOf(turn({ status: 'failed', reason: FAILED_REASON, answer: null }))
    sent = answerService(API.ReportConversation.service.instance, request => healthy(request))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS * 4)
    await flushPromises()

    expect(wrapper!.find('[data-testid="inia-turn-line"]').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="inia-turn-reason"]').text()).toBe(FAILED_REASON)
    const ended = wrapper!.get('[data-testid="inia-ended"]')
    expect(ended.attributes('role')).toBe('alert')
    expect(ended.text()).toBe(FAILED_REASON)
  })

  it.each([
    ['the run has not completed', 409, { title: RUN_NOT_COMPLETED }, RUN_NOT_COMPLETED],
    ['another message runs', 409, { title: ALREADY_RUNNING }, ALREADY_RUNNING],
    ['the place is not in the report', 400, { title: 'One or more validation errors occurred.', errors: { 'ReportAgent.ParagraphNotFound': [PARAGRAPH_NOT_FOUND] } }, PARAGRAPH_NOT_FOUND],
    ['Inia is off', 403, { title: INIA_OFF }, INIA_OFF],
    ['the content is hidden', 403, { title: 'Forbidden', detail: CONTENT_HIDDEN }, CONTENT_HIDDEN],
  ])('shows the refusal when %s in an alert region, as written, and puts the text and place back', async (_case, status, body, message) => {
    onPost = () => ({ status, data: body })
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)

    await typeAndPressEnter('Is this right?')

    expect(problem().attributes('role')).toBe('alert')
    expect(problem().text()).toBe(message)
    expect(box().element.value).toBe('Is this right?')
    expect(draft.place.value).toEqual(PARAGRAPH_PLACE)
    expect(wrapper!.find('[data-testid="inia-turn"]').exists()).toBe(false)
    expect(document.activeElement).toBe(box().element)
  })

  it('puts a refused message back in front of the draft the analyst typed while it was sent', async () => {
    onPost = () => ({ status: 409, data: { title: ALREADY_RUNNING } })
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)
    const release = holdPosts()

    await box().setValue('First question')
    await box().trigger('keydown', { key: 'Enter' })
    await box().setValue('A newer thought')
    release()
    await flushPromises()

    expect(box().element.value).toBe('First question\n\nA newer thought')
  })

  it('shows a message the API accepted even when the read after it fails, and goes on polling', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn())
    let readsFail = false
    sent = answerService(API.ReportConversation.service.instance, request => {
      if (request.method === 'GET') {
        return readsFail ? { status: 503, data: {} } : answer(request)
      }
      readsFail = true
      return onPost(request)
    })
    await mountPanel()

    await typeAndPressEnter('New question')
    await vi.advanceTimersByTimeAsync(100)
    await flushPromises()

    expect(wrapper!.findAll('.inia-turn__message').map(item => item.text())).toEqual(['Where does net capital come from?', 'New question'])
    expect(live().text()).toBe('Waiting to start')
    const reads = gets().length
    readsFail = false
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    expect(gets().length).toBeGreaterThan(reads)
  })

  it('shows the message when the first read was still in flight as the send landed', async () => {
    thread = conversationOf(turn())
    let releaseFirstRead: () => void = () => {}
    const firstReadHeld = new Promise<void>(resolve => {
      releaseFirstRead = resolve
    })
    let reads = 0
    API.ReportConversation.service.instance.defaults.adapter = async config => {
      if ((config.method ?? 'get') === 'get' && config.url?.endsWith('/conversations')) {
        return { data: conversations, status: 200, statusText: '', headers: {}, config }
      }
      if ((config.method ?? 'get') === 'get') {
        reads += 1
        const snapshot = thread
        if (reads === 1) {
          await firstReadHeld
        }
        return { data: snapshot, status: 200, statusText: '', headers: {}, config }
      }
      const body = typeof config.data === 'string' ? JSON.parse(config.data) : config.data
      return { data: onPost({ method: 'POST', url: config.url ?? '', body }).data, status: 202, statusText: '', headers: {}, config }
    }
    await mountPanel()

    await box().setValue('New question')
    await box().trigger('keydown', { key: 'Enter' })
    await flushPromises()
    releaseFirstRead()
    await flushPromises()

    expect(wrapper!.findAll('.inia-turn__message').map(item => item.text())).toContain('New question')
  })

  it('announces a message that had already ended when the send returned', async () => {
    onPost = request => {
      const created = turn({ id: 'turn-new', message: (request.body as { message: string }).message, status: 'failed', reason: FAILED_REASON, answer: null })
      thread = conversationOf(created)
      return { status: 202, data: created }
    }
    await mountPanel()

    await typeAndPressEnter('Quick question')

    expect(wrapper!.get('[data-testid="inia-ended"]').text()).toBe(FAILED_REASON)
  })

  it('shows a refused poll instead of a working line and stops holding Send', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', step: 'Reading FOCUS Part II.pdf, page 14', steps: ['Reading FOCUS Part II.pdf, page 14'], answer: null }))
    await mountPanel()
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 403, data: { title: 'Forbidden', detail: CONTENT_HIDDEN } }))

    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(wrapper!.find('[data-testid="inia-turn-line"]').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="inia-load-failed"]').text()).toBe(CONTENT_HIDDEN)
    expect(sendButton().attributes('aria-disabled')).toBeUndefined()
  })

  it('keeps the draft and the problem in the workspace when the panel closes during a refused send', async () => {
    onPost = () => ({ status: 409, data: { title: ALREADY_RUNNING } })
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)
    const release = holdPosts()

    await box().setValue('Asked before closing')
    await box().trigger('keydown', { key: 'Enter' })
    wrapper!.unmount()
    wrapper = null
    release()
    await flushPromises()

    expect(draft.text.value).toBe('Asked before closing')
    expect(draft.problem.value).toBe(ALREADY_RUNNING)
    expect(draft.place.value).toEqual(PARAGRAPH_PLACE)
  })

  it.each([
    ['cannot reach the platform', 'network', 'Your message did not reach Inia. Check your connection, then send it again.'],
    ['gets a server error with no message', 500, 'Inia could not take your message. Send it again.'],
  ] as const)('says what happened when the message %s, and keeps the text', async (_case, failure, message) => {
    onPost = () => (failure === 'network' ? { status: 0 } : { status: failure, data: {} })
    if (failure === 'network') {
      const adapter = API.ReportConversation.service.instance.defaults.adapter as (config: unknown) => Promise<unknown>
      API.ReportConversation.service.instance.defaults.adapter = async config => {
        if ((config as { method?: string }).method === 'post') {
          const { AxiosError } = await import('axios')
          throw new AxiosError('Network Error', 'ERR_NETWORK', config as never)
        }
        return adapter(config) as never
      }
    }
    await mountPanel()

    await typeAndPressEnter('Is this right?')

    expect(problem().text()).toBe(message)
    expect(box().element.value).toBe('Is this right?')
  })

  it.each([
    ['failed', FAILED_REASON, true],
    ['cancelled', CANCELLED_REASON, false],
    ['stoppedAtCap', SPENDING_REASON, false],
    ['stoppedAtCap', TIME_REASON, false],
    ['refused', REFUSED_REASON, false],
  ] as const)('shows a %s message with the platform reason', async (status, reason, offersTryAgain) => {
    thread = conversationOf(turn({ status, reason, answer: null }))
    await mountPanel()

    expect(wrapper!.get('[data-testid="inia-turn-reason"]').text()).toBe(reason)
    expect(wrapper!.find('[data-testid="inia-turn-try-again"]').exists()).toBe(offersTryAgain)
  })

  it('offers Try again only on the newest failed message', async () => {
    thread = conversationOf(
      turn({ id: 'old', status: 'failed', reason: FAILED_REASON, answer: null }),
      turn({ id: 'newest', status: 'failed', reason: FAILED_REASON, answer: null, message: 'Newest' }),
    )
    await mountPanel()

    const offered = wrapper!.findAll('[data-testid="inia-turn"]').map(item => item.find('[data-testid="inia-turn-try-again"]').exists())
    expect(offered).toEqual([false, true])
  })

  it('sends the same text and place again on Try again, and leaves the box and the place alone', async () => {
    thread = conversationOf(turn({ status: 'failed', reason: FAILED_REASON, answer: null, place: { documentId: 'doc-1', document: 'FOCUS Part II.pdf', page: 14, quote: '412,618' } }))
    onPost = () => ({ status: 409, data: { title: ALREADY_RUNNING } })
    await mountPanel(PARAGRAPH_PLACE, PLACE_LABEL)
    await box().setValue('Half-written note')

    const tryAgain = wrapper!.get('[data-testid="inia-turn-try-again"]')
    expect(tryAgain.attributes('aria-label')).toBe('Try again: Where does net capital come from?')
    await tryAgain.trigger('click')
    await flushPromises()

    expect(posts()).toEqual([
      expect.objectContaining({
        url: MESSAGES_URL,
        body: { message: 'Where does net capital come from?', place: { documentId: 'doc-1', page: 14, quote: '412,618' } },
      }),
    ])
    expect(problem().text()).toBe(ALREADY_RUNNING)
    expect(box().element.value).toBe('Half-written note')
    expect(draft.place.value).toEqual(PARAGRAPH_PLACE)
  })

  it('disables Try again while a message is sent, with the busy line in aria-describedby', async () => {
    thread = conversationOf(turn({ id: 'failed', status: 'failed', reason: FAILED_REASON, answer: null }))
    await mountPanel()
    const release = holdPosts()

    await box().setValue('Is this right?')
    await box().trigger('keydown', { key: 'Enter' })
    await flushPromises()

    const tryAgain = wrapper!.get('[data-testid="inia-turn-try-again"]')
    expect(tryAgain.attributes('aria-disabled')).toBe('true')
    expect(tryAgain.attributes('aria-describedby')).toBe(wrapper!.get('[data-testid="inia-busy"]').attributes('id'))
    release()
    await flushPromises()
  })

  it('stops the running message with the same button, which keeps focus while it says the stop is on its way', async () => {
    thread = conversationOf(turn({ status: 'running', answer: null }))
    const release = holdPosts()
    onPost = () => {
      thread = conversationOf(turn({ status: 'cancelled', reason: CANCELLED_REASON, answer: null }))
      return { status: 204 }
    }
    await mountPanel()

    const button = sendButton()
    ;(button.element as HTMLButtonElement).focus()
    await wrapper!.get('[data-testid="inia-field"]').trigger('submit')
    await flushPromises()
    expect(sendButton().element).toBe(button.element)
    expect(button.attributes('data-action')).toBe('stopping')
    expect(button.attributes('aria-disabled')).toBe('true')
    expect(document.getElementById(button.attributes('aria-describedby')!)?.textContent?.trim()).toBe('Stopping the message.')
    release()
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${MESSAGES_URL}/turn-1/cancel` })])
    expect(wrapper!.get('[data-testid="inia-turn-reason"]').text()).toBe(CANCELLED_REASON)
    expect(button.attributes('data-action')).toBe('send')
    expect(document.activeElement).toBe(button.element)
  })

  it("marks each resolved citation with the report's own citation marker, whose sources open the page preview", async () => {
    const quote = '481,230 12.4'
    const text = `"${quote}" (\`Calder_AR_31_3_26.pdf\`, page 52)`
    thread = conversationOf(turn({
      answer: `The trust holds ${text}. That makes 29.6%.`,
      citations: [{ text, quote, document: 'Calder_AR_31_3_26.pdf', page: 52, documentId: 'doc-1', pageId: 'page-52', pageNumber: 52 }],
    }))
    await mountPanel()
    const opened: PagePreviewEventDetail[] = []
    const listener = (event: Event) => opened.push((event as CustomEvent<PagePreviewEventDetail>).detail)
    window.addEventListener(PAGE_PREVIEW_EVENT, listener)

    const answer = wrapper!.get('[data-testid="inia-turn-answer"]')
    const marker = answer.get('fact')
    expect(answer.text()).toBe('The trust holds "481,230 12.4". That makes 29.6%.')
    expect(marker.text()).toBe('"481,230 12.4"')
    expect(answer.find('code').exists()).toBe(false)
    expect(JSON.parse(answer.attributes('data-citations')!)).toEqual([
      {
        id: marker.attributes('id'),
        sources: [{ type: 'Document', citedText: quote, documentId: 'doc-1', documentName: 'Calder_AR_31_3_26.pdf', pageId: 'page-52', pageNumber: 52 }],
      },
    ])
    await vi.waitFor(() => expect(marker.attributes('role')).toBe('button'))
    marker.element.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    const pageButton = document.querySelector<HTMLButtonElement>('#fact-tooltip-container .fact-document-link')!
    expect(pageButton.textContent).toBe('Calder_AR_31_3_26.pdf - page 52')
    pageButton.click()
    window.removeEventListener(PAGE_PREVIEW_EVENT, listener)

    expect(opened.map(detail => detail.pageId)).toEqual(['page-52'])
  })

  it('shows an unresolved citation as its quote, document and page, with no backticks and no marker', async () => {
    const text = '"capped at 15% of the total exercisable voting rights" (`Calder_AR_31_3_26.pdf`, page 41)'
    thread = conversationOf(turn({
      answer: `Voting rights are capped: ${text}.`,
      citations: [{ text, quote: 'capped at 15% of the total exercisable voting rights', document: 'Calder_AR_31_3_26.pdf', page: 41, documentId: null, pageId: null, pageNumber: null }],
    }))
    await mountPanel()

    const answer = wrapper!.get('[data-testid="inia-turn-answer"]')
    expect(answer.text()).toBe('Voting rights are capped: "capped at 15% of the total exercisable voting rights" (Calder_AR_31_3_26.pdf, page 41).')
    expect(answer.findAll('fact')).toHaveLength(0)
    expect(JSON.parse(answer.attributes('data-citations')!)).toEqual([])
  })

  it('puts each table of an answer in its own named region that scrolls sideways', async () => {
    thread = conversationOf(turn({ answer: '| Holder | Shares | % |\n| --- | --- | --- |\n| Orwell Holdings | 412,300 | 17.2 |\n| Trust | 481,230 | 12.4 |' }))
    await mountPanel()

    const region = wrapper!.get('[data-testid="inia-turn-answer"] [role="region"]')
    expect(region.attributes('tabindex')).toBe('0')
    expect(region.attributes('aria-label')).toBe("Table 1 in Inia's answer to message 1")
    expect(region.findAll('tbody tr')).toHaveLength(2)
  })

  it('renders an answer with no link, image, fact, source chain, page button, style or class, whatever form it takes', async () => {
    thread = conversationOf(turn({
      answer: [
        'See [the filing](https://evil.example/x) and ![chart](https://evil.example/c.png).',
        '<a href="https://evil.example">raw link</a> <img src="https://evil.example/p.png"> <script>alert(1)</script>',
        'Also https://evil.example/bare and www.evil.example and analyst@example.com.',
        '<fact>$412.6m<fact_source type="web" label="Filing">https://evil.example/s</fact_source></fact>',
        '<span class="fact-document-link" data-page-id="00000000-0000-0000-0000-000000000001" data-doc-name="Other">Open page</span>',
        '<div style="position:fixed;inset:0;background:red">Overlay</div>',
        '<cited-text>quoted</cited-text>',
      ].join('\n\n'),
    }))
    await mountPanel()

    const rendered = wrapper!.get('[data-testid="inia-turn-answer"]')
    for (const selector of ['a', 'img', 'script', 'fact', 'fact_source', 'cited-text', 'span', 'div', '[style]', '[class]', '[data-page-id]']) {
      expect(rendered.findAll(selector), selector).toHaveLength(0)
    }
    expect(rendered.text()).toContain('the filing')
    expect(rendered.text()).toContain('https://evil.example/bare')
    expect(rendered.text()).toContain('analyst@example.com')
    expect(rendered.text()).toContain('$412.6m')
    expect(rendered.text()).toContain('Overlay')
  })

  it('opens a paragraph place by asking the report to go there', async () => {
    thread = conversationOf(turn({ place: { paragraphId: 'p-net', section: 'Capital Adequacy', subheading: 'Net capital', quote: '$421.6m' } }))
    await mountPanel()

    const place = wrapper!.get('[data-testid="inia-turn-place"]')
    expect(place.text()).toBe(PLACE_LABEL)
    await place.trigger('click')

    expect(wrapper!.emitted('goToParagraph')).toEqual([['p-net']])
  })

  it('opens a document page place in the page preview, and names the page when it cannot', async () => {
    thread = conversationOf(turn({ place: { documentId: 'doc-1', document: 'FOCUS Part II.pdf', page: 14, quote: '412,618' } }))
    let pages = [{ id: 'page-14' }]
    const pageReads = answerService(API.Documents.service.instance, () => ({ status: 200, data: { value: pages, '@odata.count': pages.length } }))
    await mountPanel()
    const opened: PagePreviewEventDetail[] = []
    const listener = (event: Event) => opened.push((event as CustomEvent<PagePreviewEventDetail>).detail)
    window.addEventListener(PAGE_PREVIEW_EVENT, listener)

    await wrapper!.get('[data-testid="inia-turn-place"]').trigger('click')
    await flushPromises()
    pages = []
    await wrapper!.get('[data-testid="inia-turn-place"]').trigger('click')
    await flushPromises()
    window.removeEventListener(PAGE_PREVIEW_EVENT, listener)

    expect(pageReads[0]!.params).toEqual({ $filter: 'filePageNumber eq 14', $top: 1 })
    expect(opened.map(detail => detail.pageId)).toEqual(['page-14'])
    expect(problem().text()).toBe("Page 14 of FOCUS Part II.pdf did not open. Open it from the report's sources instead.")
  })

  it('says the conversation did not load and offers Try again after a server error, which reads it again and puts focus in the box', async () => {
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 500, data: {} }))
    await mountPanel()
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="inia-load-failed"]').exists()).toBe(true))

    const failure = wrapper!.get('[data-testid="inia-load-failed"]')
    expect(failure.attributes('role')).toBe('alert')
    expect(failure.text()).toBe('The conversation with Inia did not load. Select Try again to load it.')
    thread = conversationOf(turn())
    sent = answerService(API.ReportConversation.service.instance, request => answer(request))
    await wrapper!.get('[data-testid="inia-reload"]').trigger('click')
    await flushPromises()

    expect(wrapper!.find('[data-testid="inia-load-failed"]').exists()).toBe(false)
    expect(wrapper!.findAll('[data-testid="inia-turn"]')).toHaveLength(1)
    expect(document.activeElement).toBe(box().element)
  })

  it('shows the platform reason for a refused read and offers no Try again', async () => {
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 403, data: { title: 'Forbidden', detail: CONTENT_HIDDEN } }))
    await mountPanel()

    expect(wrapper!.get('[data-testid="inia-load-failed"]').text()).toBe(CONTENT_HIDDEN)
    expect(wrapper!.find('[data-testid="inia-reload"]').exists()).toBe(false)
  })

  it('puts focus in the box when Try again reads a refusal that offers no Try again', async () => {
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 500, data: {} }))
    await mountPanel()
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="inia-reload"]').exists()).toBe(true))
    sent = answerService(API.ReportConversation.service.instance, () => ({ status: 403, data: { title: 'Forbidden', detail: CONTENT_HIDDEN } }))

    await wrapper!.get('[data-testid="inia-reload"]').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[data-testid="inia-load-failed"]').text()).toBe(CONTENT_HIDDEN)
    expect(document.activeElement).toBe(box().element)
  })

  it('lists the thread oldest first, scrolled to the newest, and does not pull the reader down on a step change', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ id: 'a', number: 1, message: 'First' }), turn({ id: 'b', number: 2, message: 'Second', status: 'running', step: 'Reading the report', steps: ['Reading the report'], answer: null }))
    await mountPanel()

    const messages = wrapper!.findAll('.inia-turn__message').map(message => message.text())
    expect(messages).toEqual(['First', 'Second'])
    const body = wrapper!.get('.inia-panel__body').element
    expect(body.scrollTop).toBe(body.scrollHeight)
    Object.defineProperty(body, 'scrollHeight', { configurable: true, value: 900 })
    body.scrollTop = 10
    body.dispatchEvent(new Event('scroll'))

    thread = conversationOf(thread.turns[0]!, { ...thread.turns[1]!, step: 'Searching FOCUS Part II.pdf', steps: ['Reading the report', 'Searching FOCUS Part II.pdf'] })
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(body.scrollTop).toBe(10)
  })

  it('lists the steps so far while a message runs, newest last and marked as current, with a timer that counts up', async () => {
    vi.useFakeTimers()
    vi.setSystemTime(new Date('2026-12-09T10:00:05Z'))
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, step: 'Reading the report', steps: ['Reading the report'] }))
    await mountPanel()

    expect(wrapper!.get('[data-testid="inia-turn-timer"]').text()).toBe('Working for 5s')
    thread = conversationOf(turn({
      status: 'running',
      answer: null,
      completedAt: null,
      step: 'Reading Calder_AR_31_3_26.pdf, page 52',
      steps: ['Reading the report', 'Searching Calder_AR_31_3_26.pdf', 'Reading Calder_AR_31_3_26.pdf, page 52'],
    }))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    const steps = wrapper!.get('[data-testid="inia-turn-steps"]')
    expect(steps.element.tagName).toBe('OL')
    expect(steps.attributes('aria-label')).toBe('What Inia did')
    expect(steps.findAll('li').map(step => step.text())).toEqual([
      'Reading the report',
      'Searching Calder_AR_31_3_26.pdf',
      'Reading Calder_AR_31_3_26.pdf, page 52',
    ])
    expect(wrapper!.get('[data-testid="inia-turn-line"]').text()).toBe('Reading Calder_AR_31_3_26.pdf, page 52')
    expect(wrapper!.get('[data-testid="inia-turn-timer"]').text()).toBe('Working for 6s')
  })

  it('reads the conversation every second while a message works, and stops when none does', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null }))
    await mountPanel()
    const readsAtStart = gets().length

    await vi.advanceTimersByTimeAsync(1_000)
    await flushPromises()
    expect(gets().length).toBe(readsAtStart + 1)
    await vi.advanceTimersByTimeAsync(1_000)
    await flushPromises()
    expect(gets().length).toBe(readsAtStart + 2)

    thread = conversationOf(turn())
    await vi.advanceTimersByTimeAsync(1_000)
    await flushPromises()
    const readsWhenEnded = gets().length
    await vi.advanceTimersByTimeAsync(10_000)
    await flushPromises()

    expect(gets().length).toBe(readsWhenEnded)
  })

  it('folds the steps behind a toggle once the answer arrives, and opens them again', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report'] }))
    await mountPanel()
    thread = conversationOf(turn({ steps: ['Reading the report', 'Searching the documents'], completedAt: '2026-12-09T10:00:28Z' }))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    const toggle = wrapper!.get('[data-testid="inia-turn-steps-toggle"]')
    expect(wrapper!.find('[data-testid="inia-turn-steps"]').exists()).toBe(false)
    expect(toggle.text()).toBe('2 steps · 28s')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    await toggle.trigger('click')

    expect(toggle.attributes('aria-expanded')).toBe('true')
    const steps = wrapper!.get('[data-testid="inia-turn-steps"]')
    expect(toggle.attributes('aria-controls')).toBe(steps.attributes('id'))
    expect(steps.findAll('li').map(step => step.text())).toEqual(['Reading the report', 'Searching the documents'])
  })

  it('shows a step repeated in a row once with how many times, and still counts every step', async () => {
    thread = conversationOf(turn({ steps: ['Reading the report', 'Reading the report', 'Reading the report'], completedAt: '2026-12-09T10:00:28Z' }))
    await mountPanel()

    const toggle = wrapper!.get('[data-testid="inia-turn-steps-toggle"]')
    expect(toggle.text()).toBe('3 steps · 28s')
    await toggle.trigger('click')

    const lines = wrapper!.get('[data-testid="inia-turn-steps"]').findAll('li')
    expect(lines).toHaveLength(1)
    expect(lines[0]!.get('[data-testid="inia-turn-step-repeat"]').text()).toBe('×3')
    expect(lines[0]!.get('[data-testid="inia-turn-step-repeat"]').attributes('aria-hidden')).toBe('true')
    expect(lines[0]!.get('.sr-only').element.textContent).toBe(' 3 times')
  })

  it('keeps a step repeated after different work on its own line', async () => {
    thread = conversationOf(turn({ steps: ['Reading the report', 'Searching the documents', 'Reading the report'] }))
    await mountPanel()
    await wrapper!.get('[data-testid="inia-turn-steps-toggle"]').trigger('click')

    const steps = wrapper!.get('[data-testid="inia-turn-steps"]')
    expect(steps.findAll('li').map(step => step.text())).toEqual(['Reading the report', 'Searching the documents', 'Reading the report'])
    expect(steps.find('[data-testid="inia-turn-step-repeat"]').exists()).toBe(false)
  })

  it('counts a repeat of the current step on its line, which stays marked as current', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report', 'Searching FOCUS Part II.pdf'] }))
    await mountPanel()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report', 'Searching FOCUS Part II.pdf', 'Searching FOCUS Part II.pdf'] }))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    const lines = wrapper!.get('[data-testid="inia-turn-steps"]').findAll('li')
    expect(lines).toHaveLength(2)
    expect(lines[1]!.get('[data-testid="inia-turn-line"]').text()).toBe('Searching FOCUS Part II.pdf')
    expect(lines[1]!.get('[data-testid="inia-turn-step-repeat"]').text()).toBe('×2')
    expect(lines[0]!.find('[data-testid="inia-turn-line"]').exists()).toBe(false)
  })

  it('keeps the current line in place when a poll adds a repeat of its step', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report', 'Searching FOCUS Part II.pdf'] }))
    await mountPanel()
    const lineBefore = wrapper!.get('[data-testid="inia-turn-steps"]').findAll('li')[1]!.element
    const labelBefore = wrapper!.get('[data-testid="inia-turn-line"]').element
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report', 'Searching FOCUS Part II.pdf', 'Searching FOCUS Part II.pdf'] }))
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(wrapper!.get('[data-testid="inia-turn-steps"]').findAll('li')[1]!.element).toBe(lineBefore)
    expect(wrapper!.get('[data-testid="inia-turn-line"]').element).toBe(labelBefore)
  })

  const placeReply = (body: HTMLElement, replyTop: number) => {
    Object.defineProperty(body, 'scrollHeight', { configurable: true, value: 3000 })
    body.getBoundingClientRect = () => ({ top: 100 }) as DOMRect
    const replies = body.querySelectorAll<HTMLElement>('[data-testid="inia-turn-reply"]')
    replies[replies.length - 1]!.getBoundingClientRect = () => ({ top: replyTop }) as DOMRect
  }

  it("opens a new answer at its start, not at the bottom, and reveals it", async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null, steps: ['Reading the report'] }))
    await mountPanel()
    const body = wrapper!.get('.inia-panel__body').element as HTMLElement
    thread = conversationOf(turn({ answer: 'First paragraph.\n\nSecond paragraph.\n\nThird paragraph.' }))
    body.scrollTop = 500
    placeReply(body, 700)

    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(body.scrollTop).toBe(500 + 700 - 100 - 12)
    const answer = wrapper!.get('[data-testid="inia-turn-answer"]')
    expect(answer.classes()).toContain('inia-turn__answer--reveal')
    expect(Array.from(answer.element.children).map(block => (block as HTMLElement).style.getPropertyValue('--reveal-index'))).toEqual(['0', '1', '2'])
  })

  it('leaves a reader who scrolled up where they are when the answer arrives', async () => {
    vi.useFakeTimers()
    thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null }))
    await mountPanel()
    const body = wrapper!.get('.inia-panel__body').element as HTMLElement
    Object.defineProperty(body, 'scrollHeight', { configurable: true, value: 3000 })
    body.scrollTop = 40
    body.dispatchEvent(new Event('scroll'))
    thread = conversationOf(turn())

    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(body.scrollTop).toBe(40)
  })

  it('shows the answer at once under reduced motion', async () => {
    vi.useFakeTimers()
    const original = window.matchMedia
    window.matchMedia = ((query: string) => ({
      matches: query.includes('reduce'),
      media: query,
      addEventListener: () => {},
      removeEventListener: () => {},
    })) as unknown as typeof window.matchMedia
    try {
      thread = conversationOf(turn({ status: 'running', answer: null, completedAt: null }))
      await mountPanel()
      thread = conversationOf(turn())
      await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
      await flushPromises()

      expect(wrapper!.get('[data-testid="inia-turn-answer"]').classes()).not.toContain('inia-turn__answer--reveal')
    } finally {
      window.matchMedia = original
    }
  })

  it('does not reveal an answer that had already arrived when the panel opened', async () => {
    thread = conversationOf(turn())
    await mountPanel()

    expect(wrapper!.get('[data-testid="inia-turn-answer"]').classes()).not.toContain('inia-turn__answer--reveal')
  })

  it("names each message as the analyst's own with its time, and the report in the header", async () => {
    thread = conversationOf(turn(), turn({ id: 'turn-2', number: 2 }))
    draft = { text: ref(''), problem: ref(''), place: ref(null) }
    await mountPanel()
    await wrapper!.setProps({ reportTitle: 'Part 2 - Example Corporates' })

    expect(wrapper!.findAll('[data-testid="inia-turn-sender"]').map(sender => sender.text())).toEqual(['You', 'You'])
    expect(wrapper!.findAll('.inia-turn__you time')[0]!.attributes('datetime')).toBe('2026-12-09T10:00:00Z')
    expect(wrapper!.get('[data-testid="inia-report-title"]').text()).toBe('Part 2 - Example Corporates')
  })

  it('fills the box with an example question and puts focus there, without sending it', async () => {
    await mountPanel()

    const examples = wrapper!.findAll('[data-testid="inia-example"]')
    expect(examples).toHaveLength(3)
    await examples[1]!.trigger('click')
    await flushPromises()

    expect(box().element.value).toBe('Does anything in the documents contradict this report?')
    expect(document.activeElement).toBe(box().element)
    expect(posts()).toHaveLength(0)
  })

  it('starts a new conversation, opens it, announces it and puts focus in the box', async () => {
    thread = conversationOf(turn())
    conversations = [summary({ firstMessage: 'Where does net capital come from?', messageCount: 1 })]
    onPost = request => {
      if (request.url === CONVERSATIONS_URL) {
        conversations = [summary({ id: 'c-2' }), ...conversations]
        otherThreads['c-2'] = { ...conversationOf(), id: 'c-2' }
        return { status: 201, data: conversations[0] }
      }
      return { status: 500 }
    }
    await mountPanel()
    expect(wrapper!.find('[data-testid="inia-conversations-open"]').exists()).toBe(false)

    await wrapper!.get('[data-testid="inia-new-conversation"]').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: CONVERSATIONS_URL })])
    expect(wrapper!.find('[data-testid="inia-empty"]').exists()).toBe(true)
    expect(wrapper!.find('[data-testid="inia-new-conversation"]').exists()).toBe(false)
    expect(wrapper!.find('[data-testid="inia-conversations-open"]').exists()).toBe(true)
    expect(live().text()).toBe('Started a new conversation. Inia will not read your other conversations.')
    expect(localStorage.getItem('inia-conversation:exec-1')).toBe('c-2')
    expect(document.activeElement).toBe(box().element)
  })

  it('makes New conversation wait while a message works, with the reason in aria-describedby', async () => {
    thread = conversationOf(turn({ status: 'running', answer: null }))
    await mountPanel()

    const startNew = wrapper!.get('[data-testid="inia-new-conversation"]')
    expect(startNew.attributes('aria-label')).toBe('New conversation')
    expect(startNew.attributes('aria-disabled')).toBe('true')
    expect(startNew.attributes('aria-describedby')).toBe(wrapper!.get('[data-testid="inia-busy"]').attributes('id'))
    await startNew.trigger('click')
    await flushPromises()
    expect(posts()).toEqual([])
  })

  it('lists the analyst\'s conversations, opens another to continue it, remembers it, and gives focus back', async () => {
    thread = conversationOf(turn())
    conversations = [
      summary({ firstMessage: 'Where does net capital come from?', messageCount: 1 }),
      summary({ id: 'c-0', firstMessage: 'Which figures should I check first?', messageCount: 2, startedAt: '2026-12-08T09:00:00Z' }),
    ]
    otherThreads['c-0'] = { ...conversationOf(turn({ id: 'old-1', message: 'Which figures should I check first?' }), turn({ id: 'old-2', number: 2 })), id: 'c-0' }
    await mountPanel()

    const toggle = wrapper!.get('[data-testid="inia-conversations-open"]')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    await toggle.trigger('click')
    await flushPromises()

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(document.activeElement?.textContent).toBe('Conversations')
    expect(wrapper!.find('[data-testid="inia-box"]').exists()).toBe(false)
    const items = wrapper!.findAll('[data-testid="inia-conversation-item"]')
    expect(items.map(item => item.attributes('aria-current'))).toEqual(['true', undefined])
    expect(items[1]!.text()).toContain('Which figures should I check first?')
    expect(items[1]!.text()).toContain('2 messages')

    await items[1]!.trigger('click')
    await flushPromises()
    expect(wrapper!.findAll('[data-testid="inia-turn"]')).toHaveLength(2)
    expect(localStorage.getItem('inia-conversation:exec-1')).toBe('c-0')
    expect(document.activeElement).toBe(box().element)

    await typeAndPressEnter('And the year before?')
    expect(posts()).toEqual([expect.objectContaining({ url: `${CONVERSATIONS_URL}/c-0/messages` })])

    await wrapper!.get('[data-testid="inia-conversations-open"]').trigger('click')
    await flushPromises()
    await wrapper!.get('[data-testid="inia-conversations-back"]').trigger('click')
    await flushPromises()
    expect(document.activeElement).toBe(wrapper!.get('[data-testid="inia-conversations-open"]').element)
  })

  it('opens the conversation this browser last opened on the report', async () => {
    conversations = [summary({ id: 'c-2' }), summary()]
    otherThreads['c-2'] = { ...conversationOf(), id: 'c-2' }
    localStorage.setItem('inia-conversation:exec-1', 'c-1')
    thread = conversationOf(turn())
    await mountPanel()

    expect(wrapper!.findAll('[data-testid="inia-turn"]')).toHaveLength(1)
    expect(gets().map(request => request.url)).toContain(CONVERSATION_URL)
  })

  it('makes Send wait while Inia answers the analyst in another conversation on the report, and says so', async () => {
    conversations = [summary(), summary({ id: 'c-0', answering: true })]
    await mountPanel()
    await box().setValue('A question')

    expect(sendButton().attributes('aria-disabled')).toBe('true')
    expect(document.getElementById(sendButton().attributes('aria-describedby')!)?.textContent?.trim()).toBe(
      'Inia is answering in another of your conversations.',
    )
    await box().trigger('keydown', { key: 'Enter' })
    await flushPromises()
    expect(posts()).toEqual([])
  })

  it('lets Send go again once the other conversation stops answering, without a reload', async () => {
    vi.useFakeTimers()
    conversations = [summary(), summary({ id: 'c-0', answering: true })]
    await mountPanel()
    expect(sendButton().attributes('aria-disabled')).toBe('true')

    conversations = [summary(), summary({ id: 'c-0' })]
    await vi.advanceTimersByTimeAsync(TURN_POLL_INTERVAL_MS)
    await flushPromises()

    expect(sendButton().attributes('aria-disabled')).toBeUndefined()
    expect(wrapper!.find('[data-testid="inia-busy"]').exists()).toBe(false)
  })

  it('starts a conversation before the first message when the analyst has none', async () => {
    conversations = []
    onPost = request => {
      if (request.url === CONVERSATIONS_URL) {
        conversations = [summary()]
        return { status: 201, data: conversations[0] }
      }
      const created = turn({ id: 'turn-new', message: (request.body as { message: string }).message, status: 'waiting', answer: null, completedAt: null })
      thread = conversationOf(created)
      return { status: 202, data: created }
    }
    await mountPanel()

    await typeAndPressEnter('First question')

    expect(posts().map(request => request.url)).toEqual([CONVERSATIONS_URL, MESSAGES_URL])
    expect(wrapper!.findAll('[data-testid="inia-turn"]')).toHaveLength(1)
  })

  it('shows focus on the field as a one pixel colour change, not a glow', () => {
    const focused = cssRules(sourceOf('components/organisms/IniaPanel/IniaPanel.vue')).filter(rule =>
      rule.selector.includes('.inia-panel__field:focus-within'),
    )

    expect(focused.map(rule => rule.declarations.get('border-color'))).toEqual(['var(--ring)'])
    expect(focused.some(rule => rule.declarations.has('box-shadow'))).toBe(false)
  })

  describe('while the view of a workbook change is open', () => {
    const LEFT = 'The change to Example spread.xlsx is no longer waiting for your decision, so its view closed. The conversation shows what happened to it.'
    const paragraph: ReportProposalItem = { id: 'item-1', kind: 'paragraph', paragraphId: 'p-net', section: 'Capital Adequacy', subheading: 'Net capital', oldText: '<p>It was $421.6m.</p>', newText: '<p>It was $412.6m.</p>', explanation: '', sources: [] }
    const spread: ReportProposalItem = {
      ...paragraph,
      id: 'item-2',
      kind: 'workbook',
      paragraphId: '',
      workbook: { documentId: 'wb-1', name: 'Example spread.xlsx', paragraphIds: [], checked: true, passed: true, recalculated: true, pendingDocumentId: 'wb-2', cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120' }], movedResultCount: 0, movedResults: [], keptCells: [] },
    }
    const entryWith = (version: string, ...items: ReportProposalItem[]): ProposalSetEntry => ({
      set: { id: 'set-1', state: 'open', staleReason: null, version, summary: '', items },
      request: { turnId: 'turn-1', message: 'Set it to 120.', place: null },
      cardTurnId: 'turn-1',
      incomplete: false,
      working: false,
    })

    it.each([
      ['its change leaves the draft', () => entryWith('v2', paragraph)],
      ['the draft was decided elsewhere', () => null],
    ])('gives focus to the message box when %s and the view closes', async (_name, next) => {
      changes.value = entryWith('v1', paragraph, spread)
      await mountPanel()
      await wrapper!.get('[data-testid="workbook-card"] button').trigger('click')
      await flushPromises()
      expect(document.querySelector('[data-testid="workbook-changes"]')!.contains(document.activeElement)).toBe(true)

      changes.value = next()
      await flushPromises()
      await new Promise(resolve => setTimeout(resolve))

      expect(document.querySelector('[data-testid="workbook-changes"]')).toBeNull()
      expect(problem().text()).toBe(LEFT)
      expect(document.activeElement).toBe(box().element)
    })
  })
})

describe('Inia motion', () => {
  it.each(['components/atoms/IniaMark/IniaMark.vue', 'components/molecules/IniaTurn/IniaTurn.vue'])(
    'stills every animation of %s under reduced motion',
    path => {
      const rules = cssRules(sourceOf(path))
      const animated = rules.filter(rule => !rule.media && (rule.declarations.get('animation') ?? 'none') !== 'none')
      const stilled = new Set(
        rules
          .filter(rule => rule.media?.includes('prefers-reduced-motion: reduce') && rule.declarations.get('animation') === 'none')
          .map(rule => rule.selector),
      )

      expect(animated.length).toBeGreaterThan(0)
      expect(animated.map(rule => rule.selector).filter(selector => !stilled.has(selector))).toEqual([])
    },
  )
})
