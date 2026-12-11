import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { computed, defineComponent, h, provide } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportConversation, ReportProposalItem, ReportProposalSet, ReportTurn } from '@/api/reportConversation/schema'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import { INIA_REVIEW_KEY, proposalSetsOf } from '@/lib/proposalSets'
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
const visited: string[] = []

const Host = defineComponent({
  setup() {
    const { data } = API.ReportConversation.useGetConversation('exec-1', 'conv-1')
    const panelSend = API.ReportConversation.useSendMessage('exec-1')
    sendFromPanel = message => panelSend.mutateAsync({ conversationId: 'conv-1', request: { message, place: null } })
    const entries = computed(() => proposalSetsOf(data.value?.turns ?? []))
    provide(INIA_REVIEW_KEY, {
      executionId: 'exec-1',
      conversationId: () => 'conv-1',
      changeAt: () => null,
      entryOf: setId => entries.value.get(setId) ?? null,
      currentContentOf: paragraphId => currentContent[paragraphId] ?? null,
      showRequest: () => {},
      goToParagraph: paragraphId => visited.push(paragraphId),
    })
    return () => {
      const turn = data.value?.turns[0]
      return turn?.proposalSet ? h(IniaProposalSet, { set: turn.proposalSet, turnId: turn.id }) : null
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
    currentContent = {}
    visited.length = 0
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

  it('ends an open set with Accept changes and Discard, and keeps the rest behind Details', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))

    expect(get('inia-set').text()).toContain('Changes to 3 paragraphs are marked in the report.')
    expect(get('inia-set-accept').text()).toBe('Accept changes')
    expect(get('inia-set-discard').text()).toBe('Discard')
    expect(find('inia-set-redo').exists()).toBe(false)
    const toggle = get('inia-set-details-toggle')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(find('inia-set-details').exists()).toBe(false)

    await toggle.trigger('click')

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(toggle.attributes('aria-controls')).toBe(get('inia-set-details').attributes('id'))
  })

  it('shows in Details each place with its figures and kind, the cited source and the download sentence, and claims no check', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))
    await get('inia-set-details-toggle').trigger('click')

    const places = wrapper!.findAll('[data-testid="inia-set-place"]')
    expect(places.map(place => place.get('[data-testid="inia-set-kind"]').text())).toEqual(['From the document', 'From you', 'Reworded'])
    expect(places[0]!.text()).toContain('Capital Adequacy · Net capital')
    expect(places[0]!.text()).toContain('$421.6m to $412.6m')
    expect(places[0]!.get('[data-testid="inia-set-source"]').text()).toBe('$412.6m: Annual report.pdf, page 14')
    expect(places[1]!.get('[data-testid="inia-set-source"]').text()).toBe('4%: from you in this conversation')
    expect(places[1]!.text()).toContain("Inia's explanation: Used the figure you gave.")
    expect(get('inia-set').text()).not.toMatch(/check|passed|verified/i)
    expect(get('inia-set-data-download').text()).toBe("The report's data download keeps the figures from the original run.")

    await places[1]!.get('button').trigger('click')
    expect(visited).toEqual(['p2'])
  })

  it('leaves out the download sentence when no figure changed', async () => {
    await mountSet(setOf('open', [REWORDED]))
    await get('inia-set-details-toggle').trigger('click')

    expect(find('inia-set-data-download').exists()).toBe(false)
    expect(get('inia-set').text()).toContain('Changes to 1 paragraph are marked in the report.')
  })

  it('accepts at the version shown, then says so with Undo, announces it and moves focus to the line', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU]))
    onPost = () => {
      thread = { ...thread, turns: [turnWith(setOf('accepted', [FIGURE, FROM_YOU]))] }
      return { status: 204 }
    }

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([expect.objectContaining({ url: `${SET_URL}/accept`, body: { version: 'v1' } })])
    const done = get('inia-set-done')
    expect(done.text()).toContain('Accepted 2 changes.')
    expect(get('inia-set-undo').text()).toBe('Undo')
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-status').attributes('role')).toBe('status')
    expect(get('inia-set-status').text()).toBe('Accepted 2 changes.')
    expect(document.activeElement).toBe(done.element)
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

  it('keeps the set open with the platform message when Accept fails', async () => {
    await mountSet(setOf('open', [FIGURE]))
    onPost = () => ({ status: 409, data: { title: 'These changes include a workbook, which cannot be accepted yet, so nothing was accepted.' } })

    await get('inia-set-accept').trigger('click')
    await flushPromises()

    expect(get('inia-set-problem').text()).toBe('These changes include a workbook, which cannot be accepted yet, so nothing was accepted.')
    expect(get('inia-set-problem').attributes('role')).toBe('alert')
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

    expect(get('inia-set-problem').text()).toBe(CHANGED)
    expect(find('inia-set-stale').exists()).toBe(true)
    expect(find('inia-set-accept').exists()).toBe(false)
  })

  it('offers Ask Inia to redo and Discard on a stale set, not Accept, and names why each moved place changed', async () => {
    currentContent = { p1: '<p>Net capital was $400m.</p>', p2: FROM_YOU.oldText! }
    await mountSet(setOf('stale', [FIGURE, FROM_YOU], 'handEdit'))

    expect(get('inia-set-stale').text()).toContain('The report changed since Inia proposed this')
    expect(get('inia-set').text()).not.toContain('are marked in the report')
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-redo').text()).toBe('Ask Inia to redo')
    expect(get('inia-set-discard').text()).toBe('Discard')
    await get('inia-set-details-toggle').trigger('click')
    const moved = wrapper!.findAll('[data-testid="inia-set-moved"]')
    expect(moved).toHaveLength(1)
    expect(moved[0]!.text()).toBe('Changed since Inia proposed this. The paragraph was edited by hand.')

    onPost = () => ({ status: 202, data: turnWith(setOf('open', [])) })
    await get('inia-set-redo').trigger('click')
    await flushPromises()

    expect(posts()).toEqual([
      expect.objectContaining({
        url: `${CONVERSATION_URL}/messages`,
        body: { message: 'Net capital should be $412.6m.', place: { paragraphId: 'p1', quote: '$421.6m' } },
      }),
    ])
    expect(find('inia-set-redo').exists()).toBe(false)
  })

  it('names each choice after its request, and keeps its alert region on the page before any failure', async () => {
    await mountSet(setOf('open', [FIGURE]))

    expect(get('inia-set-accept').attributes('aria-label')).toBe('Accept changes for “Net capital should be $412.6m.”')
    expect(get('inia-set-discard').attributes('aria-label')).toBe('Discard the changes for “Net capital should be $412.6m.”')
    expect(get('inia-set-details-toggle').attributes('aria-label')).toBe('Details of the changes for “Net capital should be $412.6m.”')
    expect(get('inia-set-problem').attributes('role')).toBe('alert')
    expect(get('inia-set-problem').text()).toBe('')
  })

  it('offers no Accept while Inia still answers a later message in the conversation', async () => {
    await mountSet(setOf('open', [FIGURE]), 'completed', [{ ...turnWith(setOf('open', [])), id: 'turn-2', status: 'running', proposalSet: null }])

    expect(find('inia-set-accept').exists()).toBe(false)
    expect(get('inia-set-working').text()).toBe('Inia is still answering in this conversation. Accept these changes when it has answered.')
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
    await get('inia-set-details-toggle').trigger('click')

    expect(get('inia-set-source').text()).toBe('$412.6m: Annual report.pdf')
  })

  it('says an incomplete set cannot be accepted, and offers only Discard', async () => {
    await mountSet(setOf('open', [FIGURE]), 'stoppedAtCap')

    expect(get('inia-set-incomplete').text()).toBe(
      'Inia stopped before it finished these changes, so they cannot be accepted. Discard them, or ask Inia again.',
    )
    expect(find('inia-set-accept').exists()).toBe(false)
    expect(find('inia-set-redo').exists()).toBe(false)
    expect(get('inia-set-discard').exists()).toBe(true)
  })
})
