<script setup lang="ts">
import { computed, inject, nextTick, ref, useId, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import { AlertTriangle, Check, FileText, UserRound } from '@lucide/vue'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import IniaChangeRow from '@/components/molecules/IniaChangeRow/IniaChangeRow.vue'
import IniaWorkbookRow from '@/components/molecules/IniaWorkbookRow/IniaWorkbookRow.vue'
import { Button } from '@/components/ui/button'
import api from '@/api'
import type { SetDecision } from '@/api/reportConversation'
import type { ReportProposalSet } from '@/api/reportConversation/schema'
import { extractApiErrorMessage, isRefusedWithCode } from '@/api/base/errors'
import { readableFileName } from '@/lib/fileName'
import { shortQuote, whereOfTurn } from '@/lib/iniaWorkspace'
import { additionOf, changesAFigure, figureChangeOf, sourceReferencesOf, type SourceReference } from '@/lib/proposalChanges'
import { hasMoved, INIA_REVIEW_KEY, isReviewable, paragraphItems, staleReasonKey } from '@/lib/proposalSets'
import { blockedWorkbooksOf, headlineWarnings, workbookChanges, workbookNamesOf } from '@/lib/workbookChanges'

const {
  set,
  turnId = null,
  pinned = false,
  busyId = null,
  onDecided,
  onFailed,
  onLeft,
} = defineProps<{
  set: ReportProposalSet
  turnId?: string | null
  pinned?: boolean
  /** The line that says why Inia cannot take a message now, while it cannot. */
  busyId?: string | null
  onDecided?: (text: string) => void
  onFailed?: (text: string) => void
  /** The view of a change closed on its own, so the reader needs a place to go on from. */
  onLeft?: (text: string) => void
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

const FIRST_CHANGES = 5
const SHOWN_FIGURES = 2

const listId = useId()
const openId = review?.openChange ?? ref<string | null>(null)
const allShown = ref(false)
const problem = ref('')
const announcement = ref('')
const redone = ref(false)
const doneLine = useTemplateRef<HTMLElement>('doneLine')

const items = computed(() => paragraphItems(set))
const count = computed(() => items.value.length)
const workbooks = computed(() => workbookChanges(set))
const changeCount = computed(() => set.items.length)
const warnings = computed(() => headlineWarnings(set))
const open = computed(() => !!entry.value && isReviewable(entry.value))
const incomplete = computed(() => set.state === 'open' && !!entry.value?.incomplete)
const stale = computed(() => set.state === 'stale')
const listOf = (names: string[]) => new Intl.ListFormat(locale.value, { type: 'conjunction' }).format(names)
const blocked = computed(() => {
  if (!open.value || working.value) {
    return null
  }
  const { failed, unchecked } = blockedWorkbooksOf(set)
  const count = failed.length + unchecked.length
  if (count === 0) {
    return null
  }
  const reason = failed.length === 0 ? 'unchecked' : unchecked.length === 0 ? 'failed' : 'both'
  const inWarning = (names: string[]) => (workbooks.value.length === 1 ? t('shared.inia.changes.blocked.oneFile') : readableNames(names))
  return {
    reason,
    count,
    names: { names: listOf([...failed, ...unchecked]), failed: listOf(failed), unchecked: listOf(unchecked) },
    shown: { failed: inWarning(failed), unchecked: inWarning(unchecked), names: inWarning([...failed, ...unchecked]) },
    readable: readableNames([...failed, ...unchecked]),
  }
})
// The headline warnings above the card already say it when the platform sends one for the workbook.
const notRecalculated = computed(
  () => open.value && !working.value && warnings.value.length === 0 && workbooks.value.some(({ workbook }) => workbook.checked && workbook.passed && !workbook.recalculated),
)
const unread = computed(() => (open.value && !working.value ? (review?.unreadOf(set.id) ?? null) : null))
const shownNames = computed(() => workbookNamesOf(set))
const shownNameOf = (name: string) => shownNames.value.get(name) ?? readableFileName(name)
const readableNames = (names: string[]) => listOf(names.map(shownNameOf))
const workbookNames = computed(() => listOf(workbooks.value.map(change => change.workbook.name)))
const staleText = computed(() =>
  count.value === 0 && workbooks.value.length > 0
    ? t('shared.inia.changes.staleCardWorkbook', { count: workbooks.value.length }, workbooks.value.length)
    : t('shared.inia.changes.staleCard'),
)
const deciding = computed(() => open.value || stale.value || incomplete.value)
const request = computed(() => ({ request: shortQuote(entry.value?.request.message ?? '') }))
const label = (cardKey: string, draftKey: string) => (pinned ? t(`shared.inia.changes.${draftKey}`) : t(`shared.inia.changes.${cardKey}`, request.value))
const decideLabel = (choice: 'accept' | 'discard') => {
  const all = changeCount.value > 1
  const draftKey = choice === 'accept' ? 'acceptAllFor' : 'discardDraftFor'
  return label(choice === 'discard' && all ? 'discardAllFor' : `${choice}For`, all ? draftKey : `${choice}OneFor`)
}
const choiceText = (choice: 'accept' | 'discard') => t(`shared.inia.changes.${choice}${changeCount.value === 1 ? '' : 'All'}`)
const acceptable = computed(() => open.value && !working.value && !unread.value && !blocked.value)
const figureNotice = computed(() => ((open.value && !working.value) || set.state === 'accepted' || set.state === 'restored' ? set.figureNotice : null))

const restoredKey = computed(() => {
  if (workbooks.value.length === 0) {
    return 'restored'
  }
  return count.value === 0 ? 'restoredWorkbook' : 'restoredBoth'
})

const doneText = computed(() => {
  if (set.state === 'accepted') {
    return t('shared.inia.changes.accepted', { count: changeCount.value }, changeCount.value)
  }
  return set.state === 'restored' ? t(`shared.inia.changes.${restoredKey.value}`) : t('shared.inia.changes.discarded')
})

const sourceKeyOf = (reference: SourceReference) => {
  if (reference.fromYou) {
    return 'sourceFromYou'
  }
  return reference.page ? 'sourcePage' : 'sourceDocument'
}

// The closest heading names the paragraph. Its section comes with it where two changes would read the same.
const nameOfPlace = (item: (typeof items.value)[number], gone: boolean) => {
  if (gone) {
    return { name: t('shared.inia.changes.placeGone'), where: null }
  }
  const where = whereOfTurn(item)
  const near = item.subheading || item.section
  const repeated = items.value.filter(other => (other.subheading || other.section) === near).length > 1
  return { name: (repeated ? where : near) || t('shared.inia.changes.placeUntitled'), where }
}

const summaryOf = (before: string[], after: string[]) => {
  const most = Math.max(before.length, after.length)
  if (most === 0) {
    return t('shared.inia.changes.reworded')
  }
  if (most > SHOWN_FIGURES || (before.length && after.length)) {
    return t('shared.inia.changes.figuresMany', { count: most }, most)
  }
  const figures = new Intl.ListFormat(locale.value, { type: 'conjunction' }).format([...before, ...after])
  return t(`shared.inia.changes.${after.length ? 'figuresAdded' : 'figuresRemoved'}`, { figures })
}

const press = ({ item, gone }: { item: { id: string; paragraphId: string }; gone: boolean }) => {
  const opens = openId.value !== item.id
  openId.value = opens ? item.id : null
  if (opens && !gone) {
    review?.goToParagraph(item.paragraphId)
  }
}

const rows = computed(() => {
  const figureList = new Intl.ListFormat(locale.value, { type: 'conjunction' })
  return items.value.map(item => {
    const { before, after } = figureChangeOf(item)
    const most = Math.max(before.length, after.length)
    const addition = additionOf(item)
    const gone = review ? review.currentContentOf(item.paragraphId) === null : false
    return {
      item,
      gone,
      ...nameOfPlace(item, gone),
      figures: before.length && after.length && most <= SHOWN_FIGURES ? { was: figureList.format(before), now: figureList.format(after) } : null,
      summary: addition ? t(`shared.inia.changes.addition.${addition}`) : summaryOf(before, after),
      moved: stale.value && hasMoved(item, review?.currentContentOf(item.paragraphId) ?? null),
      sources: sourceReferencesOf(item).map(reference => ({
        ...reference,
        document: reference.document ? readableFileName(reference.document) : reference.document,
        key: sourceKeyOf(reference),
        figures: figureList.format(reference.figures),
      })),
    }
  })
})

const UNDO_REFUSED = 'ReportProposalSet.ChangedAfterAccept'

// The platform puts a workbook's file name where it puts a paragraph's heading, and names nothing when the run no longer has the workbook.
const undoFailure = (error: unknown) => {
  const message = failure(error)
  if (!isRefusedWithCode(error, UNDO_REFUSED)) {
    return message
  }
  const names = workbooks.value.map(change => change.workbook.name)
  const name = names.find(candidate => message.includes(`"${candidate}"`))
  if (name) {
    return t('shared.inia.changes.undoWorkbookMoved', { name: shownNameOf(name) })
  }
  return count.value === 0 ? t('shared.inia.changes.undoWorkbookGone', { name: shownNameOf(names[0] ?? '') }, names.length) : message
}

const failure = (error: unknown) =>
  extractApiErrorMessage(error, t(isAxiosError(error) && !error.response ? 'shared.inia.changes.unreached' : 'shared.inia.changes.failed'))

const changes = computed(() => [
  ...workbooks.value.map(change => ({ id: change.item.id, item: change.item, change, row: null })),
  ...(deciding.value ? rows.value.map(row => ({ id: row.item.id, item: row.item, change: null, row })) : []),
])
const canFold = computed(() => changes.value.length > FIRST_CHANGES + 1)
const listed = computed(() => (canFold.value && !allShown.value ? changes.value.slice(0, FIRST_CHANGES) : changes.value))

const confirmOpen = ref(false)
const acceptButton = useTemplateRef<{ $el: HTMLElement }>('acceptButton')
let confirmedAccept = false

const accept = () => {
  if (pending.value) {
    return
  }
  if (warnings.value.length > 0) {
    confirmedAccept = false
    confirmOpen.value = true
    return
  }
  void run('accept')
}

const say = (text: string) => {
  if (pinned && onFailed) {
    onFailed(text)
  } else {
    problem.value = text
  }
}

// The view of a workbook closes before its choice counts, and the draft can change in that time.
const chooseFromView = (choice: 'accept' | 'discard', version: string) => {
  if (version !== set.version || !(choice === 'accept' ? acceptable.value : deciding.value)) {
    say(t(`shared.inia.changes.updatedAt.${choice}`))
    return
  }
  if (choice === 'accept') {
    accept()
  } else {
    void run('discard')
  }
}

const onViewLeft = (name: string) => {
  const text = t('shared.inia.changes.viewLeft', { name: shownNameOf(name) })
  if (pinned && onLeft) {
    onLeft(text)
  } else {
    say(text)
  }
}

const onConfirmAccept = () => {
  confirmedAccept = true
  void run('accept', true)
}

const onConfirmOpenChange = async (value: boolean) => {
  confirmOpen.value = value
  if (!value && !confirmedAccept) {
    await nextTick()
    acceptButton.value?.$el?.focus()
  }
}

watch(
  () => [set.version, working.value],
  () => {
    if (confirmOpen.value) {
      void onConfirmOpenChange(false)
    }
  },
)

const run = async (decision: SetDecision, confirmed = false) => {
  if (pending.value) {
    return
  }
  problem.value = ''
  const decided = decision === 'accept' ? t('shared.inia.changes.accepted', { count: changeCount.value }, changeCount.value) : t('shared.inia.changes.discarded')
  onFailed?.('')
  try {
    await decide.mutateAsync({ decision, set, confirmed })
  } catch (error) {
    say(decision === 'restore' ? undoFailure(error) : failure(error))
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

const redoMessage = () => {
  const untitled = items.value.filter(item => !whereOfTurn(item)).length
  const headed = items.value.flatMap(item => whereOfTurn(item) ?? [])
  const places = [...new Set(headed), ...(untitled ? [t('shared.inia.changes.redoUntitled', { count: untitled }, untitled)] : [])].join('; ')
  const books = workbooks.value.length
  if (books === 0) {
    return t('shared.inia.changes.redoMessage', { places })
  }
  return t(`shared.inia.changes.${places ? 'redoMessageBoth' : 'redoMessageWorkbook'}`, { places, names: workbookNames.value }, books)
}

const retry = async () => {
  const conversationId = review?.conversationId()
  if (pending.value || busyId || !conversationId || !blocked.value) {
    return
  }
  const { reason, names, count: blockedCount } = blocked.value
  problem.value = ''
  onFailed?.('')
  try {
    await asking.mutateAsync({ conversationId, request: { message: t(`shared.inia.changes.retryMessage.${reason}`, names, blockedCount), place: null } })
  } catch (error) {
    if (onFailed) {
      onFailed(failure(error))
    } else {
      problem.value = failure(error)
    }
    return
  }
  onDecided?.('')
}

const readAgainPressed = ref(false)
const readAgain = async () => {
  if (unread.value === 'reading') {
    return
  }
  readAgainPressed.value = true
  await review?.readAgain()
  await nextTick()
  readAgainPressed.value = false
  if (!unread.value && document.activeElement === document.body) {
    acceptButton.value?.$el?.focus()
  }
}

const redo = async () => {
  const conversationId = review?.conversationId()
  if (pending.value || busyId || !conversationId) {
    return
  }
  problem.value = ''
  try {
    await asking.mutateAsync({
      conversationId,
      request: { message: redoMessage(), place: null },
    })
    redone.value = true
  } catch (error) {
    problem.value = failure(error)
  }
}
</script>

<template>
  <div v-if="shown" class="inia-set" :class="{ 'inia-set--pinned': pinned, 'inia-set--open': openId !== null || allShown }" :role="pinned ? 'region' : undefined" :aria-label="pinned ? t('shared.inia.changes.draftLabel') : undefined" data-testid="inia-set">
    <p class="sr-only" role="status" data-testid="inia-set-status">{{ announcement }}</p>
    <template v-if="deciding">
      <IniaWarning v-if="stale" data-testid="inia-set-stale">{{ staleText }}</IniaWarning>
      <IniaWarning v-else-if="incomplete" data-testid="inia-set-incomplete">{{ t('shared.inia.changes.incomplete') }}</IniaWarning>
      <IniaWarning v-if="blocked" data-testid="inia-set-blocked">{{ t(`shared.inia.changes.blocked.${blocked.reason}`, blocked.shown, changeCount) }}</IniaWarning>
      <IniaWarning v-else-if="notRecalculated" data-testid="inia-set-not-recalculated">{{ t('shared.inia.changes.notRecalculated') }}</IniaWarning>
      <IniaWarning v-if="figureNotice" data-testid="inia-set-figure-notice">{{ figureNotice }}</IniaWarning>
      <p v-if="unread === 'reading'" class="inia-set__muted" data-testid="inia-set-unread">{{ t('shared.inia.changes.unread.reading') }}</p>
      <IniaWarning v-else-if="unread" data-testid="inia-set-unread">{{ t(`shared.inia.changes.unread.${unread}`) }}</IniaWarning>
    </template>
    <ul v-if="listed.length" :id="listId" class="inia-set__list" :aria-label="t('shared.inia.changes.listLabel')">
      <li v-for="{ id, item, row, change } in listed" :key="id" class="inia-set__item" data-testid="inia-set-change">
        <template v-if="row">
          <IniaChangeRow :name="row.name" :full-name="row.where" :action="t('shared.inia.changes.readReason')" :open="openId === id" :controls="`${listId}-${id}`" data-testid="inia-set-where" @press="press(row)">
            <AlertTriangle v-if="row.moved" class="inia-set__line-icon inia-set__moved" aria-hidden="true" />
            <span v-if="row.moved" class="sr-only">{{ t('shared.inia.changes.stale') }}</span>
            <ValueChange v-if="row.figures" :was="row.figures.was" :now="row.figures.now" data-testid="inia-set-figures" />
            <span v-else class="inia-set__muted" data-testid="inia-set-reworded">{{ row.summary }}</span>
          </IniaChangeRow>
          <div v-if="openId === id" :id="`${listId}-${id}`" class="inia-set__reasons" data-testid="inia-set-reasons">
            <p v-if="row.moved" class="inia-set__moved" data-testid="inia-set-moved">{{ t('shared.inia.changes.stale') }} {{ t(staleReasonKey(set)) }}</p>
            <p class="inia-set__reason" dir="auto" data-testid="inia-set-reason"><span class="sr-only">{{ t('shared.inia.changes.reason') }}</span> {{ item.explanation }}</p>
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
            <p v-if="changesAFigure([row.item])" class="inia-set__footnote" data-testid="inia-set-data-download">{{ t('shared.inia.changes.dataDownload') }}</p>
          </div>
        </template>
        <IniaWorkbookRow
          v-else-if="change"
          :workbook="change.workbook"
          :state="set.state"
          :set-version="set.version"
          :shown-name="shownNameOf(change.workbook.name)"
          :reason="item.explanation"
          :named="workbooks.length > 1"
          :accept-label="acceptable ? choiceText('accept') : null"
          :discard-label="deciding ? choiceText('discard') : null"
          :busy="pending"
          @accept="version => chooseFromView('accept', version)"
          @discard="version => chooseFromView('discard', version)"
          @left="onViewLeft(change.workbook.name)"
        />
      </li>
    </ul>
    <button v-if="canFold" type="button" class="inia-set__link focus-ring" :aria-expanded="allShown" :aria-controls="listId" data-testid="inia-set-all" @click="allShown = !allShown">
      {{ allShown ? t('shared.inia.changes.showFewer') : t('shared.inia.changes.showAll', { count: changes.length }) }}
    </button>
    <p v-if="open && working" class="inia-set__muted" data-testid="inia-set-working">{{ t('shared.inia.changes.working') }}</p>
    <p class="inia-set__problem" role="alert" data-testid="inia-set-problem">{{ problem }}</p>
    <div v-if="deciding" class="inia-set__decide">
      <Button
        v-if="blocked"
        type="button"
        size="sm"
        :aria-label="t('shared.inia.changes.retryFor', { names: blocked.readable })"
        :aria-disabled="pending || !!busyId || undefined"
        :aria-describedby="busyId ?? undefined"
        data-testid="inia-set-retry"
        @click="retry"
      >
        {{ t('shared.inia.changes.retry') }}
      </Button>
      <Button
        v-else-if="acceptable"
        ref="acceptButton"
        type="button"
        size="sm"
        :aria-label="decideLabel('accept')"
        :aria-disabled="pending || undefined"
        :aria-haspopup="warnings.length > 0 ? 'dialog' : undefined"
        :aria-expanded="warnings.length > 0 ? confirmOpen : undefined"
        data-testid="inia-set-accept"
        @click="accept"
      >
        {{ choiceText('accept') }}
      </Button>
      <Button
        v-if="unread && (unread !== 'reading' || readAgainPressed)"
        type="button"
        size="sm"
        :variant="blocked ? 'outline' : 'default'"
        :aria-disabled="unread === 'reading' || undefined"
        data-testid="inia-set-read-again"
        @click="readAgain"
      >
        {{ t('shared.inia.changes.readAgain') }}
      </Button>
      <Button
        v-if="stale && !redone"
        type="button"
        size="sm"
        :aria-label="t('shared.inia.changes.redoFor', request)"
        :aria-disabled="pending || !!busyId || undefined"
        :aria-describedby="busyId ?? undefined"
        data-testid="inia-set-redo"
        @click="redo"
      >
        {{ t('shared.inia.changes.redo') }}
      </Button>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        :aria-label="decideLabel('discard')"
        :aria-disabled="pending || undefined"
        data-testid="inia-set-discard"
        @click="run('discard')"
      >
        {{ choiceText('discard') }}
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
    <ConfirmDialog
      v-if="warnings.length > 0"
      :model-value="confirmOpen"
      :title="t('shared.inia.workbook.warnings.confirmTitle')"
      :description="t('shared.inia.workbook.warnings.confirmDescription')"
      :cancel-label="t('shared.inia.workbook.warnings.cancel')"
      :confirm-label="t('shared.inia.workbook.warnings.confirm')"
      @update:model-value="onConfirmOpenChange"
      @confirm="onConfirmAccept"
    >
      <ul class="inia-set__confirm-warnings" data-testid="inia-set-confirm-warnings">
        <li v-for="line in warnings" :key="line">
          <IniaWarning :hidden-label="t('shared.inia.workbook.warnings.hidden')">{{ line }}</IniaWarning>
        </li>
      </ul>
    </ConfirmDialog>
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
  max-height: 46vh;
  overflow-y: auto;
  padding: 10px 12px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-2);
}

.inia-set--pinned.inia-set--open {
  max-height: 60vh;
}

.inia-set--pinned .inia-set__decide {
  position: sticky;
  bottom: -10px;
  margin: 0 -12px -10px;
  padding: 2px 12px 10px;
  background: var(--bg-2);
  box-shadow: 0 -8px 8px -2px var(--bg-2);
}

.inia-set__link {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  justify-self: start;
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.inia-set__list {
  min-width: 0;
  margin: 0;
  padding: 0;
  overflow: clip;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  list-style: none;
}

.inia-set__item {
  min-width: 0;
}

.inia-set__item + .inia-set__item {
  border-top: 1px solid var(--stroke);
}

.inia-set__reasons {
  display: grid;
  gap: 8px;
  min-width: 0;
  padding: 2px 12px 12px;
  overflow-wrap: anywhere;
}

.inia-set__source {
  display: flex;
  align-items: baseline;
  gap: 7px;
  min-width: 0;
}

.inia-set__moved {
  margin: 0;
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

.inia-set__reason {
  margin: 0;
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
  margin: 0;
  color: var(--text-secondary);
  font-size: 12px;
  line-height: 1.45;
}

.inia-set__muted {
  color: var(--text-secondary);
}

.inia-set__confirm-warnings {
  display: grid;
  gap: 6px;
  margin: 16px 0 0;
  padding: 0;
  list-style: none;
  font-size: 13px;
  line-height: 1.5;
}

.inia-set__problem {
  color: var(--accent-error);
  overflow-wrap: anywhere;
}

.inia-set__problem:empty {
  position: absolute;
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

</style>
