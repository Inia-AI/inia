<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ChevronLeft, ChevronRight } from '@lucide/vue'

const {
  title,
  typeName,
  changeNumber = 0,
  changeCount = 0,
  changeVisited = true,
} = defineProps<{ title: string; typeName?: string | null; changeNumber?: number; changeCount?: number; changeVisited?: boolean }>()
const emit = defineEmits<{ close: []; stepChange: [by: number] }>()

const atFirst = computed(() => changeNumber <= 1)
const atLast = computed(() => changeVisited && changeNumber >= changeCount)
const step = (by: number, disabled: boolean) => {
  if (!disabled) {
    emit('stepChange', by)
  }
}

const { t } = useI18n()

const subtitle = computed(() => (typeName ? t('shared.inia.workingWith', { type: typeName }) : t('shared.inia.workingWithInia')))
</script>

<template>
  <div class="inia-bar">
    <button type="button" class="inia-bar__back focus-ring" :aria-label="t('shared.inia.backOf')" data-testid="inia-back" @click="emit('close')">
      <ChevronLeft class="inia-bar__back-icon" aria-hidden="true" />
      {{ t('shared.inia.back') }}
    </button>
    <div class="inia-bar__title">
      <h1 class="inia-bar__heading">{{ title }}</h1>
      <p class="inia-bar__subtitle">{{ subtitle }}</p>
    </div>
    <div v-if="changeCount > 0" class="inia-bar__stepper" data-testid="inia-change-stepper">
      <button
        type="button"
        class="inia-bar__step focus-ring"
        :aria-label="t('shared.inia.changes.previous')"
        :aria-disabled="atFirst || undefined"
        data-testid="inia-change-previous"
        @click="step(-1, atFirst)"
      >
        <ChevronLeft class="inia-bar__step-icon" aria-hidden="true" />
      </button>
      <span class="inia-bar__step-count" role="status" data-testid="inia-change-count">
        {{ t('shared.inia.changes.step', { number: changeNumber, count: changeCount }) }}
      </span>
      <button
        type="button"
        class="inia-bar__step focus-ring"
        :aria-label="t('shared.inia.changes.next')"
        :aria-disabled="atLast || undefined"
        data-testid="inia-change-next"
        @click="step(1, atLast)"
      >
        <ChevronRight class="inia-bar__step-icon" aria-hidden="true" />
      </button>
    </div>
  </div>
</template>

<style scoped>
.inia-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  min-width: 0;
}

.inia-bar__back {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 4px;
  height: 32px;
  padding: 0 10px 0 4px;
  border-radius: var(--radius-small);
  font-size: 13px;
  font-weight: 600;
  color: var(--text-secondary);
}

.inia-bar__back:hover {
  background: var(--bg-1);
  color: var(--text-primary);
}

.inia-bar__back-icon {
  width: 16px;
  height: 16px;
}

.inia-bar__stepper {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 2px;
  margin-left: auto;
  padding: 2px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  font-size: 13px;
  font-weight: 600;
  color: var(--text-primary);
}

.inia-bar__step {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 28px;
  height: 28px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.inia-bar__step:hover:not([aria-disabled='true']) {
  background: var(--bg-2);
  color: var(--text-primary);
}

.inia-bar__step[aria-disabled='true'] {
  opacity: 0.4;
  cursor: not-allowed;
}

.inia-bar__step-icon {
  width: 16px;
  height: 16px;
}

.inia-bar__step-count {
  padding: 0 4px;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.inia-bar__title {
  display: grid;
  min-width: 0;
  line-height: 1.25;
}

.inia-bar__heading {
  font-size: 16px;
  font-weight: 700;
  color: var(--text-primary);
  overflow-wrap: anywhere;
}

.inia-bar__subtitle {
  font-size: 13px;
  color: var(--text-secondary);
  overflow-wrap: anywhere;
}
</style>
