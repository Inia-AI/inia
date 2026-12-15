<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ChevronLeft, ChevronRight } from '@lucide/vue'
import type { ChangeStep } from '@/lib/proposalSets'

const { step, announce = false, testIdPrefix } = defineProps<{ step: ChangeStep; announce?: boolean; testIdPrefix: string }>()
const emit = defineEmits<{ step: [by: number] }>()

const { t } = useI18n()

const atFirst = computed(() => step.number <= 1)
const atLast = computed(() => step.visited && step.number >= step.count)
const move = (by: number, disabled: boolean) => {
  if (!disabled) {
    emit('step', by)
  }
}
</script>

<template>
  <div class="change-stepper" :data-testid="`${testIdPrefix}-stepper`">
    <button
      type="button"
      class="change-stepper__button focus-ring"
      :aria-label="t('shared.inia.changes.previous')"
      :aria-disabled="atFirst || undefined"
      :data-testid="`${testIdPrefix}-previous`"
      @click="move(-1, atFirst)"
    >
      <ChevronLeft class="change-stepper__icon" aria-hidden="true" />
    </button>
    <span class="change-stepper__count" :role="announce ? 'status' : undefined" :data-testid="`${testIdPrefix}-count`">
      {{ t('shared.inia.changes.step', { number: step.number, count: step.count }) }}
    </span>
    <button
      type="button"
      class="change-stepper__button focus-ring"
      :aria-label="t('shared.inia.changes.next')"
      :aria-disabled="atLast || undefined"
      :data-testid="`${testIdPrefix}-next`"
      @click="move(1, atLast)"
    >
      <ChevronRight class="change-stepper__icon" aria-hidden="true" />
    </button>
  </div>
</template>

<style scoped>
.change-stepper {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 2px;
  padding: 2px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  font-size: 13px;
  font-weight: 600;
  color: var(--text-primary);
}

.change-stepper__button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 26px;
  height: 26px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.change-stepper__button:hover:not([aria-disabled='true']) {
  background: var(--bg-2);
  color: var(--text-primary);
}

.change-stepper__button[aria-disabled='true'] {
  opacity: 0.4;
  cursor: not-allowed;
}

.change-stepper__icon {
  width: 16px;
  height: 16px;
}

.change-stepper__icon:dir(rtl) {
  transform: scaleX(-1);
}

.change-stepper__count {
  padding: 0 4px;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
</style>
