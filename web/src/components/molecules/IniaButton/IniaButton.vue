<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import IniaMark from '@/components/atoms/IniaMark/IniaMark.vue'
import { isApplePlatform } from '@/lib/iniaWorkspace'

const emit = defineEmits<{ open: [] }>()

const { t } = useI18n()

const isApple = isApplePlatform()
const shortcut = isApple ? t('shared.inia.shortcutApple') : t('shared.inia.shortcutOther')
const keyShortcut = isApple ? 'Meta+K' : 'Control+K'
const button = ref<HTMLButtonElement | null>(null)

defineExpose({ focus: () => button.value?.focus() })
</script>

<template>
  <button ref="button" type="button" class="inia-button focus-ring" :aria-keyshortcuts="keyShortcut" data-testid="inia-button" @click="emit('open')">
    <IniaMark />
    <span>{{ t('shared.inia.button') }}</span>
    <kbd class="inia-button__shortcut" aria-hidden="true">{{ shortcut }}</kbd>
  </button>
</template>

<style scoped>
.inia-button {
  position: fixed;
  right: max(24px, env(safe-area-inset-right, 0px));
  bottom: calc(max(24px, env(safe-area-inset-bottom, 0px)) + var(--corner-overlay-height, 0px));
  z-index: 30;
  display: inline-flex;
  align-items: center;
  gap: 10px;
  height: 44px;
  padding: 0 16px 0 8px;
  border-radius: 9999px;
  font-size: 15px;
  font-weight: 600;
  color: var(--primary-foreground);
  background: var(--primary);
  box-shadow: var(--shadow-panel);
  transition: background-color 0.15s ease-in-out;
}

.inia-button:hover {
  background: color-mix(in srgb, var(--primary) 88%, transparent);
}

.inia-button__shortcut {
  font: inherit;
  font-size: 12px;
  font-weight: 500;
}
</style>
