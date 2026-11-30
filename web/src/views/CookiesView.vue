<script setup lang="ts">
import { ref } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { Button } from '@/components/ui/button'
import { useAnalyticsConsent } from '@/composables/useAnalyticsConsent'
import type { AnalyticsChoice } from '@/lib/analytics/consent'
import useThemeStore from '@/store/theme'

const KEY = 'page.cookies'
const ESSENTIAL_USES = ['signedIn', 'preferences', 'draft', 'firewall', 'choice'] as const

useThemeStore()

const { measurementId, choice, choose } = useAnalyticsConsent()
const selected = ref<AnalyticsChoice>(choice.value ?? 'rejected')
const saved = ref(false)
const previousPage = (useRouter().options.history.state.back as string | null) ?? '/'
const analyticsCookies = [
  { name: '_ga', purpose: 'visitorPurpose' },
  { name: `_ga_${measurementId?.replace(/^G-/, '')}`, purpose: 'visitPurpose' },
]

const save = () => {
  choose(selected.value)
  saved.value = true
}
</script>

<template>
  <div class="legal-page">
    <article class="legal-page__text">
      <h1>{{ $t(`${KEY}.title`) }}</h1>
      <p>{{ $t(`${KEY}.intro`) }}</p>

      <section aria-labelledby="cookies-essential">
        <h2 id="cookies-essential">{{ $t(`${KEY}.essentialHeading`) }}</h2>
        <p>{{ $t(`${KEY}.essentialIntro`) }}</p>
        <ul>
          <li v-for="use in ESSENTIAL_USES" :key="use">{{ $t(`${KEY}.essentialUses.${use}`) }}</li>
        </ul>
        <p>{{ $t(`${KEY}.otherSites`) }}</p>
      </section>

      <section v-if="measurementId" aria-labelledby="cookies-analytics">
        <h2 id="cookies-analytics">{{ $t(`${KEY}.analyticsHeading`) }}</h2>
        <p>{{ $t(`${KEY}.analyticsIntro`) }}</p>
        <table>
          <caption>{{ $t(`${KEY}.tableCaption`) }}</caption>
          <thead>
            <tr>
              <th scope="col">{{ $t(`${KEY}.name`) }}</th>
              <th scope="col">{{ $t(`${KEY}.purpose`) }}</th>
              <th scope="col">{{ $t(`${KEY}.expires`) }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="cookie in analyticsCookies" :key="cookie.name">
              <th scope="row"><code>{{ cookie.name }}</code></th>
              <td>{{ $t(`${KEY}.${cookie.purpose}`) }}</td>
              <td>{{ $t(`${KEY}.twoYears`) }}</td>
            </tr>
          </tbody>
        </table>

        <form class="cookies-page__form" @submit.prevent="save">
          <fieldset>
            <legend>{{ $t(`${KEY}.question`) }}</legend>
            <label class="cookies-page__option">
              <input v-model="selected" type="radio" name="analytics-cookies" value="accepted" />
              {{ $t(`${KEY}.yes`) }}
            </label>
            <label class="cookies-page__option">
              <input v-model="selected" type="radio" name="analytics-cookies" value="rejected" />
              {{ $t(`${KEY}.no`) }}
            </label>
          </fieldset>
          <Button type="submit">{{ $t(`${KEY}.save`) }}</Button>
          <p role="status">
            <span v-if="saved" class="cookies-page__saved">
              {{ $t(`${KEY}.saved`) }}
              <RouterLink :to="previousPage">{{ $t(`${KEY}.goBack`) }}</RouterLink>
            </span>
          </p>
        </form>
      </section>
    </article>
  </div>
</template>

<style scoped>
caption {
  text-align: left;
  font-weight: 600;
  margin-bottom: var(--spacing-xs, 0.25rem);
}

tbody th {
  font-weight: 400;
}

fieldset {
  margin-bottom: var(--spacing-md, 1rem);
}

legend {
  font-weight: 600;
  margin-bottom: var(--spacing-sm, 0.5rem);
}

.cookies-page__option {
  display: flex;
  align-items: center;
  gap: var(--spacing-sm, 0.5rem);
  min-height: 2rem;
}

.cookies-page__option input {
  width: 1.125rem;
  height: 1.125rem;
  accent-color: var(--accent-primary, currentColor);
}

.cookies-page__saved a {
  display: block;
  margin-top: var(--spacing-xs, 0.25rem);
  font-weight: 400;
  text-decoration: underline;
}

.cookies-page__saved {
  display: block;
  margin-top: var(--spacing-md, 1rem);
  padding: var(--spacing-sm) var(--spacing-md);
  border: 1px solid var(--accent-info-border);
  border-radius: var(--radius-card);
  background: var(--accent-info-light);
  font-weight: 600;
}
</style>
