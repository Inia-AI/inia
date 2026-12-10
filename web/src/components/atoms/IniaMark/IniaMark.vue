<script setup lang="ts">
import { Sparkles } from '@lucide/vue'

const { size = 'md', busy = false } = defineProps<{ size?: 'sm' | 'md'; busy?: boolean }>()
</script>

<template>
  <span class="inia-mark" :class="[`inia-mark--${size}`, { 'inia-mark--busy': busy }]" aria-hidden="true">
    <Sparkles class="inia-mark__icon" />
  </span>
</template>

<style scoped>
.inia-mark {
  display: inline-grid;
  place-items: center;
  flex: none;
  width: 28px;
  height: 28px;
  border-radius: 8px;
  background: var(--presence);
  color: var(--presence-ink);
}

.inia-mark__icon {
  width: 15px;
  height: 15px;
}

.inia-mark--sm {
  width: 20px;
  height: 20px;
  border-radius: 6px;
}

.inia-mark--sm .inia-mark__icon {
  width: 11px;
  height: 11px;
}
.inia-mark--busy {
  animation: inia-breathe 1.8s ease-in-out infinite;
}

@keyframes inia-breathe {
  0%,
  100% {
    box-shadow: 0 0 0 0 color-mix(in srgb, var(--presence) 0%, transparent);
  }

  50% {
    box-shadow: 0 0 0 5px color-mix(in srgb, var(--presence) 22%, transparent);
  }
}

@media (prefers-reduced-motion: reduce) {
  .inia-mark--busy {
    animation: none;
  }
}
</style>
