<script setup lang="ts">
import { nextTick, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { Button } from '@/components/ui/button'
import { useAnalyticsConsent } from '@/composables/useAnalyticsConsent'
import type { AnalyticsChoice } from '@/lib/analytics/consent'
import { COOKIES_PATH } from '@/lib/routes'

const KEY = 'shared.cookieBanner'

const { measurementId, choice, choose } = useAnalyticsConsent()
const answered = ref(false)
const hidden = ref(false)
const confirmation = ref<HTMLElement>()

const answer = async (next: AnalyticsChoice) => {
  choose(next)
  answered.value = true
  await nextTick()
  confirmation.value?.focus()
}

const hide = () => {
  hidden.value = true
  const main = document.querySelector<HTMLElement>('main')
  if (main) {
    main.tabIndex = -1
    main.focus()
  }
}
</script>

<template>
  <div
    v-if="measurementId && !hidden && (answered || choice === null)"
    class="cookie-banner"
    role="region"
    :aria-label="$t(`${KEY}.heading`)"
    data-testid="cookie-banner"
  >
    <div v-if="answered" ref="confirmation" role="alert" tabindex="-1" class="cookie-banner__content" data-testid="cookie-banner-confirmation">
      <i18n-t :keypath="`${KEY}.${choice}`" tag="p" scope="global">
        <template #settings>
          <RouterLink :to="COOKIES_PATH">{{ $t(`${KEY}.changeSettings`) }}</RouterLink>
        </template>
      </i18n-t>
      <div class="cookie-banner__actions">
        <Button @click="hide">{{ $t(`${KEY}.hide`) }}</Button>
      </div>
    </div>
    <div v-else class="cookie-banner__content">
      <h2 class="cookie-banner__heading">{{ $t(`${KEY}.heading`) }}</h2>
      <p>{{ $t(`${KEY}.essential`) }}</p>
      <p>{{ $t(`${KEY}.analytics`) }}</p>
      <div class="cookie-banner__actions">
        <Button wrap @click="answer('accepted')">{{ $t(`${KEY}.accept`) }}</Button>
        <Button wrap @click="answer('rejected')">{{ $t(`${KEY}.reject`) }}</Button>
        <RouterLink :to="COOKIES_PATH">{{ $t(`${KEY}.view`) }}</RouterLink>
      </div>
    </div>
  </div>
</template>

<style scoped>
.cookie-banner {
  flex-shrink: 0;
  padding: var(--spacing-md) var(--spacing-lg);
  border-bottom: 1px solid var(--stroke);
  background: var(--bg-1);
  color: var(--text-primary);
}

.cookie-banner__content {
  max-width: 60rem;
  margin: 0 auto;
  font-size: 0.875rem;
  outline: none;
}

.cookie-banner__heading {
  margin-bottom: var(--spacing-sm);
  font-size: 1rem;
  font-weight: 600;
}

.cookie-banner__content p {
  margin-bottom: var(--spacing-sm);
}

.cookie-banner__actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--spacing-sm) var(--spacing-md);
  margin-top: var(--spacing-md);
}

.cookie-banner a {
  color: var(--text-primary);
  text-decoration: underline;
}
</style>
