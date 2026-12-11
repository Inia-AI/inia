<script setup lang="ts">
import { onMounted, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowLeft } from '@lucide/vue'
import type { ReportConversationSummary } from '@/api/reportConversation/schema'
import { formatLongDateTime } from '@/lib/utils'

const { conversations, openId } = defineProps<{ conversations: ReportConversationSummary[]; openId: string | null }>()
const emit = defineEmits<{ back: []; open: [conversationId: string] }>()

const { t } = useI18n()
const headingId = useId()
const heading = ref<HTMLElement | null>(null)

onMounted(() => heading.value?.focus())
</script>

<template>
  <section class="inia-conversations" :aria-labelledby="headingId" data-testid="inia-conversations">
    <button type="button" class="inia-conversations__back focus-ring" data-testid="inia-conversations-back" @click="emit('back')">
      <ArrowLeft class="inia-conversations__back-icon" aria-hidden="true" />
      {{ t('shared.inia.conversations.back') }}
    </button>
    <h3 :id="headingId" ref="heading" tabindex="-1" class="inia-conversations__title">{{ t('shared.inia.conversations.title') }}</h3>
    <p class="inia-conversations__note">{{ t('shared.inia.conversations.yoursOnly') }}</p>
    <ul class="inia-conversations__list">
      <li v-for="conversation in conversations" :key="conversation.id">
        <button
          type="button"
          class="inia-conversations__item focus-ring"
          :class="{ 'inia-conversations__item--open': conversation.id === openId }"
          :aria-current="conversation.id === openId ? 'true' : undefined"
          data-testid="inia-conversation-item"
          @click="emit('open', conversation.id)"
        >
          <span class="inia-conversations__first">{{ conversation.firstMessage ?? t('shared.inia.conversations.empty') }}</span>
          <span class="inia-conversations__meta">
            {{ t('shared.inia.conversations.started', { date: formatLongDateTime(conversation.startedAt) }) }} ·
            {{ t('shared.inia.conversations.messages', { count: conversation.messageCount }, conversation.messageCount) }}
            <template v-if="conversation.answering"> · {{ t('shared.inia.conversations.answering') }}</template>
            <template v-if="conversation.id === openId"> · {{ t('shared.inia.conversations.open') }}</template>
          </span>
        </button>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.inia-conversations {
  display: grid;
  gap: 12px;
}

.inia-conversations__back {
  display: inline-flex;
  align-items: center;
  justify-self: start;
  gap: 6px;
  min-height: 32px;
  padding: 0 8px 0 4px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
  font-size: 13px;
  font-weight: 600;
}

.inia-conversations__back:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.inia-conversations__back-icon {
  width: 16px;
  height: 16px;
}

.inia-conversations__title {
  font-size: 16px;
  font-weight: 600;
  line-height: 1.3;
}

.inia-conversations__title:focus {
  outline: none;
}

.inia-conversations__note {
  color: var(--text-secondary);
  font-size: 13px;
}

.inia-conversations__list {
  display: grid;
  gap: 8px;
}

.inia-conversations__item {
  display: grid;
  gap: 4px;
  width: 100%;
  padding: 10px 12px;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
  background: var(--bg-1);
  color: var(--text-primary);
  text-align: left;
}

.inia-conversations__item:hover {
  border-color: color-mix(in srgb, var(--presence) 55%, var(--stroke));
  background: var(--bg-2);
}

.inia-conversations__item--open {
  border-color: var(--presence);
}

.inia-conversations__first {
  display: -webkit-box;
  overflow: hidden;
  font-size: 13.5px;
  line-height: 1.45;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}

.inia-conversations__meta {
  color: var(--text-secondary);
  font-size: 12px;
}
</style>
