import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { computed, defineComponent, h, provide, ref } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import API from '@/api'
import { EN } from '@/assets/locales/en'
import type { ReportConversation, ReportProposalItem, ReportProposalSet, ReportTurn } from '@/api/reportConversation/schema'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import { draftOf, INIA_REVIEW_KEY, proposalSetsOf } from '@/lib/proposalSets'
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

const NOTICE = 'Liquidity · Funding still states $421.6m, which these changes replace: check it, then edit it by hand or ask Inia to update it.'
const UNDO_NOTICE = 'Liquidity · Funding still states $412.6m, which this undo replaced: check it, and edit it by hand if it should change too.'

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
const decided: string[] = []
const failed: string[] = []
const stepped: number[] = []
const changeAt = ref<number | null>(null)
let reviewed = 0

const Host = defineComponent({
  setup() {
    const { data } = API.ReportConversation.useGetConversation('exec-1', 'conv-1')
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
      reviewDraft: () => {
        reviewed++
        changeAt.value = 0
      },
      changeStep: () => (changeAt.value === null ? null : { number: changeAt.value + 1, count: 3, visited: true }),
      stepChange: by => {
        stepped.push(by)
        changeAt.value = Math.max(0, Math.min(2, changeAt.value! + by))
      },
      changeView: () => 'changes',
      setChangeView: () => {},
    })
    return () => {
      const turn = data.value?.turns[0]
      return h('div', [
        turn?.proposalSet ? h(IniaProposalSet, { set: turn.proposalSet, turnId: turn.id }) : null,
        draft.value ? h(IniaProposalSet, { set: draft.value.set, pinned: true, onDecided: (text: string) => decided.push(text), onFailed: (text: string) => failed.push(text) }) : null,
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
    stepped.length = 0
    changeAt.value = null
    reviewed = 0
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

  it('pins the open draft above the box, not on the message, with Review, Accept all and Discard, and keeps the rest behind Details', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))

    expect(wrapper!.findAll('[data-testid="inia-set"]')).toHaveLength(1)
    expect(get('inia-set').classes()).toContain('inia-set--pinned')
    expect(get('inia-set').attributes('role')).toBe('region')
    expect(get('inia-set').text()).toContain('Changes to 3 paragraphs')
    expect(get('inia-set-review').text()).toBe('Review')
    expect(get('inia-set-accept').text()).toBe('Accept all')
    expect(get('inia-set-discard').text()).toBe('Discard')
    expect(find('inia-set-redo').exists()).toBe(false)
    await get('inia-set-review').trigger('click')
    expect(reviewed).toBe(1)
    const toggle = get('inia-set-details-toggle')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(find('inia-set-details').exists()).toBe(false)

    await toggle.trigger('click')

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(toggle.attributes('aria-controls')).toBe(get('inia-set-details').attributes('id'))
  })

  it('shows a stepper beside Review once Review is pressed, steps through the changes with it, and stops at each end', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))
    expect(find('inia-set-stepper').exists()).toBe(false)

    await get('inia-set-review').trigger('click')

    expect(get('inia-set-count').text()).toBe('Change 1 of 3 in the text')
    expect(get('inia-set-previous').attributes('aria-label')).toBe('Previous change')
    expect(get('inia-set-next').attributes('aria-label')).toBe('Next change')
    expect(get('inia-set-previous').attributes('aria-disabled')).toBe('true')
    await get('inia-set-previous').trigger('click')
    expect(stepped).toEqual([])

    await get('inia-set-next').trigger('click')
    await get('inia-set-next').trigger('click')

    expect(stepped).toEqual([1, 1])
    expect(get('inia-set-count').text()).toBe('Change 3 of 3 in the text')
    expect(get('inia-set-next').attributes('aria-disabled')).toBe('true')
    expect(get('inia-set-previous').attributes('aria-disabled')).toBeUndefined()
    await get('inia-set-next').trigger('click')
    expect(stepped).toEqual([1, 1])
  })

  it('offers no stepper on a stale set or on a set in the conversation', async () => {
    changeAt.value = 0
    await mountSet(setOf('stale', [FIGURE], 'handEdit'))

    expect(find('inia-set-stepper').exists()).toBe(false)
  })

  it('shows in Details each place, what it changes, Inia\'s reason and where each new figure comes from, with the download sentence last, and claims no check', async () => {
    await mountSet(setOf('open', [FIGURE, FROM_YOU, REWORDED]))
    await get('inia-set-details-toggle').trigger('click')

    const places = wrapper!.findAll('[data-testid="inia-set-place"]')
    expect(places.map(place => place.get('[data-testid="inia-set-where"]').text())).toEqual([
      'Capital Adequacy · Net capital',
      'Liquidity · Funding',
      'Liquidity · Outlook',
    ])
    expect(places[0]!.get('[data-testid="inia-set-figures"]').text()).toBe('$421.6m to $412.6m')
    expect(places[0]!.get('[data-testid="inia-set-figures"] s').text()).toBe('$421.6m')
    expect(places[0]!.get('[data-testid="inia-set-figures"] strong').text()).toBe('$412.6m')
    expect(places[0]!.get('[data-testid="inia-set-reason"]').text()).toBe('Page 14 gives net capital of $412.6m.')
    expect(places[0]!.get('[data-testid="inia-set-source"]').text()).toBe('$412.6m from page 14 of Annual report.pdf')
    expect(places[1]!.get('[data-testid="inia-set-figures"]').text()).toBe('Adds 4%')
    expect(places[1]!.get('[data-testid="inia-set-source"]').text()).toBe('4% from you, in this conversation')
    expect(places[1]!.text()).toContain("Inia's reason:")
    expect(places[1]!.get('[data-testid="inia-set-reason"]').text()).toBe('Used the figure you gave.')
    expect(places[2]!.find('[data-testid="inia-set-figures"]').exists()).toBe(false)
    expect(places[2]!.get('[data-testid="inia-set-reworded"]').text()).toBe('Reworded, no figures changed')
    expect(places[2]!.find('[data-testid="inia-set-source"]').exists()).toBe(false)
    expect(get('inia-set').text()).not.toMatch(/check|passed|verified/i)
    const details = get('inia-set-details').element
    expect(details.lastElementChild).toBe(get('inia-set-data-download').element)
    expect(get('inia-set-data-download').text()).toBe("The report's data download keeps the figures from the original run.")

    const where = places[1]!.get('button[data-testid="inia-set-where"]')
    expect(where.attributes('aria-label')).toBe('Go to Liquidity · Funding in the report')
    await where.trigger('click')
    expect(visited).toEqual(['p2'])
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
    await get('inia-set-details-toggle').trigger('click')

    expect(wrapper!.findAll('[data-testid="inia-set-source"]').map(source => source.text())).toEqual([
      '$412.6m and 18.0% from page 14 of Annual report.pdf',
      '$2.29bn from page 9 of Annual report.pdf',
    ])
  })

  it('lets the reader\'s own text set its direction, so right-to-left places and reasons read the right way', async () => {
    await mountSet(setOf('open', [item({ section: 'كفاية رأس المال', subheading: null, explanation: 'تذكر الصفحة 14 صافي رأس المال.' })]))
    await get('inia-set-details-toggle').trigger('click')

    expect(get('inia-set-where').get('span').attributes('dir')).toBe('auto')
    expect(get('inia-set-where').text()).toBe('كفاية رأس المال')
    expect(get('inia-set-reason').attributes('dir')).toBe('auto')
    expect(get('inia-set-source').find('bdi').text()).toBe('$412.6m')
  })

  it('names a place that is no longer in the report, with no pin and no way to go to it', async () => {
    currentContent = {}
    await mountSet(setOf('open', [FIGURE]))
    await get('inia-set-details-toggle').trigger('click')

    expect(get('inia-set-where').element.tagName).toBe('P')
    expect(get('inia-set-where').text()).toBe('A paragraph no longer in the report')
    expect(get('inia-set-where').find('svg').exists()).toBe(false)
  })

  it('links a place that is still in the report but has no heading, under a name that says so', async () => {
    await mountSet(setOf('open', [item({ section: null, subheading: null })]))
    await get('inia-set-details-toggle').trigger('click')

    const where = get('inia-set-where')
    expect(where.element.tagName).toBe('BUTTON')
    expect(where.text()).toBe('A paragraph without a heading')
    expect(where.attributes('aria-label')).toBe('Go to the paragraph without a heading in the report')
    await where.trigger('click')
    expect(visited).toEqual(['p1'])
  })

  it('lists several figures as a sentence, and says a place changes no figure even when it cites a source', async () => {
    await mountSet(
      setOf('open', [
        item({ oldText: '<p>Net capital was $421.6m, or 18.4%.</p>', newText: '<p>Net capital was $412.6m, or 18.0%.</p>' }),
        item({ id: 'item-2', paragraphId: 'p2', oldText: '<p>Funding was stable.</p>', newText: '<p>Funding held steady.</p>' }),
      ]),
    )
    await get('inia-set-details-toggle').trigger('click')

    const places = wrapper!.findAll('[data-testid="inia-set-place"]')
    expect(places[0]!.get('[data-testid="inia-set-figures"]').text()).toBe('$421.6m and 18.4% to $412.6m and 18.0%')
    expect(places[0]!.get('[data-testid="inia-set-figures"] s bdi').text()).toBe('$421.6m and 18.4%')
    expect(places[0]!.get('[data-testid="inia-set-figures"] strong bdi').text()).toBe('$412.6m and 18.0%')
    expect(places[1]!.get('[data-testid="inia-set-reworded"]').text()).toBe('Reworded, no figures changed')
    expect(places[1]!.get('[data-testid="inia-set-source"]').text()).toBe('$412.6m from page 14 of Annual report.pdf')
  })

  it('leaves out the download sentence when no figure changed', async () => {
    await mountSet(setOf('open', [REWORDED]))
    await get('inia-set-details-toggle').trigger('click')

    expect(find('inia-set-data-download').exists()).toBe(false)
    expect(get('inia-set').text()).toContain('Changes to 1 paragraph')
  })

  it('accepts the draft at the version shown, tells the panel, and leaves the done line with Undo on the message', async () => {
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

  it('offers Ask Inia to redo and Discard on a stale set, not Accept, names why each moved place changed, and redo asks for the set\'s paragraphs, not the first request again', async () => {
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
        body: {
          message:
            'Redo your changes to Capital Adequacy · Net capital; Liquidity · Funding on the current text. The report changed after you proposed them, so they were not accepted.',
          place: null,
        },
      }),
    ])
    expect(find('inia-set-redo').exists()).toBe(false)
  })

  it('names the draft choices for the whole draft, and keeps its alert region on the page before any failure', async () => {
    await mountSet(setOf('open', [FIGURE]))

    expect(get('inia-set-accept').attributes('aria-label')).toBe("Accept all of Inia's changes")
    expect(get('inia-set-discard').attributes('aria-label')).toBe("Discard all of Inia's changes")
    expect(get('inia-set-details-toggle').attributes('aria-label')).toBe("Details of Inia's changes")
    expect(get('inia-set-review').attributes('aria-label')).toBe('Review: go to the first change in the report')
    expect(get('inia-set-problem').attributes('role')).toBe('alert')
    expect(get('inia-set-problem').text()).toBe('')
  })

  it('says why a draft went stale when Accept found its paragraph moved', async () => {
    currentContent = { p1: '<p>Net capital was $400m.</p>' }
    await mountSet(setOf('stale', [FIGURE], 'paragraphChanged'))

    await get('inia-set-details-toggle').trigger('click')

    expect(get('inia-set-moved').text()).toBe('Changed since Inia proposed this. The paragraph changed after Inia first proposed a change to it.')
    expect(get('inia-set-redo').exists()).toBe(true)
  })

  it('names the choices on a stale set after its request', async () => {
    await mountSet(setOf('stale', [FIGURE], 'handEdit'))

    expect(get('inia-set-discard').attributes('aria-label')).toBe('Discard the changes for “Net capital should be $412.6m.”')
    expect(get('inia-set-details-toggle').attributes('aria-label')).toBe('Details of the changes for “Net capital should be $412.6m.”')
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

    expect(get('inia-set-source').text()).toBe('$412.6m from Annual report.pdf')
  })

  it('says an incomplete set cannot be accepted, and offers only Discard', async () => {
    await mountSet({ ...setOf('open', [FIGURE]), incomplete: true }, 'stoppedAtCap')

    expect(get('inia-set-incomplete').text()).toBe(
      'Inia stopped before it finished these changes, so they cannot be accepted. Discard them, or ask Inia again.',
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
