<script setup lang="ts">
import { computed, inject, nextTick, onUnmounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import api from '@/api'
import type { ReportProposalSetState, ReportProposalWorkbook } from '@/api/reportConversation/schema'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import IniaChangeRow from '@/components/molecules/IniaChangeRow/IniaChangeRow.vue'
import WorkbookChangesDialog from '@/components/molecules/WorkbookChanges/WorkbookChangesDialog.vue'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import { INIA_REVIEW_KEY } from '@/lib/proposalSets'
import { versionOfFile } from '@/lib/workbookChanges'
import { storyOf } from '@/lib/workbookStory'

const { workbook, state, setVersion, named = false } = defineProps<{
  workbook: ReportProposalWorkbook
  state: ReportProposalSetState
  /** The version of the changes on screen. A press goes with the version it was made on. */
  setVersion: string
  shownName: string
  reason: string
  /** The draft changes several workbooks, so the line says which one. */
  named?: boolean
  acceptLabel?: string | null
  discardLabel?: string | null
  busy?: boolean
}>()
const emit = defineEmits<{ accept: [version: string]; discard: [version: string]; left: [] }>()

const { t } = useI18n()
const { lineOf, valueOf } = useWorkbookWords()
const review = inject(INIA_REVIEW_KEY, null)
const executionId = review?.executionId ?? ''

const versions = api.WorkflowReports.useGetWorkbookVersions(executionId, () => workbook.documentId, () => state === 'accepted' && !!executionId)
const version = computed(() => (state === 'accepted' ? versionOfFile(versions.data.value, workbook.pendingDocumentId) : null))

const line = computed(() => lineOf(storyOf(workbook)))

const open = ref(false)
const row = useTemplateRef<{ focus: () => void }>('row')
let chosen: (() => void) | null = null
const choose = (choice: (version: string) => void) => {
  const version = setVersion
  chosen = () => choice(version)
  open.value = false
}
const onClosed = async () => {
  await nextTick()
  row.value?.focus()
  chosen?.()
  chosen = null
}
// Not before the view is gone: until then it takes back any focus the panel gives away.
onUnmounted(() => {
  if (open.value || chosen) {
    emit('left')
  }
})
</script>

<template>
  <div class="workbook-row" data-testid="workbook-card">
    <IniaChangeRow ref="row" :name="line.name" :full-name="workbook.name" :action="t('shared.inia.workbook.see')" opens-dialog :open="open" @press="open = true">
      <template #before><span class="workbook-row__file">{{ named ? `${shownName}:` : t('shared.inia.changes.excel') }}</span>{{ ' ' }}</template>
      <ValueChange v-if="line.cell" v-bind="valueOf(line.cell)" />
    </IniaChangeRow>
    <WorkbookChangesDialog
      v-model:open="open"
      :execution-id="executionId"
      :workbook="workbook"
      :shown-name="shownName"
      :state="state"
      :version-number="version?.number ?? null"
      :replaced="version?.current === false"
      :reason="reason"
      :accept-label="acceptLabel"
      :discard-label="discardLabel"
      :busy="busy"
      @closed="onClosed"
      @accept="choose(version => emit('accept', version))"
      @discard="choose(version => emit('discard', version))"
    />
  </div>
</template>

<style scoped>
.workbook-row {
  border-radius: inherit;
}

.workbook-row__file {
  color: var(--text-secondary);
}
</style>
