<script setup lang="ts">
import { computed, inject } from 'vue'
import { useI18n } from 'vue-i18n'
import IniaWarning from '@/components/atoms/IniaWarning/IniaWarning.vue'
import type { ReportProposalSet } from '@/api/reportConversation/schema'
import { INIA_REVIEW_KEY } from '@/lib/proposalSets'
import { headlineWarnings } from '@/lib/workbookChanges'

const { set, turnId } = defineProps<{ set: ReportProposalSet; turnId: string }>()

const { t } = useI18n()
const review = inject(INIA_REVIEW_KEY, null)

const lines = computed(() => {
  const onThisTurn = review?.entryOf(set.id)?.cardTurnId === turnId
  return onThisTurn && (set.state === 'open' || set.state === 'accepted') ? headlineWarnings(set) : []
})
</script>

<template>
  <ul v-if="lines.length" class="inia-headline" :aria-label="t('shared.inia.workbook.warnings.label')" data-testid="inia-headline-warnings">
    <li v-for="line in lines" :key="line">
      <IniaWarning :hidden-label="t('shared.inia.workbook.warnings.hidden')" data-testid="inia-headline-warning">{{ line }}</IniaWarning>
    </li>
  </ul>
</template>

<style scoped>
.inia-headline {
  display: grid;
  gap: 6px;
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 13px;
  line-height: 1.5;
}
</style>
