<script setup lang="ts">
const { size = 'md', busy = false } = defineProps<{
  size?: 'sm' | 'md'
  busy?: boolean
}>()
</script>

<template>
  <svg
    class="inia-mark"
    :class="[`inia-mark--${size}`, { 'inia-mark--busy': busy }]"
    viewBox="0 0 32 32"
    aria-hidden="true"
    focusable="false"
  >
    <rect class="inia-mark__tile" width="32" height="32" rx="8" />
    <rect
      class="inia-mark__letter"
      x="4.4"
      y="6.5"
      width="4.2"
      height="19"
      rx="0.6"
    />
    <path
      class="inia-mark__letter"
      d="M8.60,25.5 L16.30,6.5 H20.10 L27.80,25.5 H23.80 L18.20,11.68 L12.60,25.5 Z"
    />
    <rect
      class="inia-mark__dot"
      x="15.8"
      y="19.9"
      width="4.8"
      height="4.8"
      rx="1.3"
    />
  </svg>
</template>

<style scoped>
.inia-mark {
  display: block;
  flex: none;
  width: 28px;
  height: 28px;
}

.inia-mark--sm {
  width: 20px;
  height: 20px;
}

.inia-mark__tile {
  fill: var(--mark-tile);
}

.inia-mark__letter {
  fill: var(--mark-ink);
}

.inia-mark__dot {
  fill: var(--mark-dot);
}

.inia-mark--busy .inia-mark__dot {
  animation: inia-mark-wait 1.8s ease-in-out infinite;
}

@keyframes inia-mark-wait {
  0%,
  100% {
    opacity: 1;
  }

  50% {
    opacity: 0.22;
  }
}

@media (prefers-reduced-motion: reduce) {
  .inia-mark--busy .inia-mark__dot {
    animation: none;
    fill: color-mix(in srgb, var(--mark-dot) 45%, var(--mark-tile));
  }
}
</style>
