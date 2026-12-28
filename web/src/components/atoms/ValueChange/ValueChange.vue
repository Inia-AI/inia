<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { shortQuote } from '@/lib/iniaWorkspace'

const { was, now, wasUnknown = false, onlyNew = false, reason = null, stored = null } = defineProps<{
  was: string | null
  now: string | null
  /** The value before is not known, which is not the same as an empty cell. */
  wasUnknown?: boolean
  /** Everything around the value is new, so the empty side says nothing. */
  onlyNew?: boolean
  /** What changed where both values read the same. */
  reason?: string | null
  /** The stored numbers, where both values read the same and no reason is given. */
  stored?: { was: string; now: string } | null
}>()

const { t } = useI18n()
const unknown = computed(() => was === null && now === null)
const same = computed(() => !wasUnknown && was === now)
const before = computed(() => (was === null ? t('shared.inia.workbook.value.emptyShort') : shortQuote(was)))
const after = computed(() => (now === null ? t('shared.inia.workbook.value.emptyShort') : shortQuote(now)))
</script>

<template>
  <span class="value-change" data-testid="value-change">
    <template v-if="unknown">{{ t('shared.inia.workbook.value.newNotKnown') }}</template>
    <template v-else-if="same">
      <bdi class="value-change__now" :title="now ?? undefined">{{ after }}</bdi>
      <template v-if="reason">{{ ` (${reason})` }}</template>
      <template v-else-if="stored">
        {{ ' (' }}<bdi>{{ stored.was }}</bdi><span class="value-change__to" aria-hidden="true">→</span><span class="sr-only">{{ ` ${t('shared.inia.workbook.value.to')} ` }}</span><bdi>{{ stored.now }}</bdi>{{ ')' }}
      </template>
    </template>
    <template v-else>
      <template v-if="!onlyNew && !wasUnknown">
        <bdi :title="was ?? undefined">{{ before }}</bdi><span class="value-change__to" aria-hidden="true">→</span><span class="sr-only">{{ ` ${t('shared.inia.workbook.value.to')} ` }}</span>
      </template><bdi class="value-change__now" :title="now ?? undefined">{{ after }}</bdi>
    </template>
  </span>
</template>

<style scoped>
.value-change {
  color: var(--text-secondary);
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}

.value-change__to {
  margin-inline: 0.45em;
}

.value-change__now {
  color: var(--text-primary);
  font-weight: 700;
}
</style>
