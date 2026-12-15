<script setup lang="ts">
import { computed, inject, nextTick, ref, useId, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import { Check, ChevronDown } from '@lucide/vue'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import { Button } from '@/components/ui/button'
import api from '@/api'
import type { SetDecision } from '@/api/reportConversation'
import type { ReportProposalSet, ReportProposalSource } from '@/api/reportConversation/schema'
import { extractApiErrorMessage } from '@/api/base/errors'
import { shortQuote, whereOfTurn } from '@/lib/iniaWorkspace'
import { CHANGE_VIEWS, changesAFigure, figureChangeOf, placeKindOf } from '@/lib/proposalChanges'
import { hasMoved, INIA_REVIEW_KEY, isReviewable, paragraphItems, staleReasonKey } from '@/lib/proposalSets'

const {
  set,
  turnId = null,
  pinned = false,
  onDecided,
  onFailed,
} = defineProps<{
  set: ReportProposalSet
  turnId?: string | null
  pinned?: boolean
  onDecided?: (text: string) => void
  onFailed?: (text: string) => void
}>()

const { t } = useI18n()
const review = inject(INIA_REVIEW_KEY, null)
const entry = computed(() => review?.entryOf(set.id) ?? null)
const isDraft = computed(() => review?.draft()?.set.id === set.id)
const shown = computed(() => !!review && (pinned ? isDraft.value : entry.value?.cardTurnId === turnId && !isDraft.value))

const decide = api.ReportConversation.useDecideSet(() => review?.executionId ?? '')
const asking = api.ReportConversation.useSendMessage(() => review?.executionId ?? '')
const pending = computed(() => decide.isPending.value || asking.isPending.value)
const sending = api.ReportConversation.useIsSendingMessage(() => review?.executionId ?? '')
const working = computed(() => !!entry.value?.working || sending.value)

const detailsId = useId()
const detailsOpen = ref(false)
const problem = ref('')
const announcement = ref('')
const redone = ref(false)
const doneLine = useTemplateRef<HTMLElement>('doneLine')

const items = computed(() => paragraphItems(set))
const count = computed(() => items.value.length)
const open = computed(() => !!entry.value && isReviewable(entry.value))
const incomplete = computed(() => set.state === 'open' && !!entry.value?.incomplete)
const stale = computed(() => set.state === 'stale')
const deciding = computed(() => open.value || stale.value || incomplete.value)
const request = computed(() => ({ request: shortQuote(entry.value?.request.message ?? '') }))
const label = (cardKey: string, draftKey: string) => (pinned ? t(`shared.inia.changes.${draftKey}`) : t(`shared.inia.changes.${cardKey}`, request.value))
const showsViews = computed(() => pinned && open.value)
const changeView = computed(() => review?.changeView() ?? 'changes')
const figureNotice = computed(() => ((open.value && !working.value) || set.state === 'accepted' || set.state === 'restored' ? set.figureNotice : null))

const doneText = computed(() => {
  if (set.state === 'accepted') {
    return t('shared.inia.changes.accepted', { count: count.value }, count.value)
  }
  return set.state === 'restored' ? t('shared.inia.changes.restored') : t('shared.inia.changes.discarded')
})

const sourceLine = (source: ReportProposalSource) => {
  if (source.fromYou) {
    return t('shared.inia.changes.sourceFromYou', { figure: source.figure })
  }
  const where = [source.document, source.page ? t('shared.inia.changes.page', { page: source.page }) : null].filter(Boolean).join(', ')
  return where ? t('shared.inia.changes.source', { figure: source.figure, where }) : source.figure
}

const figureLine = (before: string[], after: string[]) => {
  if (before.length && after.length) {
    return t('shared.inia.changes.figures', { before: before.join(', '), after: after.join(', ') })
  }
  if (after.length) {
    return t('shared.inia.changes.figuresAdded', { after: after.join(', ') })
  }
  return before.length ? t('shared.inia.changes.figuresRemoved', { before: before.join(', ') }) : null
}

const rows = computed(() =>
  items.value.map(item => {
    const { before, after } = figureChangeOf(item)
    return {
      item,
      where: whereOfTurn(item),
      figures: figureLine(before, after),
      kind: t(`shared.inia.changes.kind.${placeKindOf(item)}`),
      moved: stale.value && hasMoved(item, review?.currentContentOf(item.paragraphId) ?? null),
      sources: item.sources.map(sourceLine),
    }
  }),
)

const failure = (error: unknown) =>
  extractApiErrorMessage(error, t(isAxiosError(error) && !error.response ? 'shared.inia.changes.unreached' : 'shared.inia.changes.failed'))

const run = async (decision: SetDecision) => {
  if (pending.value) {
    return
  }
  problem.value = ''
  const decided = decision === 'accept' ? t('shared.inia.changes.accepted', { count: count.value }, count.value) : t('shared.inia.changes.discarded')
  onFailed?.('')
  try {
    await decide.mutateAsync({ decision, set })
  } catch (error) {
    if (pinned && onFailed) {
      onFailed(failure(error))
    } else {
      problem.value = failure(error)
    }
    return
  }
  if (pinned) {
    onDecided?.(decided)
    return
  }
  announcement.value = doneText.value
  await nextTick()
  doneLine.value?.focus()
}

const redo = async () => {
  const conversationId = review?.conversationId()
  if (pending.value || !conversationId) {
    return
  }
  problem.value = ''
  const places = [...new Set(items.value.map(item => whereOfTurn(item) ?? item.paragraphId))].join('; ')
  try {
    await asking.mutateAsync({
      conversationId,
      request: { message: t('shared.inia.changes.redoMessage', { places }), place: null },
    })
    redone.value = true
  } catch (error) {
    problem.value = failure(error)
  }
}
</script>

<template>
  <div v-if="shown" class="inia-set" :class="{ 'inia-set--pinned': pinned }" :role="pinned ? 'region' : undefined" :aria-label="pinned ? t('shared.inia.changes.draftLabel') : undefined" data-testid="inia-set">
    <p class="sr-only" role="status" data-testid="inia-set-status">{{ announcement }}</p>
    <template v-if="deciding">
      <IniaWarning v-if="stale" data-testid="inia-set-stale">{{ t('shared.inia.changes.staleCard') }}</IniaWarning>
      <IniaWarning v-else-if="incomplete" data-testid="inia-set-incomplete">{{ t('shared.inia.changes.incomplete') }}</IniaWarning>
      <IniaWarning v-if="figureNotice" data-testid="inia-set-figure-notice">{{ figureNotice }}</IniaWarning>
      <div class="inia-set__summary">
        <span v-if="pinned" class="inia-set__draft">{{ t('shared.inia.changes.draftSummary', { count }, count) }}</span>
        <span v-else-if="open">{{ t('shared.inia.changes.summary', { count }, count) }}</span>
        <button
          v-if="pinned"
          type="button"
          class="inia-set__link focus-ring"
          :aria-label="t('shared.inia.changes.reviewFor')"
          data-testid="inia-set-review"
          @click="review?.reviewDraft()"
        >
          {{ t('shared.inia.changes.review') }}
        </button>
        <button
          type="button"
          class="inia-set__link focus-ring"
          :aria-expanded="detailsOpen"
          :aria-controls="detailsId"
          :aria-label="label('detailsFor', 'draftDetailsFor')"
          data-testid="inia-set-details-toggle"
          @click="detailsOpen = !detailsOpen"
        >
          {{ t('shared.inia.changes.details') }}
          <ChevronDown class="inia-set__chevron" :class="{ 'inia-set__chevron--open': detailsOpen }" aria-hidden="true" />
        </button>
      </div>
      <div v-if="showsViews" class="inia-set__views" role="group" :aria-label="t('shared.inia.changes.view.label')" data-testid="inia-set-views">
        <button
          v-for="view in CHANGE_VIEWS"
          :key="view"
          type="button"
          class="inia-set__view focus-ring"
          :aria-pressed="changeView === view"
          :data-testid="`inia-set-view-${view}`"
          @click="review?.setChangeView(view)"
        >
          {{ t(`shared.inia.changes.view.${view}`) }}
        </button>
      </div>
      <div v-if="detailsOpen" :id="detailsId" class="inia-set__details" data-testid="inia-set-details">
        <ul class="inia-set__places" :aria-label="t('shared.inia.changes.placesLabel')">
          <li v-for="row in rows" :key="row.item.id" class="inia-set__place" data-testid="inia-set-place">
            <button type="button" class="inia-set__where focus-ring" @click="review?.goToParagraph(row.item.paragraphId)">{{ row.where }}</button>
            <p v-if="row.moved" class="inia-set__moved" data-testid="inia-set-moved">
              {{ t('shared.inia.changes.stale') }} {{ t(staleReasonKey(set)) }}
            </p>
            <p class="inia-set__line">
              <span v-if="row.figures" class="inia-set__figure">{{ row.figures }}</span>
              <span class="inia-set__kind" data-testid="inia-set-kind">{{ row.kind }}</span>
            </p>
            <ul v-if="row.sources.length" class="inia-set__sources">
              <li v-for="source in row.sources" :key="source" data-testid="inia-set-source">{{ source }}</li>
            </ul>
            <p class="inia-set__muted"><span class="inia-set__label">{{ t('shared.inia.changes.explanation') }}</span> {{ row.item.explanation }}</p>
          </li>
        </ul>
        <p v-if="changesAFigure(items)" class="inia-set__muted" data-testid="inia-set-data-download">{{ t('shared.inia.changes.dataDownload') }}</p>
      </div>
      <p v-if="open && working" class="inia-set__muted" data-testid="inia-set-working">{{ t('shared.inia.changes.working') }}</p>
    </template>
    <p class="inia-set__problem" role="alert" data-testid="inia-set-problem">{{ problem }}</p>
    <div v-if="deciding" class="inia-set__decide">
      <Button
        v-if="open && !working"
        type="button"
        size="sm"
        :aria-label="label('acceptFor', 'acceptAllFor')"
        :aria-disabled="pending || undefined"
        data-testid="inia-set-accept"
        @click="run('accept')"
      >
        {{ pinned ? t('shared.inia.changes.acceptAll') : t('shared.inia.changes.accept') }}
      </Button>
      <Button
        v-if="stale && !redone"
        type="button"
        size="sm"
        :aria-label="t('shared.inia.changes.redoFor', request)"
        :aria-disabled="pending || undefined"
        data-testid="inia-set-redo"
        @click="redo"
      >
        {{ t('shared.inia.changes.redo') }}
      </Button>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        :aria-label="label('discardFor', 'discardDraftFor')"
        :aria-disabled="pending || undefined"
        data-testid="inia-set-discard"
        @click="run('discard')"
      >
        {{ t('shared.inia.changes.discard') }}
      </Button>
    </div>
    <p v-else ref="doneLine" class="inia-set__done" tabindex="-1" data-testid="inia-set-done">
      <Check v-if="set.state === 'accepted'" class="inia-set__done-icon" aria-hidden="true" />
      <span>{{ doneText }}</span>
      <button
        v-if="set.state === 'accepted'"
        type="button"
        class="inia-set__link focus-ring"
        :aria-label="t('shared.inia.changes.undoFor', request)"
        :aria-disabled="pending || undefined"
        data-testid="inia-set-undo"
        @click="run('restore')"
      >
        {{ t('shared.inia.changes.undo') }}
      </button>
    </p>
    <IniaWarning v-if="!deciding && figureNotice" data-testid="inia-set-figure-notice">{{ figureNotice }}</IniaWarning>
  </div>
</template>

<style scoped>
.inia-set {
  display: grid;
  gap: 10px;
  min-width: 0;
  font-size: 13px;
  line-height: 1.5;
}

.inia-set--pinned {
  max-height: 40vh;
  overflow-y: auto;
  padding: 10px 12px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-2);
}

.inia-set__draft {
  color: var(--text-primary);
  font-weight: 600;
}

.inia-set__summary {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 4px 10px;
  color: var(--text-secondary);
}

.inia-set__link {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.inia-set__chevron {
  width: 13px;
  height: 13px;
  transition: transform 0.15s ease;
}

.inia-set__chevron--open {
  transform: rotate(180deg);
}

.inia-set__views {
  display: inline-flex;
  justify-self: start;
  padding: 2px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
}

.inia-set__view {
  padding: 2px 10px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.inia-set__view[aria-pressed='true'] {
  background: var(--bg-2);
  color: var(--text-primary);
  font-weight: 600;
}

.inia-set__details {
  display: grid;
  gap: 10px;
  padding: 10px 12px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
}

.inia-set__places {
  display: grid;
  gap: 12px;
}

.inia-set__place {
  display: grid;
  gap: 3px;
  min-width: 0;
  overflow-wrap: anywhere;
}

.inia-set__where {
  justify-self: start;
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-weight: 600;
  text-align: left;
}

.inia-set__where:hover {
  text-decoration: underline;
  text-underline-offset: 3px;
}

.inia-set__moved {
  color: var(--accent-warning);
  font-weight: 600;
}

.inia-set__line {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 8px;
}

.inia-set__figure {
  font-variant-numeric: tabular-nums;
}

.inia-set__kind {
  padding: 0 6px;
  border-radius: var(--radius-small);
  background: var(--bg-2);
  color: var(--text-secondary);
  font-size: 12px;
}

.inia-set__sources,
.inia-set__muted {
  color: var(--text-secondary);
}

.inia-set__label {
  font-weight: 600;
}

.inia-set__problem {
  color: var(--accent-error);
  overflow-wrap: anywhere;
}

.inia-set__decide {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.inia-set__decide :deep([aria-disabled='true']),
.inia-set__link[aria-disabled='true'] {
  opacity: 0.5;
  cursor: not-allowed;
}

.inia-set__done {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  color: var(--text-secondary);
}

.inia-set__done:focus-visible {
  outline: 2px solid var(--ring);
  outline-offset: 2px;
  border-radius: var(--radius-small);
}

.inia-set__done-icon {
  width: 13px;
  height: 13px;
  color: var(--accent-success);
}

@media (prefers-reduced-motion: reduce) {
  .inia-set__chevron {
    transition: none;
  }
}
</style>
