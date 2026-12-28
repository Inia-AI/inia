<script setup lang="ts">
import { computed, nextTick, ref, useId, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import { ChevronLeft, Download, X } from '@lucide/vue'
import api from '@/api'
import type { ReportProposalSetState, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import WorkbookBrief from '@/components/molecules/WorkbookChanges/WorkbookBrief.vue'
import WorkbookList from '@/components/molecules/WorkbookChanges/WorkbookList.vue'
import WorkbookHeadline from '@/components/molecules/WorkbookPreview/WorkbookHeadline.vue'
import WorkbookPreview from '@/components/molecules/WorkbookPreview/WorkbookPreview.vue'
import { Button } from '@/components/ui/button'
import { Dialog, DialogClose, DialogContent, DialogDescription, DialogTitle } from '@/components/ui/dialog'
import { useFileDownload } from '@/composables/useFileDownload'
import { readableFileName } from '@/lib/fileName'
import { placeIn } from '@/lib/workbookGrid'
import { storyOf } from '@/lib/workbookStory'

const { executionId = '', workbook, shownName = null, state, versionNumber = null, replaced = false, reason = '', acceptLabel = null, discardLabel = null, busy = false } = defineProps<{
  executionId?: string
  workbook: ReportProposalWorkbook
  /** The name the page gives the file, where the readable name alone would fit another file too. */
  shownName?: string | null
  state: ReportProposalSetState
  versionNumber?: number | null
  /** A later version took the place of the one these changes made. */
  replaced?: boolean
  reason?: string
  /** The words on Accept, while the changes can be accepted. */
  acceptLabel?: string | null
  /** The words on Discard, while the changes can be discarded. */
  discardLabel?: string | null
  busy?: boolean
}>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ closed: []; accept: []; discard: [] }>()

const { t } = useI18n()
const idBase = useId()
const content = useTemplateRef<HTMLElement>('content')

const detailed = ref(false)
const story = computed(() => storyOf(workbook))
const name = computed(() => shownName ?? readableFileName(workbook.name))
const known = computed(() => workbook.checked && workbook.passed)
const stored = computed(() => known.value && !workbook.recalculated)
// The platform starts a warning about one cell with its name and its address: Debt cover (LLCR) (Cover!B2) moves from 1.1 to 1.3.
const CELL_IN_WARNING = /^(.+?)\s\(((?:'(?:[^']|'')+'|[^()!']+)!\$?[A-Z]{1,3}\$?\d+)\)/
// The dialog names the file in its title, so a warning about it need not.
const warnings = computed(() => (workbook.headline ?? []).map(line => line.replaceAll(` in ${workbook.name}`, '').replaceAll(`The workbook ${workbook.name}`, 'The workbook').replaceAll(workbook.name, name.value)))

// The name opens the cell in place of its address, and a cell the sheet cannot open keeps the address.
const linkOf = (line: string) => {
  const [whole = '', text = '', cell = ''] = CELL_IN_WARNING.exec(line) ?? []
  return !detailed.value && sheets.value && placeIn(sheets.value, cell) ? { text, cell, rest: line.slice(whole.length) } : null
}

const description = computed(() => {
  if (state === 'open') {
    return t(`shared.inia.workbook.view.state.${known.value ? 'open' : 'openBlocked'}`)
  }
  if (state === 'accepted') {
    const accepted = versionNumber ? t(`shared.inia.workbook.view.state.${replaced ? 'replaced' : 'accepted'}`, { number: versionNumber }) : t('shared.inia.workbook.view.state.acceptedNoNumber')
    return `${accepted} ${t('shared.inia.workbook.view.dataDownload')}`
  }
  return t(`shared.inia.workbook.view.state.${state === 'restored' ? 'restored' : 'notApplied'}`)
})

const downloadable = computed(() => !!workbook.pendingDocumentId && workbook.passed && (state === 'open' || state === 'accepted'))
const downloadLabel = computed(() =>
  versionNumber
    ? t('shared.inia.workbook.downloadVersion', { name: workbook.name, number: versionNumber })
    : t('shared.inia.workbook.downloadProposed', { name: workbook.name }),
)
const { download, problem, pending } = useFileDownload()
const onDownload = () => {
  if (workbook.pendingDocumentId) {
    void download(workbook.pendingDocumentId, workbook.name, t('shared.inia.workbook.downloadFailed', { name: workbook.name }))
  }
}

const preview = api.WorkflowReports.useGetWorkbookPreview(executionId, () => workbook.documentId, () => (workbook.passed ? (workbook.pendingDocumentId ?? null) : null), () => open.value && !!executionId)
const sheets = computed(() => (preview.data.value?.sheets.some(sheet => sheet.rows.length > 0) ? preview.data.value : null))
const asSheet = computed(() => !!sheets.value || preview.isLoading.value)
const view = useTemplateRef<{ goTo: (cell: string) => void }>('view')
// A file with no sheet to show stays that way. A busy platform or a lost connection may not.
const canTryAgain = computed(() => {
  const error = preview.error.value
  return !asSheet.value && isAxiosError(error) && (!error.response || error.response.status >= 500)
})
const tryAgain = () => {
  void preview.refetch()
  focusOn('workbook-changes-title')
}

const status = computed(() => {
  if (preview.isLoading.value) {
    return t('shared.inia.workbook.preview.loading')
  }
  return preview.isFetched.value ? t(`shared.inia.workbook.preview.${sheets.value ? 'opened' : 'listed'}`) : ''
})
// A screen reader reads a region only when its text changes on a page it already knows.
const announced = ref('')
watch(
  [open, status],
  async () => {
    await nextTick()
    announced.value = open.value ? status.value : ''
  },
  { immediate: true },
)

const explained = ref(false)
// The server says so itself when Inia stopped before the recalculation.
const saysStored = computed(() => stored.value && !warnings.value.some(line => line.includes('could not be recalculated')))

let cameFrom: HTMLElement | null = null
const openList = async (pressed: EventTarget | null) => {
  cameFrom = pressed as HTMLElement | null
  detailed.value = true
  await nextTick()
  content.value?.closest('[role="dialog"]')?.scrollTo?.(0, 0)
  focusOn('workbook-back')
}
const closeList = async () => {
  detailed.value = false
  await nextTick()
  // The button that opened the list goes when the draft changes meanwhile.
  const back = cameFrom?.isConnected ? cameFrom : (find('workbook-see-detail') ?? find('workbook-changes-title'))
  back?.focus()
}
watch(open, isOpen => {
  if (isOpen) {
    detailed.value = false
    explained.value = false
  }
})

const find = (testId: string) => content.value?.querySelector<HTMLElement>(`[data-testid="${testId}"]`)
const focusOn = (testId: string) => find(testId)?.focus()

const onOpenAutoFocus = async (event: Event) => {
  event.preventDefault()
  await nextTick()
  focusOn('workbook-changes-title')
}

const onCloseAutoFocus = (event: Event) => {
  event.preventDefault()
  emit('closed')
}
</script>

<template>
  <Dialog v-model:open="open">
    <DialogContent
      own-button-styles
      hide-close-button
      :class="['workbook-changes-dialog block max-h-[calc(100dvh-3rem)] overflow-y-auto p-0', { 'workbook-changes-dialog--sheet': asSheet }, detailed ? 'max-w-2xl' : asSheet ? 'max-w-5xl' : 'max-w-lg']"
      data-testid="workbook-changes"
      @open-auto-focus="onOpenAutoFocus"
      @close-auto-focus="onCloseAutoFocus"
    >
      <div ref="content" class="changes-view" :class="{ 'changes-view--sheet': asSheet }">
        <p class="sr-only" role="status" data-testid="workbook-status">{{ announced }}</p>
        <header class="changes-view__header">
          <button v-if="detailed" type="button" class="changes-view__back focus-ring" :aria-label="t(`shared.inia.workbook.view.${asSheet ? 'backToSheet' : 'backLabel'}`)" data-testid="workbook-back" @click="closeList">
            <ChevronLeft class="changes-view__back-icon" aria-hidden="true" />
            {{ t('shared.inia.workbook.view.back') }}
          </button>
          <div class="changes-view__heading">
            <DialogTitle tabindex="-1" class="changes-view__title" dir="auto" :title="workbook.name" data-testid="workbook-changes-title">{{ name }}</DialogTitle>
            <DialogDescription class="changes-view__state" :class="{ 'sr-only': state === 'open' }" data-testid="workbook-changes-description">{{ description }}</DialogDescription>
          </div>
          <button v-if="downloadable" type="button" class="changes-view__close focus-ring" :title="t('shared.inia.workbook.view.download')" :aria-label="downloadLabel" :aria-disabled="pending || undefined" data-testid="workbook-changes-download" @click="onDownload">
            <Download class="changes-view__close-icon" aria-hidden="true" />
          </button>
          <DialogClose class="changes-view__close focus-ring" :aria-label="t('shared.inia.workbook.view.close')" data-testid="workbook-changes-close">
            <X class="changes-view__close-icon" aria-hidden="true" />
          </DialogClose>
        </header>

        <div class="changes-view__body">
          <IniaWarning v-if="workbook.checked && !workbook.passed" data-testid="workbook-changes-failed">{{ t('shared.inia.workbook.view.failed') }}</IniaWarning>
          <IniaWarning v-else-if="!workbook.checked" data-testid="workbook-changes-unchecked">{{ t('shared.inia.workbook.view.unchecked') }}</IniaWarning>
          <IniaWarning v-for="line in warnings" :key="line" :hidden-label="t('shared.inia.workbook.warnings.hidden')" data-testid="workbook-changes-warning">
            <template v-if="linkOf(line)"><button type="button" class="changes-view__cell focus-ring" @click="view?.goTo(linkOf(line)!.cell)">{{ linkOf(line)!.text }}</button>{{ linkOf(line)!.rest }}</template>
            <template v-else>{{ line }}</template>
          </IniaWarning>
          <IniaWarning v-if="saysStored" data-testid="workbook-changes-not-recalculated">{{ t('shared.inia.workbook.view.notRecalculated') }}</IniaWarning>

          <div v-if="asSheet" v-show="!detailed" class="changes-view__sheet">
            <div class="changes-view__top">
              <WorkbookHeadline class="changes-view__line" :story="story" :preview="sheets" :results-known="known && workbook.recalculated" @show="cell => view?.goTo(cell)" @list="openList" />
              <button v-if="reason" type="button" class="changes-view__why focus-ring" :aria-expanded="explained" data-testid="workbook-why" @click="explained = !explained">{{ t('shared.inia.workbook.view.why') }}</button>
            </div>
            <div v-if="explained" class="changes-view__reason">
              <p dir="auto" data-testid="workbook-reason">{{ reason }}</p>
              <p v-if="state === 'open'" data-testid="workbook-data-download">{{ t('shared.inia.workbook.view.dataDownload') }}</p>
            </div>
            <WorkbookPreview v-if="sheets" ref="view" :preview="sheets" :story="story" :stored="stored" @list="openList" />
            <p v-else class="changes-view__opening" data-testid="workbook-opening">{{ t('shared.inia.workbook.preview.loading') }}</p>
          </div>
          <WorkbookList v-if="detailed" :story="story" :reason="reason" :heading-id="idBase" :open="state === 'open'" />
          <template v-else-if="!asSheet">
            <p v-if="canTryAgain" class="changes-view__not-opened" data-testid="workbook-not-opened">
              {{ t('shared.inia.workbook.preview.notOpened') }}
              <button type="button" class="changes-view__cell focus-ring" data-testid="workbook-try-again" @click="tryAgain">{{ t('shared.inia.workbook.preview.tryAgain') }}</button>
            </p>
            <WorkbookBrief :workbook="workbook" :story="story" :heading-id="idBase" @detail="openList" />
          </template>
        </div>

        <footer v-if="discardLabel || problem" class="changes-view__footer">
          <p class="changes-view__problem" role="alert" data-testid="workbook-changes-problem">{{ problem }}</p>
          <div v-if="discardLabel" class="changes-view__decide">
            <Button v-if="acceptLabel" type="button" size="sm" :aria-disabled="busy || undefined" data-testid="workbook-changes-accept" @click="emit('accept')">{{ acceptLabel }}</Button>
            <Button type="button" size="sm" variant="ghost" :aria-disabled="busy || undefined" data-testid="workbook-changes-discard" @click="emit('discard')">{{ discardLabel }}</Button>
          </div>
        </footer>
      </div>
    </DialogContent>
  </Dialog>
</template>

<style scoped>
.changes-view {
  display: grid;
  min-width: 0;
  color: var(--text-primary);
}

.changes-view__header {
  position: sticky;
  z-index: 2;
  top: 0;
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 18px 16px 6px 24px;
  background: var(--bg-1);
}

.changes-view__back {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 2px;
  margin-inline-start: -6px;
  padding: 3px 8px 3px 2px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
  font-size: 14px;
  font-weight: 600;
}

.changes-view__back:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.changes-view__back-icon {
  width: 16px;
  height: 16px;
}

.changes-view__heading {
  display: grid;
  flex: 1;
  gap: 2px;
  min-width: 0;
}

.changes-view__title {
  outline: none;
  font-size: 18px;
  font-weight: 700;
  line-height: 1.3;
  overflow-wrap: anywhere;
}

.changes-view__state {
  color: var(--text-secondary);
  font-size: 14px;
}

.changes-view__close {
  display: grid;
  flex: none;
  place-items: center;
  width: 32px;
  height: 32px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.changes-view__close:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.changes-view__close-icon {
  width: 17px;
  height: 17px;
}

.changes-view__body,
.changes-view__sheet {
  display: grid;
  gap: 14px;
  min-width: 0;
}

.changes-view__body {
  padding: 6px 24px 18px;
  font-size: 14px;
  line-height: 1.5;
}

.changes-view__cell {
  border-radius: var(--radius-small);
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.changes-view__top {
  display: flex;
  align-items: flex-start;
  gap: 16px;
}

.changes-view__line {
  flex: 1;
}

.changes-view__why {
  flex: none;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
  font-size: 13px;
  line-height: 22px;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.changes-view__why:hover {
  color: var(--text-primary);
}

.changes-view__reason,
.changes-view__reason p,
.changes-view__not-opened,
.changes-view__opening {
  margin: 0;
  color: var(--text-secondary);
}

.changes-view__reason {
  display: grid;
  gap: 4px;
}

.changes-view__opening {
  display: grid;
  place-items: center;
  height: max(260px, min(56dvh, 520px));
  border: 1px solid var(--stroke-hover);
  border-radius: var(--radius-small);
  background: var(--bg-0);
}

.changes-view__footer {
  position: sticky;
  z-index: 2;
  bottom: 0;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  padding: 12px 24px;
  border-top: 1px solid var(--stroke);
  background: var(--bg-1);
}

.changes-view__decide {
  display: flex;
  gap: 8px;
}

.changes-view__footer :deep([aria-disabled='true']) {
  opacity: 0.5;
  cursor: not-allowed;
}

.changes-view__problem {
  flex-basis: 100%;
  margin: 0;
  color: var(--accent-error);
  font-size: 13px;
}

.changes-view__problem:empty {
  display: none;
}

@media (max-width: 640px) {
  /* The view fills the screen, and grows past it where the sheet would have less than its least height. */
  .changes-view--sheet {
    min-height: 100dvh;
  }

  .changes-view--sheet,
  .changes-view--sheet .changes-view__body,
  .changes-view__sheet {
    display: flex;
    flex-direction: column;
  }

  .changes-view--sheet .changes-view__body,
  .changes-view__sheet {
    flex: 1 0 auto;
  }

  .changes-view__opening {
    flex: 1 0 260px;
    height: auto;
  }

  .changes-view__header {
    padding: 12px 10px 2px 16px;
  }

  .changes-view__body {
    padding: 6px 16px 14px;
  }

  .changes-view__footer {
    padding: 10px 16px;
  }
}
/* On a short screen, such as a page at 200% zoom, a fixed header and footer would leave no room for the sheet. */
@media (max-height: 480px) {
  .changes-view__header,
  .changes-view__footer {
    position: static;
  }
}
</style>

<style>
/* A control that takes focus stops clear of the header and the footer, which stay in view. */
.workbook-changes-dialog {
  scroll-padding-block: 96px 76px;
}

.workbook-changes-dialog.dialog-content-modern {
  width: calc(100% - 24px);
}

@media (max-width: 640px) {
  .workbook-changes-dialog--sheet.dialog-content-modern {
    width: 100%;
    height: 100dvh;
    max-height: none;
    border: 0 !important;
    border-radius: 0 !important;
  }
}
</style>
