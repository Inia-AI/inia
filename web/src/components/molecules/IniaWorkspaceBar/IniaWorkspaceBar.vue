<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ChevronLeft } from '@lucide/vue'
import ChangeStepper from '@/components/atoms/ChangeStepper/ChangeStepper.vue'
import type { ChangeStep } from '@/lib/proposalSets'

const { title, typeName, changeStep = null } = defineProps<{ title: string; typeName?: string | null; changeStep?: ChangeStep | null }>()
const emit = defineEmits<{ close: []; stepChange: [by: number] }>()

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
    <ChangeStepper v-if="changeStep" class="inia-bar__stepper" :step="changeStep" announce test-id-prefix="inia-change" @step="emit('stepChange', $event)" />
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
  margin-inline-start: auto;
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
