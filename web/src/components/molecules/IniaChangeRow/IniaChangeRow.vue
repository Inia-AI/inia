<script setup lang="ts">
import { computed, useTemplateRef } from 'vue'
import { ChevronRight } from '@lucide/vue'

const { opensDialog = false, open = false, controls } = defineProps<{
  name: string
  fullName?: string | null
  /** What pressing the line does, for a reader who cannot see the arrow. */
  action: string
  opensDialog?: boolean
  open?: boolean
  controls?: string
}>()
const emit = defineEmits<{ press: [] }>()

const button = useTemplateRef<HTMLButtonElement>('button')
const turned = computed(() => open && !opensDialog)
defineExpose({ focus: () => button.value?.focus() })
</script>

<template>
  <button
    ref="button"
    type="button"
    class="change-row focus-ring focus-ring--inset"
    :aria-haspopup="opensDialog ? 'dialog' : undefined"
    :aria-expanded="open"
    :aria-controls="open ? controls : undefined"
    data-testid="inia-change-row"
    @click="emit('press')"
  >
    <span class="change-row__text">
      <span class="change-row__name" dir="auto" :title="fullName ?? undefined" data-testid="inia-change-row-name"><slot name="before" />{{ name }}</span>
      {{ ' ' }}<span class="change-row__value"><slot /></span>
    </span>
    <span class="sr-only">. {{ action }}</span>
    <ChevronRight class="change-row__chevron" :class="{ 'change-row__chevron--open': turned }" aria-hidden="true" />
  </button>
</template>

<style scoped>
.change-row {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  min-width: 0;
  min-height: 40px;
  padding: 9px 8px 9px 12px;
  border-radius: inherit;
  background: var(--bg-1);
  color: var(--text-primary);
  font-size: 13.5px;
  line-height: 1.4;
  text-align: start;
}

.change-row:hover {
  background: var(--bg-0);
}

.change-row__text {
  display: flex;
  flex: 1;
  flex-wrap: wrap;
  align-items: baseline;
  justify-content: space-between;
  gap: 1px 12px;
  min-width: 0;
}

.change-row__name {
  min-width: 0;
  overflow-wrap: anywhere;
}

.change-row__value {
  max-width: 100%;
  margin-inline-start: auto;
  text-align: end;
}

.change-row__chevron {
  flex: none;
  width: 15px;
  height: 15px;
  color: var(--text-secondary);
  transition: transform 0.15s ease;
}

.change-row__chevron:dir(rtl) {
  transform: scaleX(-1);
}

.change-row__chevron.change-row__chevron--open {
  transform: rotate(90deg);
}

@media (prefers-reduced-motion: reduce) {
  .change-row__chevron {
    transition: none;
  }
}
</style>
