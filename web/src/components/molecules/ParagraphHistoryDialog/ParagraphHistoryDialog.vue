<script setup lang="ts">
import { computed, nextTick, ref, useId, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import api from '@/api'
import { extractApiErrorMessage } from '@/api/base/errors'
import type { ReportParagraphVersion } from '@/api/workflowReports/schema'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { shortQuote } from '@/lib/iniaWorkspace'
import { useChangeMarks } from '@/composables/useChangeMarks'
import { renderContent } from '@/lib/renderContent'
import { vSafeHtml } from '@/lib/safeHtml'
import { formatDateTime } from '@/lib/utils'

const { executionId, paragraphId, place, baseSha256 } = defineProps<{
  executionId: string
  paragraphId: string
  place: string
  baseSha256?: string
}>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ closed: [] }>()

const { t } = useI18n()
const versions = api.WorkflowReports.useGetParagraphVersions(executionId, () => paragraphId, () => open.value)
const restore = api.WorkflowReports.useRestoreParagraphVersion()

const idBase = useId()
const confirming = ref<number | null>(null)
const problem = ref('')
const announcement = ref('')
const content = useTemplateRef<HTMLElement>('content')

const noteOf = (version: ReportParagraphVersion) => {
  if (version.kind === 'accept' && version.request) {
    return t('shared.components.paragraphHistory.kind.acceptFor', { request: shortQuote(version.request) })
  }
  if (version.kind === 'restore') {
    return t('shared.components.paragraphHistory.kind.restore', { number: version.restoredVersion })
  }
  return t(`shared.components.paragraphHistory.kind.${version.kind}`)
}

const markChanges = useChangeMarks()

const rows = computed(() => {
  const all = versions.data.value ?? []
  const rendered = all.map(version => renderContent(version.content))
  return all.map((version, index) => {
    const previous = rendered[index + 1]
    return {
      version,
      title: t('shared.components.paragraphHistory.version', { number: version.number, note: noteOf(version) }),
      meta: [formatDateTime(version.at), version.by].filter(Boolean).join(' · '),
      html: previous === undefined ? rendered[index]! : markChanges(previous, rendered[index]!),
    }
  })
})

const confirmIdOf = (number: number) => `${idBase}-confirm-${number}`

const focusIn = async (selector: string) => {
  await nextTick()
  content.value?.querySelector<HTMLElement>(selector)?.focus()
}

const ask = (number: number) => {
  problem.value = ''
  confirming.value = number
  void focusIn('[data-testid="paragraph-version-cancel"]')
}

const cancel = (number: number) => {
  confirming.value = null
  void focusIn(`[data-testid="paragraph-version-restore-${number}"]`)
}

const confirm = async (number: number) => {
  if (restore.isPending.value) {
    return
  }
  problem.value = ''
  try {
    await restore.mutateAsync({ id: executionId, paragraphId, number, baseSha256 })
  } catch (error) {
    problem.value = extractApiErrorMessage(error, t('shared.components.paragraphHistory.restoreFailed'))
    return
  }
  confirming.value = null
  announcement.value = t('shared.components.paragraphHistory.restored', { number })
  await focusIn('[data-version-heading]')
}

const onOpenAutoFocus = (event: Event) => {
  event.preventDefault()
  void focusIn('[data-testid="paragraph-history-description"]')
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
      data-testid="paragraph-history"
      @open-auto-focus="onOpenAutoFocus"
      @close-auto-focus="onCloseAutoFocus"
    >
      <div ref="content" class="paragraph-history">
        <DialogHeader>
          <DialogTitle class="paragraph-history__heading">{{ t('shared.components.paragraphHistory.title', { place }) }}</DialogTitle>
          <DialogDescription tabindex="-1" class="outline-none" data-testid="paragraph-history-description">
            {{ t('shared.components.paragraphHistory.description') }}
          </DialogDescription>
        </DialogHeader>

        <p class="sr-only" role="status" data-testid="paragraph-history-status">{{ announcement }}</p>
        <p class="paragraph-history__problem" role="alert" data-testid="paragraph-history-problem">{{ problem }}</p>

        <p v-if="versions.isLoading.value" class="paragraph-history__note">{{ t('shared.components.paragraphHistory.loading') }}</p>
        <p v-else-if="versions.isError.value" class="paragraph-history__note">{{ t('shared.components.paragraphHistory.loadFailed') }}</p>
        <ol v-else class="paragraph-history__list">
          <li
            v-for="row in rows"
            :key="row.version.number"
            class="paragraph-history__version"
            :data-testid="`paragraph-version-${row.version.number}`"
          >
            <div class="paragraph-history__head">
              <div class="min-w-0">
                <h3 tabindex="-1" class="paragraph-history__title focus-ring" data-version-heading>{{ row.title }}</h3>
                <p class="paragraph-history__meta">{{ row.meta }}</p>
              </div>
              <Badge v-if="row.version.current" variant="outline" data-testid="paragraph-version-current">
                {{ t('shared.components.paragraphHistory.current') }}
              </Badge>
              <Button
                v-else
                variant="outline"
                size="sm"
                :aria-label="t('shared.components.paragraphHistory.restoreFor', { number: row.version.number })"
                :aria-expanded="confirming === row.version.number"
                :aria-controls="confirmIdOf(row.version.number)"
                :data-testid="`paragraph-version-restore-${row.version.number}`"
                @click="ask(row.version.number)"
              >
                {{ t('shared.components.paragraphHistory.restore') }}
              </Button>
            </div>
            <div class="paragraph-history__text change-marks" v-safe-html="row.html" />
            <IniaWarning v-if="row.version.figureNotice" data-testid="paragraph-version-figure-notice">{{ row.version.figureNotice }}</IniaWarning>
            <div
              v-if="confirming === row.version.number"
              :id="confirmIdOf(row.version.number)"
              class="paragraph-history__confirm"
              data-testid="paragraph-version-confirm"
            >
              <p>{{ t('shared.components.paragraphHistory.confirm', { number: row.version.number }) }}</p>
              <div class="paragraph-history__confirm-actions">
                <Button variant="ghost" size="sm" data-testid="paragraph-version-cancel" @click="cancel(row.version.number)">
                  {{ t('shared.components.paragraphHistory.cancel') }}
                </Button>
                <Button
                  size="sm"
                  wrap
                  :disabled="restore.isPending.value"
                  data-testid="paragraph-version-confirm-restore"
                  @click="confirm(row.version.number)"
                >
                  {{ t('shared.components.paragraphHistory.confirmRestore', { number: row.version.number }) }}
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
.paragraph-history {
  display: grid;
  gap: var(--spacing-md);
  min-width: 0;
}

.paragraph-history__heading {
  padding-right: 32px;
  overflow-wrap: anywhere;
}

.paragraph-history__problem {
  margin: 0;
  font-size: 14px;
  line-height: 1.5;
  color: var(--accent-error);
}

.paragraph-history__problem:empty {
  display: none;
}

.paragraph-history__note {
  margin: 0;
  font-size: 14px;
  color: var(--text-secondary);
}

.paragraph-history__list {
  display: grid;
  gap: var(--spacing-sm);
  margin: 0;
  padding: 0;
  list-style: none;
}

.paragraph-history__version {
  display: grid;
  gap: var(--spacing-sm);
  padding: var(--spacing-sm);
  border: 1px solid var(--stroke);
  border-radius: var(--radius-small);
  background: var(--bg-1);
}

.paragraph-history__head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: var(--spacing-sm);
}

.paragraph-history__title {
  margin: 0;
  font-size: 14px;
  font-weight: 600;
  color: var(--text-primary);
  overflow-wrap: anywhere;
  border-radius: var(--radius-small);
}

.paragraph-history__meta {
  margin: 2px 0 0;
  font-size: 13px;
  color: var(--text-secondary);
}

.paragraph-history__text {
  font-size: 14px;
  line-height: 1.6;
  color: var(--text-primary);
  overflow-wrap: anywhere;
}

.paragraph-history__text :deep(p) {
  margin: 0 0 0.5em;
}

.paragraph-history__text :deep(p:last-child) {
  margin-bottom: 0;
}

.paragraph-history__confirm {
  display: grid;
  gap: var(--spacing-sm);
  padding: var(--spacing-sm);
  border-radius: var(--radius-small);
  background: var(--bg-2);
  font-size: 14px;
  line-height: 1.5;
  color: var(--text-primary);
}

.paragraph-history__confirm p {
  margin: 0;
}

.paragraph-history__confirm-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: flex-end;
  gap: var(--spacing-sm);
}
</style>
