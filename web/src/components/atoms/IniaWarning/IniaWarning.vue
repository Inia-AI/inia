<script setup lang="ts">
import { AlertTriangle } from '@lucide/vue'

const { hiddenLabel = null } = defineProps<{ hiddenLabel?: string | null }>()
</script>

<template>
  <p class="inia-warning">
    <AlertTriangle class="inia-warning__icon" aria-hidden="true" />
    <span><span v-if="hiddenLabel" class="sr-only">{{ `${hiddenLabel} ` }}</span><slot /></span>
  </p>
</template>

<style scoped>
.inia-warning {
  display: flex;
  gap: 8px;
  margin: 0;
  padding: 8px 10px;
  border: 1px solid var(--accent-warning-border);
  border-radius: var(--radius-small);
  background: var(--accent-warning-light);
  color: var(--text-primary);
  overflow-wrap: anywhere;
}

.inia-warning__icon {
  flex: none;
  width: 15px;
  height: 15px;
  margin-top: 0.2em;
  color: var(--accent-warning);
}
</style>
