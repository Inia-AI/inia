<script setup lang="ts">
import { computed, nextTick, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowUp, MapPin, X } from '@lucide/vue'
import IniaMark from '@/components/atoms/IniaMark/IniaMark.vue'
import IniaTurn from '@/components/molecules/IniaTurn/IniaTurn.vue'
import { Button } from '@/components/ui/button'
import { isTurnInFlight, type ReportTurn } from '@/api/reportConversation/schema'
import { useReportConversation } from '@/composables/useReportConversation'
import {
  describePlace,
  placeOfTurn,
  placeRequest,
  SENDING,
  whereOfTurn,
  workingLineOf,
  type IniaDraft,
  type IniaPlace,
} from '@/lib/iniaWorkspace'

const {
  executionId,
  draft,
  placeLabel = null,
  reportTitle = null,
} = defineProps<{ executionId: string; draft: IniaDraft; placeLabel?: string | null; reportTitle?: string | null }>()
const { text, problem, place } = draft
const emit = defineEmits<{ close: []; goToParagraph: [paragraphId: string] }>()

const { t } = useI18n()

const headingId = useId()
const boxId = useId()
const busyId = useId()
const hintId = useId()
const examplesId = useId()
const box = ref<HTMLTextAreaElement | null>(null)
const thread = ref<HTMLElement | null>(null)
const pending = ref<{ message: string; placeLabel: string | null; shownAfter: number } | null>(null)
const endedStatus = ref('')
const endedAlert = ref('')

const {
  turns,
  busy,
  loadFailed,
  loadProblem,
  canReload,
  isStopping,
  reload: reloadConversation,
  isMine,
  canStop,
  ownNewestFailedId,
  send: sendRequest,
  stop: stopTurn,
  openDocumentPage,
} = useReportConversation(() => executionId, problem)

const boxLabel = computed(() => (placeLabel ? t('shared.inia.panel.boxHere') : t('shared.inia.panel.box')))
const shownPending = computed(() => (pending.value && turns.value.length <= pending.value.shownAfter ? pending.value : null))
const hasThread = computed(() => turns.value.length > 0 || shownPending.value !== null)
const lastTurn = computed(() => turns.value.at(-1))
const inFlightTurn = computed(() => turns.value.find(turn => isTurnInFlight(turn.status)) ?? null)

const liveStatus = computed(() => {
  if (shownPending.value) {
    return workingLineOf(t, SENDING, null)
  }
  return inFlightTurn.value ? workingLineOf(t, inFlightTurn.value.status, inFlightTurn.value.step) : endedStatus.value
})

const focusBox = () => box.value?.focus({ preventScroll: true })

const FOLLOW_DISTANCE_PX = 48
const REPLY_MARGIN_PX = 12

let following = true
let placed = false
const onThreadScroll = () => {
  const body = thread.value
  if (body) {
    following = body.scrollHeight - body.scrollTop - body.clientHeight <= FOLLOW_DISTANCE_PX
  }
}

const scrollToBottom = async () => {
  await nextTick()
  if (thread.value) {
    thread.value.scrollTop = thread.value.scrollHeight
  }
}

const scrollToLatestReply = async () => {
  await nextTick()
  const body = thread.value
  const reply = body ? Array.from(body.querySelectorAll<HTMLElement>('[data-testid="inia-turn-reply"]')).at(-1) : undefined
  if (body && reply) {
    const top = reply.getBoundingClientRect().top - body.getBoundingClientRect().top + body.scrollTop - REPLY_MARGIN_PX
    body.scrollTop = Math.max(0, top)
  }
}

watch(
  () => [turns.value.length, lastTurn.value?.id, lastTurn.value?.steps.length, lastTurn.value?.status, !!shownPending.value] as const,
  ([length, id, , status, sending], previous) => {
    const [, previousId, , previousStatus] = previous ?? []
    if (sending) {
      following = true
      void scrollToBottom()
      return
    }
    if (length === 0 || !status) {
      return
    }
    const ended = !isTurnInFlight(status)
    if (!placed) {
      placed = true
      void (ended ? scrollToLatestReply() : scrollToBottom())
      return
    }
    if (!following) {
      return
    }
    const answerArrived = ended && id === previousId && !!previousStatus && isTurnInFlight(previousStatus)
    void (answerArrived ? scrollToLatestReply() : scrollToBottom())
  },
  { immediate: true },
)

const examples = computed(() => [t('shared.inia.panel.example1'), t('shared.inia.panel.example2'), t('shared.inia.panel.example3')])

const useExample = async (example: string) => {
  text.value = example
  await nextTick()
  focusBox()
}

const announceEnd = (turn: ReportTurn) => {
  if (turn.status === 'completed') {
    endedStatus.value = t('shared.inia.thread.answered')
  } else if (!isTurnInFlight(turn.status)) {
    endedAlert.value = turn.reason ?? ''
  }
}

watch(
  () => [lastTurn.value?.id, lastTurn.value?.status] as const,
  ([id, status], [previousId, previousStatus]) => {
    if (lastTurn.value && id === previousId && previousStatus && isTurnInFlight(previousStatus) && status && !isTurnInFlight(status)) {
      announceEnd(lastTurn.value)
    }
  },
)

const onClearPlace = async () => {
  place.value = null
  await nextTick()
  focusBox()
}

interface Delivery {
  message: string
  place: IniaPlace | null
  label: string | null
  refill: boolean
}

const deliver = async ({ message, place: sentPlace, label, refill }: Delivery) => {
  if (busy.value) {
    return
  }
  endedStatus.value = ''
  endedAlert.value = ''
  pending.value = { message, placeLabel: label, shownAfter: turns.value.length }
  const sent = await sendRequest({ message, place: placeRequest(sentPlace) })
  pending.value = null
  if (sent) {
    announceEnd(sent)
  } else if (refill) {
    const newerDraft = text.value.trim()
    text.value = newerDraft ? `${message}\n\n${text.value}` : message
    if (!place.value) {
      place.value = sentPlace
    }
  }
  await nextTick()
  focusBox()
}

const send = () => {
  const message = text.value.trim()
  if (!message || busy.value) {
    return
  }
  const sentPlace = place.value
  text.value = ''
  place.value = null
  void deliver({ message, place: sentPlace, label: placeLabel, refill: true })
}

const onBoxKeydown = (event: KeyboardEvent) => {
  if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
    event.preventDefault()
    send()
  }
}

const tryAgain = (turn: ReportTurn) => {
  const turnPlace = turn.place ? placeOfTurn(turn.place) : null
  const label = turn.place && turnPlace ? describePlace(t, turnPlace, whereOfTurn(turn.place)) : null
  void deliver({ message: turn.message, place: turnPlace, label, refill: false })
}

const stop = async (turn: ReportTurn) => {
  await stopTurn(turn)
  focusBox()
}

const reload = async () => {
  await reloadConversation()
  await nextTick()
  if (!loadFailed.value || !canReload.value) {
    focusBox()
  }
}

const openPlace = (turnPlace: IniaPlace, opener: HTMLElement) => {
  if (turnPlace.paragraphId && !turnPlace.page) {
    emit('goToParagraph', turnPlace.paragraphId)
    return
  }
  void openDocumentPage(turnPlace, opener)
}

defineExpose({ focusBox })
</script>

<template>
  <section class="inia-panel" :aria-labelledby="headingId" data-testid="inia-panel">
    <div class="inia-panel__head">
      <IniaMark />
      <div class="inia-panel__heading">
        <h2 :id="headingId" class="inia-panel__title">{{ t('shared.inia.panel.title') }}</h2>
        <p v-if="reportTitle" class="inia-panel__report" :title="reportTitle" data-testid="inia-report-title">{{ reportTitle }}</p>
      </div>
      <button type="button" class="inia-panel__close focus-ring" :aria-label="t('shared.inia.panel.close')" data-testid="inia-close" @click="emit('close')">
        <X class="inia-panel__close-icon" aria-hidden="true" />
      </button>
    </div>
    <div ref="thread" class="inia-panel__body" @scroll.passive="onThreadScroll">
      <p role="status" class="sr-only" data-testid="inia-live">{{ liveStatus }}</p>
      <p role="alert" class="sr-only" data-testid="inia-ended">{{ endedAlert }}</p>
      <div v-if="loadFailed" class="inia-panel__load-failed">
        <p role="alert" data-testid="inia-load-failed">{{ loadProblem }}</p>
        <Button v-if="canReload" type="button" variant="outline" size="sm" data-testid="inia-reload" @click="reload">
          {{ t('shared.inia.thread.tryAgain') }}
        </Button>
      </div>
      <ol v-else-if="hasThread" class="inia-panel__thread" data-testid="inia-thread">
        <IniaTurn
          v-for="turn in turns"
          :key="turn.id"
          :turn="turn"
          :sender="isMine(turn) ? null : turn.senderName"
          :can-stop="canStop(turn)"
          :stopping="isStopping"
          :can-try-again="turn.id === ownNewestFailedId"
          :busy-id="busy ? busyId : null"
          @stop="stop(turn)"
          @try-again="tryAgain(turn)"
          @open-place="openPlace"
        />
        <IniaTurn v-if="shownPending" :turn="{ message: shownPending.message, status: SENDING }" :place-label="shownPending.placeLabel" />
      </ol>
      <div v-else class="inia-panel__empty" data-testid="inia-empty">
        <IniaMark />
        <h3 class="inia-panel__empty-title">{{ t('shared.inia.panel.emptyTitle') }}</h3>
        <p class="inia-panel__empty-text">{{ t('shared.inia.panel.empty') }}</p>
        <p :id="examplesId" class="inia-panel__examples-label">{{ t('shared.inia.panel.examplesLabel') }}</p>
        <ul class="inia-panel__examples" :aria-labelledby="examplesId">
          <li v-for="example in examples" :key="example">
            <button type="button" class="inia-panel__example focus-ring" data-testid="inia-example" @click="useExample(example)">
              {{ example }}
            </button>
          </li>
        </ul>
      </div>
    </div>
    <div class="inia-panel__foot">
      <p role="alert" class="inia-panel__problem" :class="problem ? 'banner banner-error' : 'sr-only'" data-testid="inia-problem">{{ problem }}</p>
      <span v-if="placeLabel" class="inia-panel__place" data-testid="inia-place">
        <MapPin class="inia-panel__place-icon" aria-hidden="true" />
        <span class="inia-panel__place-label">{{ placeLabel }}</span>
        <button type="button" class="inia-panel__place-remove focus-ring" :aria-label="t('shared.inia.place.remove')" @click="onClearPlace">
          <X class="inia-panel__place-icon" aria-hidden="true" />
        </button>
      </span>
      <form class="inia-panel__composer" @submit.prevent="send">
        <label :for="boxId" class="sr-only">{{ boxLabel }}</label>
        <textarea
          :id="boxId"
          ref="box"
          v-model="text"
          class="inia-panel__box"
          rows="2"
          :placeholder="boxLabel"
          :aria-describedby="hintId"
          data-testid="inia-box"
          @keydown="onBoxKeydown"
        />
        <div class="inia-panel__composer-row">
          <p :id="hintId" class="inia-panel__hint">{{ t('shared.inia.panel.hint') }}</p>
          <button
            type="submit"
            class="inia-panel__send focus-ring"
            :aria-label="t('shared.inia.thread.send')"
            aria-keyshortcuts="Enter"
            :disabled="busy"
            :aria-describedby="busy ? busyId : undefined"
            data-testid="inia-send"
          >
            <ArrowUp class="inia-panel__send-icon" aria-hidden="true" />
          </button>
        </div>
      </form>
      <p v-if="busy" :id="busyId" class="inia-panel__busy" data-testid="inia-busy">{{ t('shared.inia.thread.busy') }}</p>
    </div>
  </section>
</template>

<style scoped>
.inia-panel {
  display: flex;
  flex-direction: column;
  height: 100%;
  min-height: 0;
  background: var(--bg-1);
  color: var(--text-primary);
  font-size: 14px;
  line-height: 1.5;
}

.inia-panel__head {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 12px 12px 12px 16px;
  border-bottom: 1px solid var(--stroke);
}

.inia-panel__heading {
  display: grid;
  flex: 1;
  min-width: 0;
}

.inia-panel__title {
  font-size: 15px;
  font-weight: 600;
  line-height: 1.25;
}

.inia-panel__report {
  overflow: hidden;
  color: var(--text-secondary);
  font-size: 12px;
  line-height: 1.35;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.inia-panel__close {
  display: grid;
  place-items: center;
  width: 32px;
  height: 32px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.inia-panel__close:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.inia-panel__close-icon {
  width: 16px;
  height: 16px;
}

.inia-panel__body {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  overscroll-behavior: contain;
  padding: 20px 20px 28px;
}

.inia-panel__empty {
  display: grid;
  justify-items: start;
  gap: 10px;
  max-width: 34rem;
  padding-top: 12px;
}

.inia-panel__empty-title {
  margin-top: 4px;
  font-size: 16px;
  font-weight: 600;
  line-height: 1.3;
  text-wrap: balance;
}

.inia-panel__empty-text {
  color: var(--text-secondary);
  line-height: 1.55;
}

.inia-panel__examples-label {
  margin-top: 8px;
  color: var(--text-secondary);
  font-size: 11px;
  font-weight: 600;
  letter-spacing: 0.06em;
  text-transform: uppercase;
}

.inia-panel__examples {
  display: grid;
  gap: 8px;
  width: 100%;
}

.inia-panel__example {
  width: 100%;
  padding: 10px 12px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  color: var(--text-primary);
  font-size: 13.5px;
  line-height: 1.45;
  text-align: left;
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.inia-panel__example:hover {
  border-color: color-mix(in srgb, var(--presence) 55%, var(--stroke));
  background: var(--bg-2);
}

.inia-panel__thread {
  display: grid;
  gap: 28px;
}

.inia-panel__load-failed {
  display: grid;
  justify-items: start;
  gap: 10px;
}

.inia-panel__foot {
  display: grid;
  gap: 8px;
  padding: 12px 16px 16px;
  border-top: 1px solid var(--stroke);
}

.inia-panel__problem {
  margin-top: 0;
  overflow-wrap: anywhere;
}

.inia-panel__place {
  display: inline-flex;
  align-items: center;
  justify-self: start;
  gap: 6px;
  max-width: 100%;
  padding: 2px 2px 2px 10px;
  border-radius: 9999px;
  background: var(--accent-info-light);
  color: var(--accent-info);
  font-size: 12px;
  font-weight: 600;
}

.inia-panel__place-label {
  min-width: 0;
  overflow-wrap: anywhere;
}

.inia-panel__place-icon {
  flex: none;
  width: 12px;
  height: 12px;
}

.inia-panel__place-remove {
  display: grid;
  flex: none;
  place-items: center;
  width: 24px;
  height: 24px;
  border-radius: 9999px;
  color: var(--accent-info);
}

.inia-panel__place-remove:hover {
  background: var(--bg-1);
}

.inia-panel__composer {
  display: grid;
  gap: 2px;
  padding: 8px 8px 8px 12px;
  border: 1px solid var(--input);
  border-radius: 12px;
  background: var(--background);
}

.inia-panel__composer:focus-within {
  border-color: var(--ring);
  box-shadow: 0 0 0 3px color-mix(in srgb, var(--ring) 15%, transparent);
}

.inia-panel__box {
  width: 100%;
  min-width: 0;
  min-height: 48px;
  max-height: 160px;
  padding: 2px 4px 2px 0;
  border: 0;
  background: transparent;
  color: var(--text-primary);
  font-family: inherit !important;
  font-size: 14px !important;
  line-height: 1.45 !important;
  resize: none;
}

.inia-panel__box::placeholder {
  color: var(--text-muted);
}

.inia-panel__box:focus-visible {
  outline: none;
}

.inia-panel__composer-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
}

.inia-panel__hint {
  min-width: 0;
  color: var(--text-secondary);
  font-size: 11.5px;
  line-height: 1.3;
}

.inia-panel__send {
  display: grid;
  flex: none;
  place-items: center;
  width: 32px;
  height: 32px;
  border-radius: 8px;
  background: var(--primary);
  color: var(--primary-foreground);
}

.inia-panel__send:disabled {
  background: var(--bg-2);
  color: var(--text-secondary);
  cursor: not-allowed;
}

.inia-panel__send-icon {
  width: 16px;
  height: 16px;
}

.inia-panel__busy {
  color: var(--text-secondary);
  font-size: 12px;
}
</style>
