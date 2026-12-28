<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { CHANGE_VIEWS, type ChangeView } from '@/lib/proposalChanges'

const view = defineModel<ChangeView>({ required: true })

const { t } = useI18n()
</script>

<template>
  <div class="view-switch" role="group" :aria-label="t('shared.inia.changes.view.label')" data-testid="inia-change-views">
    <button
      v-for="option in CHANGE_VIEWS"
      :key="option"
      type="button"
      class="view-switch__option focus-ring"
      :aria-pressed="view === option"
      :data-testid="`inia-change-view-${option}`"
      @click="view = option"
    >
      {{ t(`shared.inia.changes.view.${option}`) }}
    </button>
  </div>
</template>

<style scoped>
.view-switch {
  display: inline-flex;
  flex: none;
  align-items: center;
  height: 34px;
  padding: 3px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  font-size: 13px;
}

.view-switch__option {
  height: 100%;
  padding: 0 10px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.view-switch__option:hover {
  color: var(--text-primary);
}

.view-switch__option[aria-pressed='true'] {
  background: var(--bg-2);
  color: var(--text-primary);
  font-weight: 600;
}
</style>
