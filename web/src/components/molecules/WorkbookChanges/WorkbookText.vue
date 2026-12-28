<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { LONG_TEXT } from '@/lib/workbookStory'

const { text } = defineProps<{ text: string }>()

const { t } = useI18n()
const open = ref(false)
const long = computed(() => text.length > LONG_TEXT * 2)
</script>

<template>
  <span class="workbook-text">
    <bdi class="workbook-text__value" :class="{ 'workbook-text__value--short': long && !open }">{{ text }}</bdi>
    <button v-if="long" type="button" class="workbook-text__more focus-ring" :aria-expanded="open" data-testid="workbook-text-more" @click="open = !open">
      {{ t(`shared.inia.workbook.value.${open ? 'readLess' : 'readAll'}`) }}
    </button>
  </span>
</template>

<style scoped>
.workbook-text {
  display: inline;
  overflow-wrap: anywhere;
}

.workbook-text__value--short {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  line-clamp: 2;
}

.workbook-text__more {
  display: block;
  margin-top: 2px;
  border-radius: var(--radius-small);
  color: var(--text-primary);
  font-size: 12.5px;
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}
</style>
