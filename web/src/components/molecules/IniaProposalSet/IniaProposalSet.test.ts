import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { computed, defineComponent, h, provide, ref } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportConversation, ReportProposalItem, ReportProposalSet, ReportProposalWorkbook, ReportTurn } from '@/api/reportConversation/schema'
import type { ReportWorkbookVersion } from '@/api/workflowReports/schema'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import { draftOf, INIA_REVIEW_KEY, proposalSetsOf } from '@/lib/proposalSets'
import { headlineWarnings } from '@/lib/workbookChanges'
import IniaProposalSet from './IniaProposalSet.vue'

const BASE = 'api/v1/workflow-reports/exec-1'
const CONVERSATION_URL = `${BASE}/conversations/conv-1`
const SET_URL = `${BASE}/proposal-sets/set-1`
const CHANGED = 'The paragraph "Capital Adequacy · Net capital" changed since this was proposed, so nothing was accepted. Ask Inia to propose the change again.'

const item = (overrides: Partial<ReportProposalItem>): ReportProposalItem => ({
  id: 'item-1',
  kind: 'paragraph',
  paragraphId: 'p1',
  section: 'Capital Adequacy',
  subheading: 'Net capital',
  oldText: '<p>Net capital was $421.6m.</p>',
  newText: '<p>Net capital was $412.6m.</p>',
  explanation: 'Page 14 gives net capital of $412.6m.',
  sources: [{ figure: '$412.6m', fromYou: false, document: 'Annual report.pdf', page: 14 }],
  ...overrides,
})

const FIGURE = item({})
const FROM_YOU = item({
  id: 'item-2',
  paragraphId: 'p2',
  section: 'Liquidity',
  subheading: 'Funding',
  oldText: '<p>Funding was stable.</p>',
  newText: '<p>Funding fell 4%.</p>',
  explanation: 'Used the figure you gave.',
  sources: [{ figure: '4%', fromYou: true }],
})
const REWORDED = item({
  id: 'item-3',
  paragraphId: 'p3',
  section: 'Liquidity',
  subheading: 'Outlook',
  oldText: '<p>The outlook is fine.</p>',
  newText: '<p>The outlook is stable.</p>',
  explanation: 'Plainer word.',
  sources: [],
})

const setOf = (state: ReportProposalSet['state'], items: ReportProposalItem[], staleReason: ReportProposalSet['staleReason'] = null): ReportProposalSet => ({
  id: 'set-1',
  state,
  staleReason,
  version: 'v1',
  summary: `${items.length} paragraphs`,
  items,
})

const NOTICE = 'Liquidity · Funding still shows the old figure $421.6m. Ask Inia to update it, or check it yourself.'
const UNDO_NOTICE = 'Liquidity · Funding still shows $412.6m, the figure from before this undo. Please check it.'

const turnWith = (set: ReportProposalSet, status: ReportTurn['status'] = 'completed'): ReportTurn => ({
  id: 'turn-1',
  number: 1,
  message: 'Net capital should be $412.6m.',
  place: { paragraphId: 'p1', section: 'Capital Adequacy', subheading: 'Net capital', quote: '$421.6m' },
  status,
  reason: null,
  answer: 'I propose correcting it.',
  citations: [],
  steps: [],
  proposalSet: set,
  createdAt: '2026-12-09T10:00:00Z',
  completedAt: '2026-12-09T10:01:00Z',
})

let thread: ReportConversation
let onPost: (request: Sent) => Answer
let sent: Sent[]
let wrapper: VueWrapper | null = null
let currentContent: Record<string, string>
let sendFromPanel: (message: string) => Promise<unknown>
let refetchThread: () => Promise<unknown>
const visited: string[] = []
const decided: string[] = []
const failed: string[] = []
const left: string[] = []
const busyId = ref<string | null>(null)

const Host = defineComponent({
  setup() {
    const { data, refetch } = API.ReportConversation.useGetConversation('exec-1', 'conv-1')
    refetchThread = refetch
    const panelSend = API.ReportConversation.useSendMessage('exec-1')
    sendFromPanel = message => panelSend.mutateAsync({ conversationId: 'conv-1', request: { message, place: null } })
    const entries = computed(() => proposalSetsOf(data.value?.turns ?? []))
    const draft = computed(() => draftOf(entries.value))
    provide(INIA_REVIEW_KEY, {
      executionId: 'exec-1',
      conversationId: () => 'conv-1',
      changeAt: () => null,
      entryOf: setId => entries.value.get(setId) ?? null,
      currentContentOf: paragraphId => currentContent[paragraphId] ?? null,
      goToParagraph: paragraphId => visited.push(paragraphId),
      draft: () => draft.value,
      changeView: () => 'changes',
      unreadOf: () => null,
      readAgain: async () => {},
    })
    return () => {
      const turn = data.value?.turns[0]
      return h('div', [
        turn?.proposalSet ? h(IniaProposalSet, { set: turn.proposalSet, turnId: turn.id, busyId: busyId.value }) : null,
        draft.value ? h(IniaProposalSet, { set: draft.value.set, pinned: true, busyId: busyId.value, onDecided: (text: string) => decided.push(text), onFailed: (text: string) => failed.push(text), onLeft: (text: string) => left.push(text) }) : null,
      ])
    }
  },
})

const mountSet = async (set: ReportProposalSet, status: ReportTurn['status'] = 'completed', later: ReportTurn[] = []) => {
  thread = { id: 'conv-1', executionId: 'exec-1', enabled: true, turns: [turnWith(set, status), ...later] }
  wrapper = mount(Host, {
    attachTo: document.body,
    global: {
      plugins: [
        [VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }) }],
        createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false }),
      ],
    },
  })
  await flushPromises()
  return wrapper
}

const find = (testId: string) => wrapper!.find(`[data-testid="${testId}"]`)
const get = (testId: string) => wrapper!.get(`[data-testid="${testId}"]`)
const inPage = (testId: string) => document.querySelector<HTMLElement>(`[data-testid="${testId}"]`)
const textOf = (element: Element | null | undefined) => element?.textContent?.replace(/\s+/g, ' ').trim()
const lines = () => wrapper!.findAll('[data-testid="inia-set-change"]')
const openLine = (index = 0) => lines()[index]!.get('[data-testid="inia-set-where"]').trigger('click')
/** The line as it reads on the screen: its name, then what changed. */
const lineText = (line: ReturnType<typeof lines>[number]) => `${line.get('[data-testid="inia-change-row-name"]').text()} | ${line.get('.change-row__value').text()}`
const posts = () => sent.filter(request => request.method === 'POST')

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

describe('IniaProposalSet', () => {
  beforeEach(() => {
    currentContent = { p1: FIGURE.oldText!, p2: FROM_YOU.oldText!, p3: REWORDED.oldText! }
    visited.length = 0
    decided.length = 0
    failed.length = 0
    onPost = () => ({ status: 204 })
    sent = answerService(API.ReportConversation.service.instance, request =>
      request.method === 'GET' && request.url === CONVERSATION_URL ? { status: 200, data: thread } : onPost(request),
    )
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    document.body.innerHTML = ''
  })

  it('pins the open draft above the box, not on the message: one line for each change, then Accept all or Discard all, and nothing else', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))

    expect(wrapper!.findAll('[data-testid="inia-set"]')).toHaveLength(1)
    expect(get('inia-set').classes()).toContain('inia-set--pinned')
    expect(get('inia-set').attributes('role')).toBe('region')
    expect(lines().map(lineText)).toEqual(['Net capital | $421.6m→ to $412.6m', 'Funding | adds 4%', 'Outlook | wording only'])
    expect(get('inia-set').findAll('button').map(button => button.text())).toEqual([
      expect.stringContaining('Net capital'),
      expect.stringContaining('Funding'),
      expect.stringContaining('Outlook'),
      'Accept all',
      'Discard all',
    ])
  })

  it('names two changes under the same heading with their sections', async () => {
    await mountSet(setOf('open', [FIGURE, item({ id: 'item-2', paragraphId: 'p2', section: 'Peers' })]))

    expect(lines().map(line => line.get('[data-testid="inia-change-row-name"]').text())).toEqual(['Capital Adequacy · Net capital', 'Peers · Net capital'])
  })

  it('reads Accept, not Accept all, on a draft with one change', async () => {
    await mountSet(setOf('open', [FIGURE]))

    expect(get('inia-set-accept').text()).toBe('Accept')
  })

  it('lists the first 5 of more than 6 changes, says how many there are, and shows the rest in place', async () => {
    const seven = [1, 2, 3, 4, 5, 6, 7].map(number => item({ id: `item-${number}`, paragraphId: `p${number}`, subheading: `Place ${number}` }))
    await mountSet(setOf('open', seven))
    const toggle = get('inia-set-all')
    expect(lines()).toHaveLength(5)
    expect(toggle.text()).toBe('Show all 7 changes')
    expect(toggle.attributes('aria-expanded')).toBe('false')

    await toggle.trigger('click')

    expect(lines()).toHaveLength(7)
    expect(toggle.attributes('aria-expanded')).toBe('true')
    wrapper!.unmount()

    await mountSet(setOf('open', seven.slice(0, 6)))

    expect(lines()).toHaveLength(6)
    expect(find('inia-set-all').exists()).toBe(false)
  })

  it('shows a change in the report when its line is pressed, and opens Inia\'s reason and the source of each new figure under it, one line at a time', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))
    const line = lines()[0]!.get('[data-testid="inia-set-where"]')
    expect(line.attributes('aria-expanded')).toBe('false')
    expect(line.text()).toContain("Shows it in the report, with Inia's reason")
    expect(find('inia-set-reasons').exists()).toBe(false)

    await openLine(0)

    expect(visited).toEqual(['p1'])
    expect(line.attributes('aria-expanded')).toBe('true')
    expect(document.getElementById(line.attributes('aria-controls')!)).toBe(get('inia-set-reasons').element)
    expect(get('inia-set-reason').text()).toBe("Inia's reason: Page 14 gives net capital of $412.6m.")
    expect(get('inia-set-source').text()).toBe('$412.6m from page 14 of Annual report.pdf')
    expect(get('inia-set-data-download').text()).toBe("The report's data download keeps the figures from the original run.")
    expect(get('inia-set').text()).not.toMatch(/passed|verified/i)

    await openLine(1)

    expect(visited).toEqual(['p1', 'p2'])
    expect(wrapper!.findAll('[data-testid="inia-set-reasons"]')).toHaveLength(1)
    expect(get('inia-set-reason').text()).toBe("Inia's reason: Used the figure you gave.")
    expect(get('inia-set-source').text()).toBe('4% from you, in this conversation')

    await openLine(1)

    expect(visited).toEqual(['p1', 'p2'])
    expect(find('inia-set-reasons').exists()).toBe(false)
  })

  it('names each document page once, with every figure Inia took from it', async () => {
    await mountSet(
      setOf('open', [
        item({
          sources: [
            { figure: '$412.6m', fromYou: false, document: 'Annual report.pdf', page: 14 },
            { figure: '18.0%', fromYou: false, document: 'Annual report.pdf', page: 14 },
            { figure: '$2.29bn', fromYou: false, document: 'Annual report.pdf', page: 9 },
          ],
        }),
      ]),
    )
    await openLine()

    expect(wrapper!.findAll('[data-testid="inia-set-source"]').map(source => source.text())).toEqual([
      '$412.6m and 18.0% from page 14 of Annual report.pdf',
      '$2.29bn from page 9 of Annual report.pdf',
    ])
  })

  it('lets the reader\'s own text set its direction, so right-to-left places and reasons read the right way', async () => {
    await mountSet(setOf('open', [item({ section: 'كفاية رأس المال', subheading: null, explanation: 'تذكر الصفحة 14 صافي رأس المال.' })]))
    await openLine()

    expect(get('inia-change-row-name').attributes('dir')).toBe('auto')
    expect(get('inia-change-row-name').text()).toBe('كفاية رأس المال')
    expect(get('inia-set-reason').attributes('dir')).toBe('auto')
    expect(get('inia-set-source').find('bdi').text()).toBe('$412.6m')
  })

  it('names a place that is no longer in the report, gives its reason, and goes nowhere', async () => {
    currentContent = {}
    await mountSet(setOf('open', [FIGURE]))

    expect(get('inia-change-row-name').text()).toBe('A paragraph no longer in the report')
    await openLine()

    expect(get('inia-set-reason').text()).toContain('Page 14')
    expect(visited).toEqual([])
  })

  it('links a place that is still in the report but has no heading, under a name that says so', async () => {
    await mountSet(setOf('open', [item({ section: null, subheading: null })]))

    expect(get('inia-change-row-name').text()).toBe('A paragraph without a heading')
    await openLine()
    expect(visited).toEqual(['p1'])
  })

  it('lists two figures as a sentence, counts more than two, and says a place changes no figure even when it cites a source', async () => {
    await mountSet(
      setOf('open', [
        item({ oldText: '<p>Net capital was $421.6m, or 18.4%.</p>', newText: '<p>Net capital was $412.6m, or 18.0%.</p>' }),
        item({ id: 'item-2', paragraphId: 'p2', subheading: 'Funding', oldText: '<p>Funding was stable.</p>', newText: '<p>Funding held steady.</p>' }),
        item({ id: 'item-3', paragraphId: 'p3', subheading: 'Peers', oldText: '<p>1.1x, 1.2x and 1.3x.</p>', newText: '<p>2.1x, 2.2x and 2.3x.</p>' }),
      ]),
    )

    expect(lines().map(lineText)).toEqual(['Net capital | $421.6m and 18.4%→ to $412.6m and 18.0%', 'Funding | wording only', 'Peers | 3 figures changed'])
    await openLine(1)
    expect(get('inia-set-source').text()).toBe('$412.6m from page 14 of Annual report.pdf')
  })

  it('says that text or a table was added where nothing old was removed, however many figures came with it', async () => {
    const table = '<table><tr><td>FY27</td><td>49,646</td></tr><tr><td>FY28</td><td>51,135</td></tr></table>'
    await mountSet(
      setOf('open', [
        item({ oldText: '<p>Sales grew.</p>', newText: '<p>Sales grew.</p><p>At 3%, 4% and 5% growth they reach 49,646, 50,128 and 50,610.</p>' }),
        item({ id: 'item-2', paragraphId: 'p2', subheading: 'Projection', oldText: '<p>Sales grew.</p>', newText: `<p>Sales grew.</p>${table}` }),
      ]),
    )

    expect(lines().map(lineText)).toEqual(['Net capital | Text added', 'Projection | Table added'])
  })

  it('leaves out the download sentence when no figure changed', async () => {
    await mountSet(setOf('open', [REWORDED]))
    await openLine()

    expect(find('inia-set-data-download').exists()).toBe(false)
  })

  it('accepts the draft at the version shown, tells the panel, and leaves the done line with Undo on the message', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU]))
    onPost = () => {
      thread = { ...thread, turns: [turnWith(setOf('accepted', [FIGURE, FROM_YOU]))] }
      return { status: 204 }
    }

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/accept`, body: { version: 'v1', confirmed: false } })])
    const done = get('inia-set-done')
    expect(done.text()).toContain('Accepted 2 changes.')
    expect(get('inia-set-undo').text()).toBe('Undo')
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(wrapper!.findAll('[data-testid="inia-set"]')).toHaveLength(1)
    expect(decided).toEqual(['Accepted 2 changes.'])
  })

  it('undoes an accepted set in one click', async () => {
    await mountSet(setOf('accepted', [FIGURE]))
    onPost = () => {
      thread = { ...thread, turns: [turnWith(setOf('restored', [FIGURE]))] }
      return { status: 204 }
    }

    await get('inia-set-undo').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/restore` })])
    expect(get('inia-set-done').text()).toBe('Undone. The text is back as it was before.')
    expect(document.activeElement).toBe(get('inia-set-done').element)
  })

  it('discards the set and says nothing changed', async () => {
    await mountSet(setOf('open', [FIGURE]))
    onPost = () => {
      thread = { ...thread, turns: [turnWith(setOf('discarded', [FIGURE]))] }
      return { status: 204 }
    }

    await get('inia-set-discard').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/discard` })])
    expect(get('inia-set-done').text()).toBe('Discarded. Nothing changed.')
    expect(decided).toEqual(['Discarded. Nothing changed.'])
  })

  it('disables both choices while one is pending', async () => {
    await mountSet(setOf('open', [FIGURE]))
    const release = holdPosts()

    await get('inia-set-accept').trigger('click')
    await get('inia-set-discard').trigger('click')

    expect(get('inia-set-accept').attributes('aria-disabled')).toBe('true')
    expect(get('inia-set-discard').attributes('aria-disabled')).toBe('true')
    release()
    await flushPromises()
    expect(posts().map(request => request.url)).toEqual([`${SET_URL}/accept`])
  })

  it('keeps the draft open and hands the platform message to the panel when Accept fails', async () => {
    await mountSet(setOf('open', [FIGURE]))
    onPost = () => ({ status: 409, data: { title: 'These changes include a workbook, which cannot be accepted yet, so nothing was accepted.' } })

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(failed).toEqual(['', 'These changes include a workbook, which cannot be accepted yet, so nothing was accepted.'])
    expect(get('inia-set-problem').text()).toBe('')
    expect(get('inia-set-accept').attributes('aria-disabled')).toBeUndefined()
  })

  it('shows a refusal as stale, then the stale state', async () => {
    await mountSet(setOf('open', [FIGURE]))
    onPost = () => {
      thread = { ...thread, turns: [turnWith(setOf('stale', [FIGURE], 'handEdit'))] }
      return { status: 409, data: { title: CHANGED } }
    }

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(failed.at(-1)).toBe(CHANGED)
    expect(find('inia-set-stale').exists()).toBe(true)
    expect(find('inia-set-accept').exists()).toBe(false)
  })

  it('offers Ask Inia to redo and Discard all on a stale set, not Accept, names why each moved place changed, and redo asks for the set\'s paragraphs, not the first request again', async () => {
    currentContent = { p1: '<p>Net capital was $400m.</p>', p2: FROM_YOU.oldText! }
    await mountSet(setOf('stale', [FIGURE, FROM_YOU], 'handEdit'))

    expect(get('inia-set-stale').text()).toBe('The report changed after Inia proposed this, so it cannot be accepted.')
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-redo').text()).toBe('Ask Inia to redo')
    expect(get('inia-set-discard').text()).toBe('Discard all')
    expect(lines().map(line => line.text().includes('Changed since Inia proposed this.'))).toEqual([true, false])
    await openLine()
    expect(get('inia-set-moved').text()).toBe('Changed since Inia proposed this. The paragraph was edited by hand.')

    onPost = () => ({ status: 202, data: turnWith(setOf('open', [])) })
    await get('inia-set-redo').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([
      expect.objectContaining({
        url: `${CONVERSATION_URL}/messages`,
        body: {
          message:
            'Redo your changes to Capital Adequacy · Net capital; Liquidity · Funding on the current text. The report changed after you proposed them, so they were not accepted.',
          place: null,
        },
      }),
    ])
    expect(find('inia-set-redo').exists()).toBe(false)
  })

  it('names the draft choices for the whole draft, or for its one change, and keeps its alert region on the page before any failure', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU]))

    expect(get('inia-set-accept').attributes('aria-label')).toBe("Accept all of Inia's changes")
    expect(get('inia-set-discard').attributes('aria-label')).toBe("Discard all of Inia's changes")
    expect(get('inia-set-problem').attributes('role')).toBe('alert')
    expect(get('inia-set-problem').text()).toBe('')
    wrapper!.unmount()

    await mountSet(setOf('open', [FIGURE]))

    expect(get('inia-set-accept').attributes('aria-label')).toBe("Accept Inia's change")
    expect(get('inia-set-discard').attributes('aria-label')).toBe("Discard Inia's change")
  })

  it('says why a draft went stale when Accept found its paragraph moved', async () => {
    currentContent = { p1: '<p>Net capital was $400m.</p>' }
    await mountSet(setOf('stale', [FIGURE], 'paragraphChanged'))
    await openLine()

    expect(get('inia-set-moved').text()).toBe('Changed since Inia proposed this. The paragraph changed after Inia first proposed a change to it.')
    expect(get('inia-set-redo').exists()).toBe(true)
  })

  it('names the choices on a stale set after its request', async () => {
    await mountSet(setOf('stale', [FIGURE], 'handEdit'))

    expect(get('inia-set-discard').attributes('aria-label')).toBe('Discard the changes for “Net capital should be $412.6m.”')
    expect(get('inia-set-redo').attributes('aria-label')).toBe('Ask Inia to redo “Net capital should be $412.6m.”')
    wrapper!.unmount()

    await mountSet(setOf('stale', [FIGURE, FROM_YOU], 'handEdit'))
    expect(get('inia-set-discard').text()).toBe('Discard all')
    expect(get('inia-set-discard').attributes('aria-label')).toBe('Discard all the changes for “Net capital should be $412.6m.”')
  })

  it('offers no Accept while Inia still answers a later message in the conversation', async () => {
    await mountSet(setOf('open', [FIGURE]), 'completed', [{ ...turnWith(setOf('open', [])), id: 'turn-2', status: 'running', proposalSet: null }])

    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-working').text()).toBe('You can accept when Inia has finished its answer.')
    expect(get('inia-set-discard').exists()).toBe(true)
  })

  it('offers no Accept from the moment another message is sent, before the conversation lists it', async () => {
    await mountSet(setOf('open', [FIGURE]))
    const release = holdPosts()

    const sent = sendFromPanel('Also fix the funding paragraph.')
    await flushPromises()

    expect(find('inia-set-accept').exists()).toBe(false)
    expect(find('inia-set-working').exists()).toBe(true)
    onPost = () => ({ status: 202, data: { ...turnWith(setOf('open', [])), id: 'turn-2', status: 'waiting', proposalSet: null } })
    release()
    await sent
    await flushPromises()
  })

  it('leaves out an empty document or page from a source line', async () => {
    await mountSet(setOf('open', [item({ sources: [{ figure: '$412.6m', fromYou: false, document: 'Annual report.pdf', page: null }] })]))
    await openLine()

    expect(get('inia-set-source').text()).toBe('$412.6m from Annual report.pdf')
  })

  it('says an incomplete set cannot be accepted, and offers only Discard', async () => {
    await mountSet({ ...setOf('open', [FIGURE]), incomplete: true }, 'stoppedAtCap')

    expect(get('inia-set-incomplete').text()).toBe(
      'Inia stopped before it finished, so this cannot be accepted. Discard it, then ask again.',
    )
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(find('inia-set-redo').exists()).toBe(false)
    expect(get('inia-set-discard').exists()).toBe(true)
  })

  it('shows the one sentence when a place still states a replaced figure, and nothing when none does', async () => {
    await mountSet({ ...setOf('open', [FIGURE]), figureNotice: NOTICE })

    expect(get('inia-set-figure-notice').text()).toBe(NOTICE)
    expect(get('inia-set-accept').exists()).toBe(true)
    wrapper!.unmount()

    await mountSet(setOf('open', [FIGURE]))

    expect(find('inia-set-figure-notice').exists()).toBe(false)
  })

  it('holds the sentence back while Inia still answers in the conversation', async () => {
    await mountSet({ ...setOf('open', [FIGURE]), figureNotice: NOTICE }, 'completed', [{ ...turnWith(setOf('open', [])), id: 'turn-2', status: 'running', proposalSet: null }])

    expect(find('inia-set-figure-notice').exists()).toBe(false)
  })

  it('keeps the sentence under the done line of an accepted set, when the stale place is in the report', async () => {
    await mountSet({ ...setOf('accepted', [FIGURE]), figureNotice: NOTICE })

    expect(get('inia-set-done').text()).toContain('Accepted 1 change.')
    expect(get('inia-set-figure-notice').text()).toBe(NOTICE)
  })

  it('shows the sentence of an Undo under the done line, and none on a discarded set', async () => {
    await mountSet({ ...setOf('restored', [FIGURE]), figureNotice: UNDO_NOTICE })

    expect(get('inia-set-done').text()).toContain('Undone.')
    expect(get('inia-set-figure-notice').text()).toBe(UNDO_NOTICE)
    wrapper!.unmount()

    await mountSet({ ...setOf('discarded', [FIGURE]), figureNotice: NOTICE })

    expect(find('inia-set-figure-notice').exists()).toBe(false)
  })
})

const WORKBOOK: ReportProposalWorkbook = {
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120', oldShown: '100', newShown: '120', row: 'Revenue' }],
  movedResultCount: 2,
  movedResults: [{ cell: 'Summary!C4', oldValue: '0.18', newValue: '0.2', oldShown: '18.0%', newShown: '20.0%' }],
  keptCells: [{ cell: "'Ratio sheet'!E2", value: '1.5', calculated: '#NAME?' }],
  headline: [],
}

const workbookItem = (workbook: Partial<ReportProposalWorkbook> = {}) =>
  item({
    id: 'item-wb',
    kind: 'workbook',
    paragraphId: '',
    section: null,
    subheading: null,
    oldText: null,
    newText: '',
    explanation: 'Changed the revenue input.',
    sources: [],
    workbook: { ...WORKBOOK, ...workbook },
  })

const VERSIONS: ReportWorkbookVersion[] = [
  { number: 2, kind: 'accept', by: 'Analyst', at: '2026-12-09T10:02:00Z', fileId: 'wb-2', wordFileId: null, request: 'Use 120', explanation: null, restoredVersion: null, cells: [{ cell: 'Inputs!B7', oldValue: '100', newValue: '120' }], current: true },
  { number: 1, kind: 'original', by: null, at: '2026-12-09T09:00:00Z', fileId: 'wb-1', wordFileId: null, request: null, explanation: null, restoredVersion: null, cells: [], current: false },
]

const RATING = 'Rating (Scorecard!C7) moves from BB to B in Example spread.xlsx. The request did not mention it.'

const openWorkbook = async () => {
  await get('inia-change-row').trigger('click')
  await flushPromises()
}
const openDetail = async () => {
  inPage('workbook-see-detail')!.click()
  await flushPromises()
}

describe('IniaProposalSet with a workbook', () => {
  let otherRequests: Sent[]
  let preview: Answer

  beforeEach(() => {
    currentContent = { p1: FIGURE.oldText! }
    decided.length = 0
    busyId.value = null
    preview = { status: 409 }
    onPost = () => ({ status: 204 })
    sent = answerService(API.ReportConversation.service.instance, request =>
      request.method === 'GET' && request.url === CONVERSATION_URL ? { status: 200, data: thread } : onPost(request),
    )
    answerService(API.WorkflowReports.service.instance, ({ url }) => (url.endsWith('/preview') ? preview : { status: 200, data: VERSIONS }))
    otherRequests = answerService(API.Files.service.instance, () => ({ status: 200, data: 'bytes' }))
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    document.body.innerHTML = ''
  })

  it('puts one workbook change in one line that opens the changes, and leaves the file, its results and its cells to that view', async () => {
    await mountSet(setOf('open', [workbookItem()]))

    expect(lines().map(lineText)).toEqual(['Excel: Revenue | 100→ to 120'])
    expect(get('inia-change-row').attributes('aria-haspopup')).toBe('dialog')
    expect(get('inia-change-row').text()).toContain('Opens the changes')
    expect(get('inia-set-accept').text()).toBe('Accept')
    expect(get('inia-set').text()).not.toContain('Example spread')
  })

  it('says Accept all in the changes view too when the draft holds another change', async () => {
    await mountSet(setOf('open', [FIGURE, workbookItem()]))
    await openWorkbook()

    expect([textOf(inPage('workbook-changes-accept')), textOf(inPage('workbook-changes-discard'))]).toEqual(['Accept all', 'Discard all'])
  })

  it('names each workbook when the draft changes more than one', async () => {
    await mountSet(setOf('open', [workbookItem(), { ...workbookItem({ documentId: 'wb-9', name: 'Peers.xlsx' }), id: 'item-wb-9' }]))

    expect(lines().map(line => line.get('[data-testid="inia-change-row-name"]').text())).toEqual(['Example spread.xlsx: Revenue', 'Peers.xlsx: Revenue'])
  })

  it('gives two workbooks that would read the same their full names, in the lines, the sheet and its warnings', async () => {
    const names = ['Example spread-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5.xlsx', 'Example spread-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d6.xlsx']
    const [first, second] = names.map((name, index) => ({ ...workbookItem({ documentId: `wb-${index}`, name, headline: [`Rating (Scorecard!C${index}) moves from BB to B in ${name}.`] }), id: `item-wb-${index}` }))
    await mountSet({ ...setOf('open', [first!, second!]) })

    expect(lines().map(line => line.get('[data-testid="inia-change-row-name"]').text())).toEqual(names.map(name => `${name}: Revenue`))
    await openWorkbook()
    expect(textOf(inPage('workbook-changes-title'))).toBe(names[0])
    expect(headlineWarnings(setOf('open', [first!, second!]))).toEqual(names.map((name, index) => `Rating (Scorecard!C${index}) moves from BB to B in ${name}.`))
  })

  it('shows one value and the reason in the line where the change reads the same', async () => {
    await mountSet(setOf('open', [workbookItem({ cells: [{ ...WORKBOOK.cells[0]!, oldValue: '100', newValue: '100', newShown: '100', oldFormula: 'SUM(B1:B6)', newFormula: null }] })]))

    expect(lines().map(lineText)).toEqual(['Excel: Revenue | 100 (formula replaced by a number)'])
  })

  it('drops the id a run adds to a file name, and keeps the full name one step away', async () => {
    const name = 'Example spread-3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5.xlsx'
    await mountSet({ ...setOf('open', [workbookItem({ name, headline: [`Rating (Scorecard!C7) moves from BB to B in ${name}.`] })]) })

    expect(get('inia-change-row-name').attributes('title')).toBe(name)
    await openWorkbook()

    expect(textOf(inPage('workbook-changes-title'))).toBe('Example spread.xlsx')
    expect(textOf(inPage('workbook-changes-warning'))).toContain('Rating (Scorecard!C7) moves from BB to B.')
    expect(inPage('workbook-changes-title')!.title).toBe(name)
  })

  it('counts the changed cells of a workbook change with several', async () => {
    await mountSet(setOf('open', [workbookItem({ cells: [WORKBOOK.cells[0]!, { cell: 'Inputs!B8', oldValue: '1', newValue: '2' }] })]))

    expect(lines().map(lineText)).toEqual(['Excel: 2 cells changed | '])
  })

  it('opens the changes on their title, downloads the proposed file, and gives focus back to the row on Escape', async () => {
    await mountSet(setOf('open', [workbookItem()]))
    ;(get('inia-change-row').element as HTMLElement).focus()

    await openWorkbook()

    const dialog = inPage('workbook-changes')!
    expect(textOf(dialog.querySelector('h2'))).toBe('Example spread.xlsx')
    expect(textOf(inPage('workbook-changes-description'))).toBe('Proposed by Inia. Nothing changes until you accept.')
    expect(document.activeElement).toBe(inPage('workbook-changes-title'))
    expect(get('inia-change-row').attributes('aria-expanded')).toBe('true')

    await openDetail()
    expect(document.activeElement).toBe(inPage('workbook-back'))

    inPage('workbook-changes-download')!.click()
    await flushPromises()
    expect(otherRequests).toEqual([expect.objectContaining({ method: 'GET', url: 'api/v1/files/wb-2', params: { disposition: 'download' } })])

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    await flushPromises()
    await flushPromises()

    expect(inPage('workbook-changes')).toBeNull()
    expect(document.activeElement).toBe(get('inia-change-row').element)
  })

  it.each([
    ['workbook-changes-accept', `${SET_URL}/accept`],
    ['workbook-changes-discard', `${SET_URL}/discard`],
  ])('decides from the changes view with %s, as the card does', async (button, url) => {
    await mountSet(setOf('open', [workbookItem()]))
    await openWorkbook()

    inPage(button)!.click()
    await flushPromises()
    await flushPromises()

    expect(inPage('workbook-changes')).toBeNull()
    expect(posts().map(request => request.url)).toEqual([url])
  })

  describe('while the changes view closes', () => {
    const presence = document.createElement('style')
    const closing = async () => {
      document.querySelector('[role="dialog"]')!.dispatchEvent(Object.assign(new Event('animationend', { bubbles: true }), { animationName: 'view-out' }))
      await flushPromises()
      await flushPromises()
    }
    const pressThen = async (button: string, next: ReportProposalSet) => {
      await mountSet(setOf('open', [workbookItem()]))
      await openWorkbook()
      inPage(button)!.click()
      thread = { ...thread, turns: [turnWith(next)] }
      await refetchThread()
      await flushPromises()
      expect([inPage('workbook-changes') !== null, posts().length]).toEqual([true, 0])
      await closing()
    }

    beforeEach(() => {
      left.length = 0
      failed.length = 0
      vi.stubGlobal('CSS', { escape: (text: string) => text })
      presence.textContent = '[data-state="open"] { animation-name: view-in } [data-state="closed"] { animation-name: view-out }'
      document.head.append(presence)
    })
    afterEach(() => {
      presence.remove()
      vi.unstubAllGlobals()
    })

    it.each([
      ['workbook-changes-accept', 'These changes were updated as you pressed Accept, so nothing was accepted. Read them again, then choose.'],
      ['workbook-changes-discard', 'These changes were updated as you pressed Discard, so nothing was discarded. Read them again, then choose.'],
    ])('decides nothing with %s when the draft changed after the press, and says so', async (button, words) => {
      await pressThen(button, { ...setOf('open', [workbookItem({ pendingDocumentId: 'wb-3' })]), version: 'v2' })

      expect(posts()).toEqual([])
      expect(failed.at(-1)).toBe(words)
      expect(document.activeElement).toBe(get('inia-change-row').element)
    })

    it('says so too when the draft was decided elsewhere after the press', async () => {
      await mountSet(setOf('open', [workbookItem()]))
      await openWorkbook()
      inPage('workbook-changes-accept')!.click()
      thread = { ...thread, turns: [turnWith(setOf('discarded', [workbookItem()]))] }
      await refetchThread()
      await flushPromises()

      expect(posts()).toEqual([])
      expect(left).toEqual(['The change to Example spread.xlsx is no longer waiting for your decision, so its view closed. The conversation shows what happened to it.'])
    })
  })

  it('says why the view closed when its change leaves the draft while it is open, and says nothing when it was closed', async () => {
    left.length = 0
    await mountSet(setOf('open', [FIGURE, workbookItem()]))
    await openWorkbook()

    thread = { ...thread, turns: [turnWith({ ...setOf('open', [FIGURE]), version: 'v2' })] }
    await refetchThread()
    await flushPromises()

    expect(inPage('workbook-changes')).toBeNull()
    expect(left).toEqual(['The change to Example spread.xlsx is no longer waiting for your decision, so its view closed. The conversation shows what happened to it.'])

    wrapper!.unmount()
    await mountSet(setOf('open', [FIGURE, workbookItem()]))
    thread = { ...thread, turns: [turnWith({ ...setOf('open', [FIGURE]), version: 'v2' })] }
    await refetchThread()
    await flushPromises()
    expect(left).toHaveLength(1)
  })

  it('asks to confirm a warning also when Accept is pressed in the changes view', async () => {
    await mountSet({ ...setOf('open', [workbookItem({ headline: [RATING] })]), headlineWarning: RATING })
    await openWorkbook()

    inPage('workbook-changes-accept')!.click()
    await flushPromises()
    await flushPromises()

    expect(document.querySelector('[role="alertdialog"]')?.textContent).toContain('Accept changes that carry a warning?')
    expect(posts()).toEqual([])
  })

  it('says the moved results are not known when the workbook could not be recalculated, and never that nothing moved', async () => {
    await mountSet(setOf('open', [workbookItem({ recalculated: false, movedResults: [], movedResultCount: 0, keptCells: [] })]))

    expect(get('inia-set-not-recalculated').text()).toBe('The Excel file could not be recalculated, so its results are not confirmed.')
    await openWorkbook()
    expect(inPage('workbook-brief-none')).toBeNull()
    expect(textOf(inPage('workbook-changes-not-recalculated'))).toContain('could not be recalculated')
  })

  it('keeps the line after Accept, and the changes view names the version it made', async () => {
    await mountSet(setOf('accepted', [workbookItem()]))
    await flushPromises()

    expect(lines().map(lineText)).toEqual(['Excel: Revenue | 100→ to 120'])
    await openWorkbook()
    expect(textOf(inPage('workbook-changes-description'))).toContain('Accepted as version 2.')
    expect(inPage('workbook-changes-download')).not.toBeNull()
    expect(inPage('workbook-changes-accept')).toBeNull()
    expect(inPage('workbook-changes-discard')).toBeNull()
  })

  it('reads Discarded on a discarded set and offers no download', async () => {
    await mountSet(setOf('discarded', [workbookItem()]))

    expect(get('inia-set-done').text()).toBe('Discarded. Nothing changed.')
    await openWorkbook()
    expect(inPage('workbook-changes-download')).toBeNull()
    expect(inPage('workbook-changes-accept')).toBeNull()
  })

  const messageSent = () => (posts()[0]!.body as { message: string }).message
  const pressRedo = async () => {
    onPost = () => ({ status: 202, data: turnWith(setOf('open', [])) })
    await get('inia-set-redo').trigger('click')
    await flushPromises()
  }

  it('names the workbook in the redo of a set that changes only a workbook, and never sends an empty place', async () => {
    await mountSet(setOf('stale', [workbookItem()], 'otherSet'))

    expect(get('inia-set-stale').text()).toBe('The Excel file changed after Inia proposed this, so it cannot be accepted.')
    await pressRedo()

    expect(messageSent()).toBe('Redo your change to the workbook Example spread.xlsx on its current version. The workbook changed after you proposed it, so it was not accepted.')
  })

  it('names the paragraphs and the workbook in the redo of a mixed set, and a paragraph without a heading in words, not by its id', async () => {
    const untitled = (id: string) => item({ id: `item-${id}`, paragraphId: id, section: null, subheading: null })
    await mountSet(setOf('stale', [FIGURE, untitled('p8'), untitled('p9'), workbookItem()], 'handEdit'))
    await pressRedo()

    expect(messageSent()).toBe(
      'Redo your changes to Capital Adequacy · Net capital; 2 paragraphs without a heading on the current text, and to the workbook Example spread.xlsx on its current version. The report or the workbook changed after you proposed them, so they were not accepted.',
    )
  })

  it.each([
    [{ passed: false, pendingDocumentId: null }, 'did not pass the workbook check'],
    [{ checked: false, passed: false, pendingDocumentId: null }, 'could not be checked'],
  ])('offers Ask Inia to try again, not Accept all, on a draft whose workbook cannot be accepted, and says why', async (workbook, reason) => {
    await mountSet(setOf('open', [FIGURE, workbookItem(workbook)]))

    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-blocked').text()).toBe(`The Excel file ${reason}, so none of these changes can be accepted.`)
    expect(get('inia-set-discard').exists()).toBe(true)
    const retry = get('inia-set-retry')
    expect(retry.text()).toBe('Ask Inia to try again')
    expect(retry.attributes('aria-label')).toBe('Ask Inia to try again with Example spread.xlsx')

    onPost = () => ({ status: 202, data: turnWith(setOf('open', [])) })
    await retry.trigger('click')
    await flushPromises()

    expect(messageSent()).toBe(`Propose your change to the workbook Example spread.xlsx again. The file ${reason}, so these changes could not be accepted.`)
    expect(decided).toEqual([''])
  })

  it.each([
    [
      'failed', [{ passed: false }, { passed: false }],
      'Example spread.xlsx and Peers.xlsx did not pass the workbook check, so none of these changes can be accepted.',
      'Propose your changes to the workbooks Example spread.xlsx and Peers.xlsx again. The files did not pass the workbook check, so these changes could not be accepted.',
    ],
    [
      'could not be checked', [{ checked: false, passed: false }, { checked: false, passed: false }],
      'Example spread.xlsx and Peers.xlsx could not be checked, so none of these changes can be accepted.',
      'Propose your changes to the workbooks Example spread.xlsx and Peers.xlsx again. The files could not be checked, so these changes could not be accepted.',
    ],
    [
      'failed or could not be checked', [{ checked: false, passed: false }, { passed: false }],
      'Peers.xlsx did not pass the workbook check and Example spread.xlsx could not be checked, so none of these changes can be accepted.',
      'Propose your changes to the workbooks Peers.xlsx and Example spread.xlsx again. Peers.xlsx did not pass the workbook check and Example spread.xlsx could not be checked, so these changes could not be accepted.',
    ],
  ])('names every workbook that %s in the reason and in the one message it sends', async (_name, [first, second], reason, message) => {
    await mountSet(setOf('open', [
      workbookItem({ pendingDocumentId: null, ...first }),
      { ...workbookItem({ documentId: 'wb-8', name: 'Passed.xlsx' }), id: 'item-wb-8' },
      { ...workbookItem({ documentId: 'wb-9', name: 'Peers.xlsx', pendingDocumentId: null, ...second }), id: 'item-wb-9' },
    ]))

    expect(get('inia-set-blocked').text()).toBe(reason)
    expect(get('inia-set-retry').attributes('aria-label')).toMatch(/^Ask Inia to try again with .+ and .+$/)
    onPost = () => ({ status: 202, data: turnWith(setOf('open', [])) })
    await get('inia-set-retry').trigger('click')
    await flushPromises()

    expect(posts()).toHaveLength(1)
    expect(messageSent()).toBe(message)
  })

  it.each([
    ['inia-set-retry', setOf('open', [workbookItem({ passed: false, pendingDocumentId: null })])],
    ['inia-set-redo', setOf('stale', [workbookItem()], 'otherSet')],
  ])('makes %s wait while Inia answers elsewhere, as Send does, and says why', async (button, set) => {
    busyId.value = 'busy-line'
    await mountSet(set)

    expect(get(button).attributes('aria-disabled')).toBe('true')
    expect(get(button).attributes('aria-describedby')).toBe('busy-line')
    await get(button).trigger('click')
    await flushPromises()
    expect(posts()).toEqual([])

    busyId.value = null
    await flushPromises()
    expect(get(button).attributes('aria-disabled')).toBeUndefined()
    expect(get(button).attributes('aria-describedby')).toBeUndefined()
  })

  it('says why the only change cannot be accepted, in the singular', async () => {
    await mountSet(setOf('open', [workbookItem({ passed: false, pendingDocumentId: null })]))

    expect(get('inia-set-blocked').text()).toBe('The Excel file did not pass the workbook check, so this change cannot be accepted.')
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-retry').exists()).toBe(true)
  })

  it('waits for the answer, with no warning and no choice to try again, while a file is not checked yet', async () => {
    await mountSet(setOf('open', [workbookItem({ checked: false, passed: false, pendingDocumentId: null })]), 'running')

    expect(get('inia-set-working').text()).toBe('You can accept when Inia has finished its answer.')
    expect(find('inia-set-blocked').exists()).toBe(false)
    expect(find('inia-set-retry').exists()).toBe(false)
  })

  const refusedUndo = (title: string) => () => ({ status: 409, data: { title, status: 409, code: 'ReportProposalSet.ChangedAfterAccept' } })
  const undo = async () => {
    await get('inia-set-undo').trigger('click')
    await flushPromises()
    return get('inia-set-problem').text()
  }
  const WORKBOOK_MOVED = 'The workbook Example spread.xlsx has a newer version than the one these changes made, so nothing was undone. To go back, open History beside the workbook at the top of the report and restore the version you want.'

  it.each([
    ['The paragraph "Example spread.xlsx" changed after these changes were accepted, so nothing was undone. Edit it by hand to change it back.', [FIGURE, workbookItem()]],
  ])('says a workbook has a newer version when that is why an Undo is refused, not that a paragraph changed', async (title, items) => {
    await mountSet(setOf('accepted', items))
    onPost = refusedUndo(title)

    expect(await undo()).toBe(WORKBOOK_MOVED)
  })

  it.each([
    [[workbookItem()], 'The workbook Example spread.xlsx is no longer in this report, so its change cannot be undone.'],
    [
      [workbookItem(), { ...workbookItem({ documentId: 'wb-9', name: 'Peers.xlsx' }), id: 'item-wb-9' }],
      'A workbook these changes edited is no longer in this report, so nothing was undone. To take back the change to another workbook, open History beside it at the top of the report and restore the version you want.',
    ],
  ])('says a workbook is gone, not that it has a newer version, when the platform knows no name for it', async (items, message) => {
    await mountSet(setOf('accepted', items))
    onPost = refusedUndo('The report changed after these changes were accepted, so nothing was undone. Edit the paragraphs by hand to change them back.')

    expect(await undo()).toBe(message)
  })

  it.each([
    'The paragraph "Capital Adequacy · Net capital" changed after these changes were accepted, so nothing was undone. Edit it by hand to change it back.',
    'The paragraph "Example spread" changed after these changes were accepted, so nothing was undone. Edit it by hand to change it back.',
  ])('keeps the platform message when a paragraph is why the Undo is refused, even one headed like the workbook', async title => {
    await mountSet(setOf('accepted', [FIGURE, workbookItem()]))
    onPost = refusedUndo(title)

    expect(await undo()).toBe(title)
  })

  it('accepts a set with no warning in one click, without asking to confirm', async () => {
    await mountSet(setOf('open', [workbookItem()]))

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(document.querySelector('[role="alertdialog"]')).toBeNull()
    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/accept`, body: { version: 'v1', confirmed: false } })])
  })

  it('asks to confirm a set with a warning, opens on Cancel, and accepts only from its confirm button', async () => {
    await mountSet({ ...setOf('open', [workbookItem({ headline: [RATING] })]), headlineWarning: RATING })
    const accept = get('inia-set-accept')
    expect(accept.attributes('aria-haspopup')).toBe('dialog')

    await accept.trigger('click')
    await flushPromises()

    const dialog = document.querySelector<HTMLElement>('[role="alertdialog"]')!
    expect(dialog.textContent).toContain('Accept changes that carry a warning?')
    expect(dialog.querySelector('[data-testid="inia-set-confirm-warnings"]')?.textContent).toContain(`Warning: ${RATING}`)
    expect(document.activeElement?.textContent?.trim()).toBe('Cancel')
    expect(posts()).toEqual([])

    ;(document.activeElement as HTMLElement).click()
    await flushPromises()
    expect(document.querySelector('[role="alertdialog"]')).toBeNull()
    expect(posts()).toEqual([])
    expect(document.activeElement).toBe(get('inia-set-accept').element)

    await get('inia-set-accept').trigger('click')
    await flushPromises()
    const confirm = [...document.querySelectorAll<HTMLButtonElement>('[role="alertdialog"] button')].find(button => button.textContent?.trim() === 'Accept with these warnings')!
    confirm.click()
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/accept`, body: { version: 'v1', confirmed: true } })])
  })

  it('closes the warnings confirmation and returns focus to Accept all when the set changes while it is open', async () => {
    await mountSet({ ...setOf('open', [workbookItem({ headline: [RATING] })]), headlineWarning: RATING })
    await get('inia-set-accept').trigger('click')
    await flushPromises()
    expect(document.querySelector('[role="alertdialog"]')).not.toBeNull()

    thread = { ...thread, turns: [turnWith({ ...setOf('open', [workbookItem({ headline: [RATING] })]), headlineWarning: RATING, version: 'v2' })] }
    await refetchThread()
    await flushPromises()

    expect(document.querySelector('[role="alertdialog"]')).toBeNull()
    expect(document.activeElement).toBe(get('inia-set-accept').element)
    expect(posts()).toEqual([])
  })
})
