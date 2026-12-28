<script setup lang="ts">
import { computed, nextTick, ref, useId, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import api from '@/api'
import { extractApiErrorMessage } from '@/api/base/errors'
import type { ReportWorkbookCellChange, ReportWorkbookVersion } from '@/api/workflowReports/schema'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { shortQuote } from '@/lib/iniaWorkspace'
import { formatDateTime } from '@/lib/utils'
import { readableFileName } from '@/lib/fileName'
import { currentVersionOf, formulaChangeOf } from '@/lib/workbookChanges'
import { storyCellOf, type StoryCell } from '@/lib/workbookStory'
import { useWorkbookWords } from '@/composables/useWorkbookWords'

const { executionId, fileId, name } = defineProps<{ executionId: string; fileId: string; name: string }>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ closed: [] }>()

const { t } = useI18n()
const { nameOf, placeOf } = useWorkbookWords()
const versions = api.WorkflowReports.useGetWorkbookVersions(executionId, () => fileId, () => open.value)
const restore = api.WorkflowReports.useRestoreWorkbookVersion()

const idBase = useId()
const confirming = ref<number | null>(null)
const problem = ref('')
const announcement = ref('')
const content = useTemplateRef<HTMLElement>('content')

const noteOf = (version: ReportWorkbookVersion) => {
  if (version.kind === 'accept' && version.request) {
    return t('shared.inia.workbook.history.kind.acceptFor', { request: shortQuote(version.request) })
  }
  if (version.kind === 'restore') {
    return t('shared.inia.workbook.history.kind.restore', { number: version.restoredVersion })
  }
  return t(`shared.inia.workbook.history.kind.${version.kind}`)
}

const shownValue = (value: string | null) => value ?? t('shared.inia.workbook.value.empty')

const changeOf = ({ was, now, stored }: StoryCell) => {
  if (was !== now) {
    return t('shared.inia.workbook.history.change', { was: shownValue(was), now: shownValue(now) })
  }
  return stored ? t('shared.inia.workbook.history.changeStored', { value: shownValue(now), was: stored.was, now: stored.now }) : shownValue(now)
}

const formulaLineOf = (cell: ReportWorkbookCellChange) => {
  const change = formulaChangeOf(cell)
  if (!change) {
    return null
  }
  if (change.replacedBy) {
    return t(`shared.inia.workbook.formula.replacedFrom.${change.replacedBy}`, { was: change.was })
  }
  return t(`shared.inia.workbook.formula.${change.was ? 'changed' : 'added'}`, { was: change.was, now: change.now })
}

const rows = computed(() =>
  (versions.data.value ?? []).map(version => ({
    version,
    title: t('shared.inia.workbook.history.version', { number: version.number, note: noteOf(version) }),
    meta: [formatDateTime(version.at), version.by].filter(Boolean).join(' · '),
    cells: version.cells.map(cell => {
      const shown = storyCellOf(cell)
      const place = placeOf(shown)
      const name = shown.label ? t('shared.inia.workbook.history.cellNamed', { name: nameOf(shown), cell: place }) : place
      return {
        key: cell.cell,
        text: t('shared.inia.workbook.history.cellChange', { cell: name, change: changeOf(shown) }),
        formula: formulaLineOf(cell),
      }
    }),
  })),
)

const confirmIdOf = (number: number) => `${idBase}-confirm-${number}`

const focusIn = async (selector: string) => {
  await nextTick()
  content.value?.querySelector<HTMLElement>(selector)?.focus()
}

const ask = (number: number) => {
  problem.value = ''
  confirming.value = number
  void focusIn('[data-testid="workbook-version-cancel"]')
}

const cancel = (number: number) => {
  confirming.value = null
  void focusIn(`[data-testid="workbook-version-restore-${number}"]`)
}

const confirm = async (number: number) => {
  const current = currentVersionOf(versions.data.value)
  if (restore.isPending.value || !current) {
    return
  }
  problem.value = ''
  try {
    await restore.mutateAsync({ id: executionId, fileId: current.fileId, number, currentVersion: current.number })
  } catch (error) {
    problem.value = extractApiErrorMessage(error, t('shared.inia.workbook.history.restoreFailed'))
    return
  }
  confirming.value = null
  announcement.value = t('shared.inia.workbook.history.restored', { number })
  await focusIn('[data-version-heading]')
}

const onOpenAutoFocus = (event: Event) => {
  event.preventDefault()
  void focusIn('[data-testid="workbook-history-description"]')
}

const onCloseAutoFocus = (event: Event) => {
  event.preventDefault()
  confirming.value = null
  problem.value = ''
  announcement.value = ''
  emit('closed')
}
</script>

<template>
  <Dialog v-model:open="open">
    <DialogContent
      own-button-styles
      class="max-w-2xl max-h-[calc(100dvh-2rem)] overflow-y-auto"
      data-testid="workbook-history"
      @open-auto-focus="onOpenAutoFocus"
      @close-auto-focus="onCloseAutoFocus"
    >
      <div ref="content" class="workbook-history">
        <DialogHeader>
          <DialogTitle class="workbook-history__heading" dir="auto">{{ t('shared.inia.workbook.history.title', { name: readableFileName(name) }) }}</DialogTitle>
          <DialogDescription tabindex="-1" class="outline-none" data-testid="workbook-history-description">
            {{ t('shared.inia.workbook.history.description') }}
          </DialogDescription>
        </DialogHeader>

        <p class="sr-only" role="status" data-testid="workbook-history-status">{{ announcement }}</p>
        <p class="workbook-history__problem" role="alert" data-testid="workbook-history-problem">{{ problem }}</p>

        <p v-if="versions.isLoading.value" class="workbook-history__note">{{ t('shared.inia.workbook.history.loading') }}</p>
        <p v-else-if="versions.isError.value" class="workbook-history__note">{{ t('shared.inia.workbook.history.loadFailed') }}</p>
        <ol v-else class="workbook-history__list">
          <li v-for="row in rows" :key="row.version.number" class="workbook-history__version" :data-testid="`workbook-version-${row.version.number}`">
            <div class="workbook-history__head">
              <div class="min-w-0">
                <h3 tabindex="-1" class="workbook-history__title focus-ring" data-version-heading>{{ row.title }}</h3>
                <p class="workbook-history__meta">{{ row.meta }}</p>
              </div>
              <Badge v-if="row.version.current" variant="outline" data-testid="workbook-version-current">
                {{ t('shared.inia.workbook.history.current') }}
              </Badge>
              <Button
                v-else
                variant="outline"
                size="sm"
                :aria-label="t('shared.inia.workbook.history.restoreFor', { number: row.version.number, name })"
                :aria-expanded="confirming === row.version.number"
                :aria-controls="confirmIdOf(row.version.number)"
                :data-testid="`workbook-version-restore-${row.version.number}`"
                @click="ask(row.version.number)"
              >
                {{ t('shared.inia.workbook.history.restore') }}
              </Button>
            </div>
            <ul
              v-if="row.cells.length"
              class="workbook-history__cells"
              :aria-label="t('shared.inia.workbook.history.cellsLabel', { number: row.version.number })"
              data-testid="workbook-version-cells"
            >
              <li v-for="cell in row.cells" :key="cell.key">
                {{ cell.text }}
                <span v-if="cell.formula" class="workbook-history__formula">{{ cell.formula }}</span>
              </li>
            </ul>
            <p v-else-if="row.version.number > 1" class="workbook-history__note">{{ t('shared.inia.workbook.history.noCells') }}</p>
            <div
              v-if="confirming === row.version.number"
              :id="confirmIdOf(row.version.number)"
              class="workbook-history__confirm"
              data-testid="workbook-version-confirm"
            >
              <p>{{ t('shared.inia.workbook.history.confirm', { number: row.version.number }) }}</p>
              <div class="workbook-history__confirm-actions">
                <Button variant="ghost" size="sm" data-testid="workbook-version-cancel" @click="cancel(row.version.number)">
                  {{ t('shared.inia.workbook.history.cancel') }}
                </Button>
                <Button size="sm" wrap :disabled="restore.isPending.value" data-testid="workbook-version-confirm-restore" @click="confirm(row.version.number)">
                  {{ t('shared.inia.workbook.history.confirmRestore', { number: row.version.number }) }}
                </Button>
              </div>
            </div>
          </li>
        </ol>
      </div>
    </DialogContent>
  </Dialog>
</template>

<style scoped>
.workbook-history {
  display: grid;
  gap: var(--spacing-md);
  min-width: 0;
}

.workbook-history__heading {
  padding-right: 32px;
  overflow-wrap: anywhere;
}

.workbook-history__problem {
  margin: 0;
  font-size: 14px;
  line-height: 1.5;
  color: var(--accent-error);
}

.workbook-history__problem:empty {
  display: none;
}

.workbook-history__note {
  margin: 0;
  font-size: 14px;
  color: var(--text-secondary);
}

.workbook-history__list {
  display: grid;
  gap: var(--spacing-sm);
  margin: 0;
  padding: 0;
  list-style: none;
}

.workbook-history__version {
  display: grid;
  gap: var(--spacing-sm);
  padding: var(--spacing-sm);
  border: 1px solid var(--stroke);
  border-radius: var(--radius-small);
  background: var(--bg-1);
}

.workbook-history__head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: var(--spacing-sm);
}

.workbook-history__title {
  margin: 0;
  font-size: 14px;
  font-weight: 600;
  color: var(--text-primary);
  overflow-wrap: anywhere;
  border-radius: var(--radius-small);
}

.workbook-history__meta {
  margin: 2px 0 0;
  font-size: 13px;
  color: var(--text-secondary);
}

.workbook-history__cells {
  display: grid;
  gap: 2px;
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 13px;
  font-variant-numeric: tabular-nums;
  color: var(--text-primary);
  overflow-wrap: anywhere;
}

.workbook-history__formula {
  display: block;
  color: var(--text-secondary);
}

.workbook-history__confirm {
  display: grid;
  gap: var(--spacing-sm);
  padding: var(--spacing-sm);
  border-radius: var(--radius-small);
  background: var(--bg-2);
  font-size: 14px;
  line-height: 1.5;
  color: var(--text-primary);
}

.workbook-history__confirm p {
  margin: 0;
}

.workbook-history__confirm-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: flex-end;
  gap: var(--spacing-sm);
}
</style>
