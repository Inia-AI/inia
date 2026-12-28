<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { Download, FileSpreadsheet } from '@lucide/vue'
import api from '@/api'
import type { ReportProposalWorkbook } from '@/api/reportConversation/schema'
import WorkbookHistoryDialog from '@/components/molecules/WorkbookHistoryDialog/WorkbookHistoryDialog.vue'
import { useToast } from '@/components/ui/toast/use-toast'
import { useFileDownload } from '@/composables/useFileDownload'
import { currentVersionOf } from '@/lib/workbookChanges'

const { executionId, fileId, workbookId, name, shownName, proposed = null } = defineProps<{
  executionId: string
  fileId: string
  workbookId?: string
  name: string
  /** The name without the id a run adds, where that still tells the workbooks apart. */
  shownName?: string
  proposed?: ReportProposalWorkbook | null
}>()

const { t } = useI18n()
const versionsId = computed(() => workbookId ?? fileId)
const versions = api.WorkflowReports.useGetWorkbookVersions(executionId, () => versionsId.value)
const current = computed(() => currentVersionOf(versions.data.value))
const hasHistory = computed(() => (versions.data.value?.length ?? 0) > 1)

const state = computed(() => {
  if (proposed) {
    return t('shared.inia.workbook.chip.changeProposed')
  }
  return current.value ? t('shared.inia.workbook.chip.version', { number: current.value.number }) : ''
})

const downloadLabel = computed(() =>
  current.value
    ? t('shared.inia.workbook.chip.download', { name, number: current.value.number })
    : t('shared.inia.workbook.chip.downloadCurrent', { name }),
)
const { toast } = useToast()
const { download, problem, pending } = useFileDownload()
const onDownload = async () => {
  await download(current.value?.fileId ?? fileId, name, t('shared.inia.workbook.downloadFailed', { name }))
  if (problem.value) {
    toast({ class: 'text-sm', description: problem.value, variant: 'destructive' })
  }
}

const historyOpen = ref(false)
const historyButton = useTemplateRef<HTMLButtonElement>('historyButton')
const onHistoryClosed = async () => {
  await nextTick()
  historyButton.value?.focus()
}
</script>

<template>
  <div class="workbook-chip" role="group" :aria-label="name" data-testid="workbook-chip">
    <FileSpreadsheet class="workbook-chip__icon" aria-hidden="true" />
    <span class="workbook-chip__name workbook-chip__wide" dir="auto" :title="name" data-testid="workbook-chip-name">{{ shownName ?? name }}</span>
    <span
      v-if="state"
      class="workbook-chip__state workbook-chip__wide"
      :class="{ 'workbook-chip__state--proposed': proposed }"
      data-testid="workbook-chip-state"
    >
      {{ state }}
    </span>
    <button
      v-if="hasHistory"
      ref="historyButton"
      type="button"
      class="workbook-chip__link focus-ring"
      aria-haspopup="dialog"
      :aria-expanded="historyOpen"
      :aria-label="t('shared.inia.workbook.chip.historyFor', { name })"
      data-testid="workbook-chip-history"
      @click="historyOpen = true"
    >
      {{ t('shared.inia.workbook.chip.history') }}
    </button>
    <button
      type="button"
      class="workbook-chip__download focus-ring"
      :aria-label="downloadLabel"
      :title="downloadLabel"
      :aria-disabled="pending || undefined"
      data-testid="workbook-chip-download"
      @click="onDownload"
    >
      <Download class="workbook-chip__download-icon" aria-hidden="true" />
    </button>
    <WorkbookHistoryDialog v-model:open="historyOpen" :execution-id="executionId" :file-id="versionsId" :name="name" @closed="onHistoryClosed" />
  </div>
</template>

<style scoped>
.workbook-chip {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 8px;
  height: 34px;
  max-width: 100%;
  padding: 0 4px 0 10px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  font-size: 13px;
  white-space: nowrap;
}

.workbook-chip__icon {
  flex: none;
  width: 16px;
  height: 16px;
  color: var(--excel-icon);
}

.workbook-chip__name {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  color: var(--text-primary);
  font-weight: 600;
}

.workbook-chip__state {
  color: var(--text-secondary);
}

.workbook-chip__state--proposed {
  color: var(--accent-info);
  font-weight: 600;
}

.workbook-chip__link {
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.workbook-chip__download {
  display: grid;
  flex: none;
  place-items: center;
  width: 26px;
  height: 26px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.workbook-chip__download:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.workbook-chip__download[aria-disabled='true'] {
  opacity: 0.5;
  cursor: not-allowed;
}

.workbook-chip__download-icon {
  width: 15px;
  height: 15px;
}

@media (max-width: 899px) {
  .workbook-chip__wide {
    position: absolute;
    width: 1px;
    height: 1px;
    padding: 0;
    margin: -1px;
    overflow: hidden;
    clip: rect(0, 0, 0, 0);
    white-space: nowrap;
    border: 0;
  }
}
</style>
