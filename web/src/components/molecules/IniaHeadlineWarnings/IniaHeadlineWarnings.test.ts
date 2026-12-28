import { afterEach, describe, expect, it } from 'vitest'
import { defineComponent, h, provide } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import type { ReportProposalSet, ReportTurn } from '@/api/reportConversation/schema'
import IniaTurn from '@/components/molecules/IniaTurn/IniaTurn.vue'
import { INIA_REVIEW_KEY, proposalSetsOf } from '@/lib/proposalSets'

const RATING = 'Rating (Scorecard!C7) moves from BB to B in Example spread.xlsx. The request did not mention it.'
const UNAVAILABLE = 'The workbook Example spread.xlsx could not be recalculated after Inia stopped, so the moved results listed are the ones Inia\'s file stores. Open the file and check its figures before you accept.'

const setOf = (state: ReportProposalSet['state'], headline: string[]): ReportProposalSet => ({
  id: 'set-1',
  state,
  version: 'v1',
  summary: '1 workbook',
  headlineWarning: headline.join(' ') || null,
  items: [
    {
      id: 'item-wb',
      kind: 'workbook',
      paragraphId: '',
      newText: '',
      explanation: 'Changed the input.',
      sources: [],
      workbook: {
        documentId: 'wb-1',
        name: 'Example spread.xlsx',
        paragraphIds: [],
        checked: true,
        passed: true,
        recalculated: !headline.includes(UNAVAILABLE),
        pendingDocumentId: 'wb-2',
        cells: [],
        movedResultCount: 0,
        movedResults: [],
        keptCells: [],
        headline,
      },
    },
  ],
})

const turnOf = (set: ReportProposalSet): ReportTurn => ({
  id: 'turn-1',
  number: 1,
  message: 'Use 120 for revenue.',
  status: 'completed',
  answer: 'I changed the revenue input.',
  citations: [],
  steps: [],
  proposalSet: set,
  createdAt: '2026-12-09T10:00:00Z',
  completedAt: '2026-12-09T10:01:00Z',
})

let wrapper: VueWrapper | null = null

const mountTurn = async (set: ReportProposalSet) => {
  const turn = turnOf(set)
  const entries = proposalSetsOf([turn])
  const Host = defineComponent({
    setup() {
      provide(INIA_REVIEW_KEY, {
        executionId: 'exec-1',
        conversationId: () => 'conv-1',
        changeAt: () => null,
        entryOf: setId => entries.get(setId) ?? null,
        currentContentOf: () => null,
        goToParagraph: () => {},
        draft: () => null,
        reviewDraft: () => {},
        changeStep: () => null,
        stepChange: () => {},
        changeView: () => 'changes',
        setChangeView: () => {},
        unreadOf: () => null,
        readAgain: async () => {},
      })
      return () => h('ol', [h(IniaTurn, { turn })])
    },
  })
  wrapper = mount(Host, {
    global: {
      plugins: [
        [VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: false, enabled: false } } }) }],
        createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false }),
      ],
    },
  })
  await flushPromises()
}

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
})

describe('IniaHeadlineWarnings', () => {
  it('puts each warning at the top of the answer, before the reply, with hidden text for its icon', async () => {
    await mountTurn(setOf('open', [UNAVAILABLE, RATING]))

    const list = wrapper!.get('[data-testid="inia-headline-warnings"]')
    expect(list.attributes('aria-label')).toBe('Warnings about Inia\'s changes')
    const warnings = wrapper!.findAll('[data-testid="inia-headline-warning"]')
    expect(warnings.map(warning => warning.text())).toEqual([`Warning: ${UNAVAILABLE}`, `Warning: ${RATING}`])
    expect(warnings[0]!.get('svg').attributes('aria-hidden')).toBe('true')
    const answer = wrapper!.get('[data-testid="inia-turn-answer"]').element
    expect(list.element.compareDocumentPosition(answer) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it('says the workbook could not be recalculated, and never that nothing moved', async () => {
    await mountTurn(setOf('open', [UNAVAILABLE]))

    const text = wrapper!.get('[data-testid="inia-headline-warnings"]').text()
    expect(text).toContain('could not be recalculated')
    expect(text.toLowerCase()).not.toContain('nothing moved')
  })

  it('shows nothing without a warning, and nothing once the set is discarded', async () => {
    await mountTurn(setOf('open', []))
    expect(wrapper!.find('[data-testid="inia-headline-warnings"]').exists()).toBe(false)
    wrapper!.unmount()

    await mountTurn(setOf('discarded', [RATING]))
    expect(wrapper!.find('[data-testid="inia-headline-warnings"]').exists()).toBe(false)
  })
})
