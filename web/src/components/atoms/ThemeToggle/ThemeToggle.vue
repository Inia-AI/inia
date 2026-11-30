<script setup lang="ts">
import { Moon, Sun } from '@lucide/vue'
import { computed } from 'vue'

import useThemeStore from '@/store/theme'

const themeStore = useThemeStore()
const isDark = computed(() => themeStore.theme === 'dark')
</script>

<template>
  <button
    type="button"
    role="switch"
    class="pill-switch"
    :class="{ 'is-dark': isDark }"
    :aria-checked="isDark"
    aria-label="Dark mode"
    @click="themeStore.toggleTheme()"
  >
    <Sun class="track-icon track-icon--sun" :size="12" aria-hidden="true" />
    <Moon class="track-icon track-icon--moon" :size="12" aria-hidden="true" />
    <span class="thumb" aria-hidden="true">
      <Moon v-if="isDark" :size="12" />
      <Sun v-else :size="12" />
    </span>
  </button>
</template>

<style scoped>
.pill-switch {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: space-between;
  width: 52px;
  height: 28px;
  padding: 0 7px;
  border: 1px solid var(--nav-stroke);
  border-radius: 999px;
  background: var(--nav-active);
  cursor: pointer;
}

.pill-switch:hover {
  border-color: var(--nav-ink-muted);
}

.pill-switch:focus-visible {
  outline: 2px solid var(--nav-ink);
  outline-offset: 2px;
}

.track-icon {
  color: var(--nav-ink-muted);
}

.thumb {
  position: absolute;
  top: 2px;
  left: 2px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 22px;
  height: 22px;
  border-radius: 50%;
  color: var(--nav-bg);
  background: var(--nav-ink);
  box-shadow: var(--shadow-brand);
}

.is-dark .thumb {
  transform: translateX(24px);
}

@media (prefers-reduced-motion: no-preference) {
  .thumb {
    transition: transform 0.2s cubic-bezier(0.25, 0, 0.3, 1);
  }
}

@media (pointer: coarse) {
  .pill-switch::after {
    content: '';
    position: absolute;
    inset: -9px -2px;
  }
}
</style>
