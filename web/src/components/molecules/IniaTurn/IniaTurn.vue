<script setup lang="ts">
import { computed, nextTick, ref, useId, useTemplateRef, watch } from 'vue'
import { useIntervalFn, usePreferredReducedMotion } from '@vueuse/core'
import { useI18n } from 'vue-i18n'
import { Check, ChevronDown, MapPin } from '@lucide/vue'
import AgentPresenceDot from '@/components/atoms/AgentPresenceDot/AgentPresenceDot.vue'
import IniaMark from '@/components/atoms/IniaMark/IniaMark.vue'
import IniaHeadlineWarnings from '@/components/molecules/IniaHeadlineWarnings/IniaHeadlineWarnings.vue'
import IniaProposalSet from '@/components/molecules/IniaProposalSet/IniaProposalSet.vue'
import { Button } from '@/components/ui/button'
import { isTurnInFlight, type ReportTurn, type ReportTurnStatus } from '@/api/reportConversation/schema'
import { useFactTooltip } from '@/composables/useFactTooltip'
import { collapseRepeats } from '@/lib/collapseRepeats'
import { answerCitations } from '@/lib/iniaAnswer'
import {
  describePlace,
  placeOfTurn,
  SENDING,
  shortQuote,
  whereOfTurn,
  workingLineOf,
  type IniaPlace,
} from '@/lib/iniaWorkspace'
import { vSafeHtml } from '@/lib/safeHtml'
import { formatDurationMs, formatTime, parseServerDate } from '@/lib/utils'

const TIMER_TICK_MS = 1_000
const REVEAL_STAGGER_LIMIT = 12

const {
  turn,
  placeLabel = null,
  canTryAgain = false,
  busyId = null,
} = defineProps<{
  turn: Partial<Omit<ReportTurn, 'status'>> & { message: string; status: ReportTurnStatus | 'sending' }
  placeLabel?: string | null
  canTryAgain?: boolean
  busyId?: string | null
}>()

const emit = defineEmits<{ tryAgain: []; openPlace: [place: IniaPlace, opener: HTMLElement] }>()

const { t } = useI18n()
const stepsId = useId()
const answer = useTemplateRef<HTMLElement>('answer')
useFactTooltip(answer)

const inFlight = computed(() => turn.status === SENDING || isTurnInFlight(turn.status))
const ended = computed(() => !inFlight.value && turn.status !== 'completed')

const place = computed(() => (turn.place ? placeOfTurn(turn.place) : null))
const placeText = computed(() => placeLabel ?? (turn.place ? describePlace(t, placeOfTurn(turn.place), whereOfTurn(turn.place)) : null))

const steps = computed(() => turn.steps ?? [])
const shownSteps = computed(() =>
  collapseRepeats(inFlight.value && steps.value.length === 0 ? [workingLineOf(t, turn.status, null)] : steps.value, (first, next) => first === next),
)
const stepsOpen = ref(false)
const showsSteps = computed(() => inFlight.value || stepsOpen.value)
const isCurrent = (line: number) => inFlight.value && line === shownSteps.value.length - 1

const now = ref(Date.now())
const ticker = useIntervalFn(() => {
  now.value = Date.now()
}, TIMER_TICK_MS, { immediate: false })
watch(
  inFlight,
  working => {
    now.value = Date.now()
    if (working) {
      ticker.resume()
    } else {
      ticker.pause()
    }
  },
  { immediate: true },
)
const reducedMotion = usePreferredReducedMotion()

const startedAt = computed(() => (turn.createdAt ? parseServerDate(turn.createdAt).getTime() : null))
const elapsed = computed(() => formatDurationMs(Math.max(0, now.value - (startedAt.value ?? now.value))))
const worked = computed(() =>
  turn.completedAt && startedAt.value !== null ? formatDurationMs(parseServerDate(turn.completedAt).getTime() - startedAt.value) : null,
)
const stepsSummary = computed(() =>
  worked.value
    ? t('shared.inia.thread.stepsSummary', { count: steps.value.length, duration: worked.value }, steps.value.length)
    : t('shared.inia.thread.stepsCount', { count: steps.value.length }, steps.value.length),
)

const sentTime = computed(() => (turn.createdAt ? formatTime(turn.createdAt) : null))
const answeredTime = computed(() => (turn.completedAt ? formatTime(turn.completedAt) : null))

const scope = computed(() => `inia-${turn.id ?? 'pending'}`)
const answerSource = computed(() =>
  turn.answer ? { text: turn.answer, citations: turn.citations ?? [], scope: scope.value, message: turn.number ?? 0, t } : null,
)
const citationsJson = computed(() => JSON.stringify(answerCitations(scope.value, turn.citations ?? [])))

const revealing = ref(false)
watch(
  () => turn.status,
  async (status, previous) => {
    if (status !== 'completed' || !previous || !isTurnInFlight(previous)) {
      return
    }
    stepsOpen.value = false
    if (reducedMotion.value === 'reduce') {
      return
    }
    revealing.value = true
    await nextTick()
    Array.from(answer.value?.children ?? []).forEach((block, index) => {
      ;(block as HTMLElement).style.setProperty('--reveal-index', String(Math.min(index, REVEAL_STAGGER_LIMIT)))
    })
  },
)

const openPlace = (event: MouseEvent) => {
  if (place.value) {
    emit('openPlace', place.value, event.currentTarget as HTMLElement)
  }
}
</script>

<template>
  <li class="inia-turn" data-testid="inia-turn">
    <div class="inia-turn__you">
      <p class="inia-turn__meta">
        <span class="inia-turn__who" data-testid="inia-turn-sender">{{ t('shared.inia.thread.you') }}</span>
        <time v-if="sentTime && turn.createdAt" :datetime="turn.createdAt">{{ sentTime }}</time>
      </p>
      <template v-if="placeText">
        <button v-if="place" type="button" class="inia-turn__place focus-ring" data-testid="inia-turn-place" @click="openPlace">
          <MapPin class="inia-turn__place-icon" aria-hidden="true" />
          <span>{{ placeText }}</span>
        </button>
        <p v-else class="inia-turn__place" data-testid="inia-turn-place">
          <MapPin class="inia-turn__place-icon" aria-hidden="true" />
          <span>{{ placeText }}</span>
        </p>
      </template>
      <p class="inia-turn__message">{{ turn.message }}</p>
    </div>
    <div class="inia-turn__inia" data-testid="inia-turn-reply">
      <div class="inia-turn__head">
        <IniaMark size="sm" :busy="inFlight" />
        <p class="inia-turn__meta">
          <span class="inia-turn__who">{{ t('shared.inia.panel.title') }}</span>
          <time v-if="!inFlight && answeredTime && turn.completedAt" :datetime="turn.completedAt">{{ answeredTime }}</time>
        </p>
        <div class="inia-turn__head-end">
          <span v-if="inFlight" class="inia-turn__timer" data-testid="inia-turn-timer">{{ t('shared.inia.thread.workingFor', { duration: elapsed }) }}</span>
          <button
            v-else-if="steps.length"
            type="button"
            class="inia-turn__steps-toggle focus-ring"
            :aria-expanded="stepsOpen"
            :aria-controls="stepsId"
            data-testid="inia-turn-steps-toggle"
            @click="stepsOpen = !stepsOpen"
          >
            {{ stepsSummary }}
            <ChevronDown class="inia-turn__steps-chevron" :class="{ 'inia-turn__steps-chevron--open': stepsOpen }" aria-hidden="true" />
          </button>
        </div>
      </div>
      <ol
        v-if="showsSteps && shownSteps.length"
        :id="stepsId"
        class="inia-steps"
        :class="{ 'inia-steps--done': !inFlight }"
        :aria-label="t('shared.inia.thread.stepsLabel')"
        data-testid="inia-turn-steps"
      >
        <li v-for="({ item: step, index, repeat }, line) in shownSteps" :key="index" class="inia-steps__step">
          <AgentPresenceDot v-if="isCurrent(line)" class="inia-steps__now" :fresh="1" />
          <Check v-else class="inia-steps__done" aria-hidden="true" />
          <span class="inia-steps__label">
            <span v-if="isCurrent(line)" class="inia-steps__shimmer" data-testid="inia-turn-line">{{ step }}</span>
            <template v-else>{{ step }}</template>
            <template v-if="repeat > 1">
              <span class="inia-steps__repeat" aria-hidden="true" data-testid="inia-turn-step-repeat">×{{ repeat }}</span>
              <span class="sr-only">{{ ` ${t('shared.inia.thread.stepRepeat', { count: repeat }, repeat)}` }}</span>
            </template>
          </span>
        </li>
      </ol>
      <IniaHeadlineWarnings v-if="turn.proposalSet && turn.id" :set="turn.proposalSet" :turn-id="turn.id" />
      <div
        v-if="turn.status === 'completed'"
        ref="answer"
        v-safe-html.answer="answerSource"
        class="inia-turn__answer"
        :class="{ 'inia-turn__answer--reveal': revealing }"
        :data-citations="citationsJson"
        data-testid="inia-turn-answer"
      ></div>
      <IniaProposalSet v-if="turn.proposalSet && turn.id" :set="turn.proposalSet" :turn-id="turn.id" :busy-id="busyId" />
      <template v-if="ended">
        <p class="inia-turn__reason" data-testid="inia-turn-reason">{{ turn.reason }}</p>
        <div v-if="canTryAgain">
          <Button
            type="button"
            variant="outline"
            size="sm"
            :aria-disabled="busyId ? 'true' : undefined"
            :aria-describedby="busyId ?? undefined"
            :aria-label="t('shared.inia.thread.tryAgainFor', { message: shortQuote(turn.message) })"
            data-testid="inia-turn-try-again"
            @click="busyId || emit('tryAgain')"
          >
            {{ t('shared.inia.thread.tryAgain') }}
          </Button>
        </div>
      </template>
    </div>
  </li>
</template>

<style scoped>
.inia-turn {
  display: grid;
  gap: 14px;
  min-width: 0;
}

.inia-turn__you {
  display: grid;
  gap: 6px;
  justify-items: end;
  min-width: 0;
}

.inia-turn__meta {
  display: flex;
  align-items: baseline;
  gap: 6px;
  min-width: 0;
  color: var(--text-secondary);
  font-size: 12px;
  line-height: 1.3;
}

.inia-turn__who {
  color: var(--text-primary);
  font-weight: 600;
}

.inia-turn__meta time {
  font-variant-numeric: tabular-nums;
}

.inia-turn__place {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  max-width: 100%;
  color: var(--text-secondary);
  font-size: 12px;
  font-weight: 600;
  text-align: left;
}

.inia-turn__place span {
  min-width: 0;
  overflow-wrap: anywhere;
}

button.inia-turn__place:hover span {
  color: var(--text-primary);
  text-decoration: underline;
  text-underline-offset: 3px;
}

.inia-turn__place-icon {
  flex: none;
  width: 12px;
  height: 12px;
  color: var(--accent-info);
}

.inia-turn__message {
  max-width: 88%;
  padding: 9px 13px;
  border-radius: 14px 14px 4px 14px;
  background: var(--bg-2);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.inia-turn__inia {
  display: grid;
  gap: 10px;
  min-width: 0;
}

.inia-turn__head {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 28px;
}

.inia-turn__head-end {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-left: auto;
}

.inia-turn__timer {
  color: var(--text-secondary);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
}

.inia-turn__steps-toggle {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  min-height: 24px;
  padding: 3px 6px 3px 8px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
}

.inia-turn__steps-toggle:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.inia-turn__steps-chevron {
  width: 13px;
  height: 13px;
  transition: transform 0.15s ease;
}

.inia-turn__steps-chevron--open {
  transform: rotate(180deg);
}


.inia-steps {
  display: grid;
  gap: 5px;
  margin-left: 9px;
  padding: 2px 0 2px 17px;
  border-left: 1px solid var(--stroke);
  font-size: 13px;
  line-height: 1.4;
}

.inia-steps__step {
  display: grid;
  grid-template-columns: 12px minmax(0, 1fr);
  gap: 8px;
  align-items: baseline;
  color: var(--text-secondary);
}

.inia-steps__label {
  min-width: 0;
  overflow-wrap: anywhere;
}

.inia-steps__repeat {
  margin-left: 6px;
  color: var(--text-muted);
  font-variant-numeric: tabular-nums;
  font-size: 0.85em;
}

.inia-steps__done {
  width: 12px;
  height: 12px;
  align-self: center;
  color: var(--accent-success);
}

.inia-steps--done .inia-steps__done {
  color: var(--text-secondary);
}

.inia-steps__now {
  align-self: center;
  justify-self: center;
  color: var(--accent-info);
}

.inia-steps__shimmer {
  background: linear-gradient(90deg, var(--text-secondary) 0%, var(--text-secondary) 40%, var(--text-primary) 50%, var(--text-secondary) 60%, var(--text-secondary) 100%);
  background-size: 250% 100%;
  -webkit-background-clip: text;
  background-clip: text;
  -webkit-text-fill-color: transparent;
  animation: inia-shimmer 2.2s linear infinite;
}

@keyframes inia-shimmer {
  from {
    background-position: 100% 0;
  }

  to {
    background-position: -150% 0;
  }
}

.inia-turn__answer {
  min-width: 0;
  font-size: 14px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}

.inia-turn__answer :deep(p),
.inia-turn__answer :deep(ul),
.inia-turn__answer :deep(ol),
.inia-turn__answer :deep(pre),
.inia-turn__answer :deep(blockquote),
.inia-turn__answer :deep(.inia-answer-table) {
  margin: 0 0 0.8em;
}

.inia-turn__answer :deep(h1),
.inia-turn__answer :deep(h2),
.inia-turn__answer :deep(h3),
.inia-turn__answer :deep(h4),
.inia-turn__answer :deep(h5),
.inia-turn__answer :deep(h6) {
  margin: 1.1em 0 0.4em;
  font-size: 14px;
  font-weight: 650;
  line-height: 1.4;
}

.inia-turn__answer :deep(h1),
.inia-turn__answer :deep(h2) {
  font-size: 15px;
}

.inia-turn__answer > :deep(:first-child) {
  margin-top: 0;
}

.inia-turn__answer > :deep(:last-child) {
  margin-bottom: 0;
}

.inia-turn__answer :deep(strong) {
  font-weight: 600;
}

.inia-turn__answer :deep(ul),
.inia-turn__answer :deep(ol) {
  display: grid;
  gap: 0.35em;
  padding-left: 1.3em;
}

.inia-turn__answer :deep(ul) {
  list-style: disc;
}

.inia-turn__answer :deep(ol) {
  list-style: decimal;
}

.inia-turn__answer :deep(li::marker) {
  color: var(--text-secondary);
}

.inia-turn__answer :deep(li > ul),
.inia-turn__answer :deep(li > ol) {
  margin: 0.35em 0 0;
}

.inia-turn__answer :deep(code) {
  font-family: inherit;
  font-weight: 500;
}

.inia-turn__answer :deep(pre) {
  padding: 0.75em;
  border-radius: var(--radius-button);
  background: var(--bg-2);
  font-size: 12.5px;
  overflow-x: auto;
}

.inia-turn__answer :deep(pre code) {
  font-family: monospace;
  font-weight: 400;
}

.inia-turn__answer :deep(blockquote) {
  padding-left: 0.9em;
  border-left: 2px solid var(--stroke);
  color: var(--text-secondary);
}

.inia-turn__answer :deep(hr) {
  margin: 1em 0;
  border: 0;
  border-top: 1px solid var(--stroke);
}

.inia-turn__answer :deep(.inia-answer-table) {
  max-width: 100%;
  overflow-x: auto;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
}

.inia-turn__answer :deep(.inia-answer-table:focus-visible) {
  outline: 2px solid var(--ring);
  outline-offset: 2px;
}

.inia-turn__answer :deep(table) {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
  line-height: 1.45;
  font-variant-numeric: tabular-nums;
}

.inia-turn__answer :deep(th),
.inia-turn__answer :deep(td) {
  padding: 6px 10px;
  border-bottom: 1px solid var(--stroke);
  text-align: left;
  vertical-align: top;
  overflow-wrap: normal;
}

.inia-turn__answer :deep([align='right']) {
  text-align: right;
}

.inia-turn__answer :deep([align='center']) {
  text-align: center;
}

.inia-turn__answer :deep(th) {
  background: var(--bg-2);
  font-weight: 600;
  white-space: nowrap;
}

.inia-turn__answer :deep(tr:last-child td) {
  border-bottom: 0;
}

.inia-turn__answer :deep(th + th),
.inia-turn__answer :deep(td + td) {
  border-left: 1px solid var(--stroke);
}

.inia-turn__answer--reveal > :deep(*) {
  animation: inia-reveal 0.42s cubic-bezier(0.2, 0.7, 0.2, 1) both;
  animation-delay: calc(var(--reveal-index, 0) * 55ms);
}

@keyframes inia-reveal {
  from {
    opacity: 0;
    transform: translateY(6px);
  }

  to {
    opacity: 1;
    transform: none;
  }
}

.inia-turn__reason {
  overflow-wrap: anywhere;
}

@media (prefers-reduced-motion: reduce) {
  .inia-steps__shimmer {
    animation: none;
    background: none;
    -webkit-text-fill-color: currentColor;
  }

  .inia-turn__answer--reveal > :deep(*) {
    animation: none;
  }

  .inia-turn__steps-chevron {
    transition: none;
  }
}
</style>
