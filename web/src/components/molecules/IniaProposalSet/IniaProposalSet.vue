<script setup lang="ts">
import { computed, inject, nextTick, ref, useId, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import { AlertTriangle, Check, ChevronDown, FileText, Info, MapPin, UserRound } from '@lucide/vue'
import ChangeStepper from '@/components/atoms/ChangeStepper/ChangeStepper.vue'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import { Button } from '@/components/ui/button'
import api from '@/api'
import type { SetDecision } from '@/api/reportConversation'
import type { ReportProposalSet } from '@/api/reportConversation/schema'
import { extractApiErrorMessage } from '@/api/base/errors'
import { shortQuote, whereOfTurn } from '@/lib/iniaWorkspace'
import { CHANGE_VIEWS, changesAFigure, figureChangeOf, sourceReferencesOf, type SourceReference } from '@/lib/proposalChanges'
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

const { t, locale } = useI18n()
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
const step = computed(() => (showsViews.value ? (review?.changeStep() ?? null) : null))
const figureNotice = computed(() => ((open.value && !working.value) || set.state === 'accepted' || set.state === 'restored' ? set.figureNotice : null))

const doneText = computed(() => {
  if (set.state === 'accepted') {
    return t('shared.inia.changes.accepted', { count: count.value }, count.value)
  }
  return set.state === 'restored' ? t('shared.inia.changes.restored') : t('shared.inia.changes.discarded')
})

const figureKeyOf = (before: string[], after: string[]) => {
  if (before.length && after.length) {
    return 'figures'
  }
  if (after.length) {
    return 'figuresAdded'
  }
  return before.length ? 'figuresRemoved' : null
}

const sourceKeyOf = (reference: SourceReference) => {
  if (reference.fromYou) {
    return 'sourceFromYou'
  }
  return reference.page ? 'sourcePage' : 'sourceDocument'
}

const rows = computed(() => {
  const figureList = new Intl.ListFormat(locale.value, { type: 'conjunction' })
  return items.value.map(item => {
    const { before, after } = figureChangeOf(item)
    const where = whereOfTurn(item)
    return {
      item,
      gone: review ? review.currentContentOf(item.paragraphId) === null : false,
      where: where ?? t('shared.inia.changes.placeUntitled'),
      goTo: where ? t('shared.inia.changes.goTo', { where }) : t('shared.inia.changes.goToUntitled'),
      figureKey: figureKeyOf(before, after),
      before: figureList.format(before),
      after: figureList.format(after),
      moved: stale.value && hasMoved(item, review?.currentContentOf(item.paragraphId) ?? null),
      sources: sourceReferencesOf(item).map(reference => ({
        ...reference,
        key: sourceKeyOf(reference),
        figures: figureList.format(reference.figures),
      })),
    }
  })
})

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
  <div v-if="shown" class="inia-set" :class="{ 'inia-set--pinned': pinned, 'inia-set--details': detailsOpen }" :role="pinned ? 'region' : undefined" :aria-label="pinned ? t('shared.inia.changes.draftLabel') : undefined" data-testid="inia-set">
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
      <div v-if="showsViews" class="inia-set__tools">
        <ChangeStepper v-if="step?.visited" :step="step" test-id-prefix="inia-set" @step="review?.stepChange($event)" />
        <div class="inia-set__views" role="group" :aria-label="t('shared.inia.changes.view.label')" data-testid="inia-set-views">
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
      </div>
      <div v-if="detailsOpen" :id="detailsId" class="inia-set__details" data-testid="inia-set-details">
        <ul class="inia-set__places" :aria-label="t('shared.inia.changes.placesLabel')">
          <li v-for="row in rows" :key="row.item.id" class="inia-set__place" data-testid="inia-set-place">
            <p v-if="row.gone" class="inia-set__where inia-set__where--gone" data-testid="inia-set-where">{{ t('shared.inia.changes.placeGone') }}</p>
            <button
              v-else
              type="button"
              class="inia-set__where focus-ring"
              :aria-label="row.goTo"
              data-testid="inia-set-where"
              @click="review?.goToParagraph(row.item.paragraphId)"
            >
              <MapPin class="inia-set__where-icon" aria-hidden="true" />
              <span dir="auto">{{ row.where }}</span>
            </button>
            <div class="inia-set__body">
              <p v-if="row.moved" class="inia-set__moved" data-testid="inia-set-moved">
                <AlertTriangle class="inia-set__line-icon" aria-hidden="true" />
                <span>{{ t('shared.inia.changes.stale') }} {{ t(staleReasonKey(set)) }}</span>
              </p>
              <i18n-t
                v-if="row.figureKey"
                :keypath="`shared.inia.changes.${row.figureKey}`"
                tag="p"
                scope="global"
                class="inia-set__figures"
                data-testid="inia-set-figures"
              >
                <template #before><s class="inia-set__was"><bdi>{{ row.before }}</bdi></s></template>
                <template #after><strong class="inia-set__now"><bdi>{{ row.after }}</bdi></strong></template>
              </i18n-t>
              <p v-else class="inia-set__reworded" data-testid="inia-set-reworded">{{ t('shared.inia.changes.reworded') }}</p>
              <p class="sr-only">{{ t('shared.inia.changes.reason') }}</p>
              <p class="inia-set__reason" dir="auto" data-testid="inia-set-reason">{{ row.item.explanation }}</p>
              <ul v-if="row.sources.length" class="inia-set__sources">
                <li v-for="source in row.sources" :key="`${source.key}-${source.document}-${source.page}`" class="inia-set__source" data-testid="inia-set-source">
                  <UserRound v-if="source.fromYou" class="inia-set__line-icon" aria-hidden="true" />
                  <FileText v-else class="inia-set__line-icon" aria-hidden="true" />
                  <i18n-t :keypath="`shared.inia.changes.${source.key}`" tag="span" scope="global">
                    <template #figures><bdi class="inia-set__source-figures">{{ source.figures }}</bdi></template>
                    <template #page>{{ source.page }}</template>
                    <template #document><bdi class="inia-set__document">{{ source.document }}</bdi></template>
                  </i18n-t>
                </li>
              </ul>
            </div>
          </li>
        </ul>
        <p v-if="changesAFigure(items)" class="inia-set__footnote" data-testid="inia-set-data-download">
          <Info class="inia-set__line-icon" aria-hidden="true" />
          <span>{{ t('shared.inia.changes.dataDownload') }}</span>
        </p>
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

.inia-set--pinned.inia-set--details {
  max-height: 60vh;
}

.inia-set--pinned .inia-set__decide {
  position: sticky;
  bottom: -10px;
  margin: 0 -12px -10px;
  padding: 2px 12px 10px;
  background: var(--bg-2);
}

.inia-set--pinned .inia-set__details ~ .inia-set__decide {
  padding-top: 10px;
  border-top: 1px solid var(--stroke);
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

.inia-set__tools {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.inia-set__views {
  display: inline-flex;
  align-items: center;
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
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
}

.inia-set__place {
  display: grid;
  gap: 6px;
  min-width: 0;
  padding: 14px 14px 16px;
  overflow-wrap: anywhere;
}

.inia-set__place + .inia-set__place {
  border-top: 1px solid var(--stroke);
}

.inia-set__where {
  display: inline-flex;
  align-items: baseline;
  gap: 7px;
  justify-self: start;
  max-width: 100%;
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-weight: 600;
  line-height: 1.4;
  text-align: start;
}

.inia-set__where--gone {
  color: var(--text-secondary);
  font-weight: 500;
}

.inia-set__where span {
  min-width: 0;
}

button.inia-set__where:hover span {
  text-decoration: underline;
  text-underline-offset: 3px;
}

.inia-set__where-icon {
  flex: none;
  align-self: center;
  width: 13px;
  height: 13px;
  color: var(--accent-info);
}

.inia-set__body {
  display: grid;
  gap: 8px;
  min-width: 0;
  padding-inline-start: 20px;
}

.inia-set__moved,
.inia-set__source,
.inia-set__footnote {
  display: flex;
  align-items: baseline;
  gap: 7px;
  min-width: 0;
}

.inia-set__moved {
  color: var(--accent-warning);
  font-weight: 500;
}

.inia-set__line-icon {
  flex: none;
  align-self: flex-start;
  width: 13px;
  height: 13px;
  margin-top: 0.22em;
}

.inia-set__figures {
  font-variant-numeric: tabular-nums;
}

.inia-set__was {
  color: var(--text-secondary);
  text-decoration-color: var(--text-secondary);
}

.inia-set__now {
  color: var(--text-primary);
  font-weight: 600;
}

.inia-set__reworded {
  color: var(--text-secondary);
}

.inia-set__reason {
  padding-inline-start: 10px;
  border-inline-start: 2px solid var(--stroke);
  color: var(--text-primary);
  line-height: 1.55;
}

.inia-set__sources {
  display: grid;
  gap: 4px;
  color: var(--text-secondary);
  font-size: 12px;
  line-height: 1.45;
}

.inia-set__source-figures {
  font-variant-numeric: tabular-nums;
}

.inia-set__document {
  color: var(--text-primary);
  font-weight: 500;
}

.inia-set__footnote {
  padding: 10px 14px 12px;
  border-top: 1px solid var(--stroke);
  color: var(--text-secondary);
  font-size: 12px;
  line-height: 1.45;
}

.inia-set__muted {
  color: var(--text-secondary);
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
