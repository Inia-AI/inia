<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import API from '@/api'
import { extractApiErrorMessage } from '@/api/base/errors'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import IniaLoader from '@/components/atoms/IniaLoader/IniaLoader.vue'
import { formatLongDate } from '@/lib/utils'
import { formatCurrencyToCents } from '@/utils/tokenUsageFormatting'

const AMOUNT = /^\d+(\.\d{1,2})?$/

const { t: $t } = useI18n()
const { data: spend, isLoading, isError } = API.IniaSpend.useGetIniaSpend()
const { mutateAsync: setMonthlyCap, isPending: saving } = API.IniaSpend.useSetMonthlyCap()

const capInput = ref('')
const errorMessage = ref('')
const statusMessage = ref('')

watch(
  () => spend.value?.monthlyCapUsd,
  cap => {
    capInput.value = cap === null || cap === undefined ? '' : cap.toFixed(2)
  },
  { immediate: true },
)

const lastChanged = computed(() => {
  const value = spend.value
  if (!value?.monthlyCapSetBy || !value.monthlyCapSetAt) return ''
  return $t('page.tokenUsage.iniaSpend.lastChanged', { name: value.monthlyCapSetBy, date: formatLongDate(value.monthlyCapSetAt) })
})

function focusField() {
  document.getElementById('inia-monthly-cap')?.focus()
}

async function save() {
  errorMessage.value = ''
  statusMessage.value = ''
  const typed = capInput.value.trim()
  if (typed !== '' && !AMOUNT.test(typed)) {
    errorMessage.value = $t('page.tokenUsage.iniaSpend.notAnAmount')
    focusField()
    return
  }

  try {
    const saved = await setMonthlyCap({ monthlyCapUsd: typed === '' ? null : Number(typed) })
    statusMessage.value = saved.monthlyCapUsd === null
      ? $t('page.tokenUsage.iniaSpend.cleared')
      : $t('page.tokenUsage.iniaSpend.saved', { cap: formatCurrencyToCents(saved.monthlyCapUsd) })
  } catch (error) {
    errorMessage.value = extractApiErrorMessage(error, $t('page.tokenUsage.iniaSpend.saveFailed'))
    focusField()
  }
}
</script>

<template>
  <section class="inia-spend" aria-labelledby="inia-spend-title">
    <h2 id="inia-spend-title" class="inia-spend-title">{{ $t('page.tokenUsage.iniaSpend.title') }}</h2>
    <p class="inia-spend-explanation">{{ $t('page.tokenUsage.iniaSpend.explanation') }}</p>

    <IniaLoader v-if="isLoading" />
    <p v-else-if="isError || !spend" class="inia-spend-error">{{ $t('page.tokenUsage.iniaSpend.loadFailed') }}</p>
    <template v-else>
      <dl class="inia-spend-figures">
        <div>
          <dt>{{ $t('page.tokenUsage.iniaSpend.spentThisMonth') }}</dt>
          <dd data-testid="inia-month-spent">{{ formatCurrencyToCents(spend.monthSpentUsd) }}</dd>
        </div>
        <div>
          <dt>{{ $t('page.tokenUsage.iniaSpend.monthlyCap') }}</dt>
          <dd data-testid="inia-monthly-cap">
            {{ spend.monthlyCapUsd === null ? $t('page.tokenUsage.iniaSpend.noMonthlyCap') : formatCurrencyToCents(spend.monthlyCapUsd) }}
          </dd>
        </div>
        <div>
          <dt>{{ $t('page.tokenUsage.iniaSpend.dailyCap') }}</dt>
          <dd>{{ formatCurrencyToCents(spend.dailyCapUsd) }}</dd>
        </div>
      </dl>
      <p v-if="lastChanged" class="inia-spend-changed">{{ lastChanged }}</p>

      <form class="inia-spend-form" novalidate @submit.prevent="save">
        <Label for="inia-monthly-cap">{{ $t('page.tokenUsage.iniaSpend.capField') }}</Label>
        <p id="inia-monthly-cap-hint" class="inia-spend-hint">{{ $t('page.tokenUsage.iniaSpend.capHint') }}</p>
        <div class="inia-spend-row">
          <Input
            id="inia-monthly-cap"
            v-model="capInput"
            inputmode="decimal"
            autocomplete="off"
            class="inia-spend-input"
            :aria-invalid="errorMessage ? 'true' : undefined"
            :aria-describedby="errorMessage ? 'inia-monthly-cap-hint inia-monthly-cap-error' : 'inia-monthly-cap-hint'"
          />
          <Button type="submit" wrap :disabled="saving">
            {{ saving ? $t('page.tokenUsage.iniaSpend.saving') : $t('page.tokenUsage.iniaSpend.save') }}
          </Button>
        </div>
      </form>
    </template>

    <p id="inia-monthly-cap-error" role="alert" class="inia-spend-error">{{ errorMessage }}</p>
    <p role="status" class="inia-spend-status">{{ statusMessage }}</p>
  </section>
</template>

<style scoped>
.inia-spend {
  background: var(--bg-1);
  border: 1px solid var(--stroke);
  border-radius: var(--radius-card);
  padding: var(--spacing-lg, 1.5rem);
  margin-bottom: var(--spacing-xl, 2rem);
  min-width: 0;
}

.inia-spend-title {
  font-size: 1.125rem;
  font-weight: 600;
  color: var(--text-primary);
  margin-bottom: var(--spacing-xs, 0.25rem);
}

.inia-spend-explanation,
.inia-spend-hint,
.inia-spend-changed {
  color: var(--text-secondary);
  font-size: 0.875rem;
}

.inia-spend-figures {
  display: flex;
  flex-wrap: wrap;
  gap: var(--spacing-md, 1rem) var(--spacing-xl, 2rem);
  margin: var(--spacing-md, 1rem) 0;
}

.inia-spend-figures dt {
  color: var(--text-secondary);
  font-size: 0.8125rem;
}

.inia-spend-figures dd {
  color: var(--text-primary);
  font-size: 1.25rem;
  font-weight: 600;
}

.inia-spend-form {
  margin-top: var(--spacing-md, 1rem);
}

.inia-spend-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--spacing-sm, 0.5rem);
  margin-top: var(--spacing-xs, 0.25rem);
}

.inia-spend-input {
  flex: 1 1 10rem;
  max-width: 16rem;
}

.inia-spend-error:empty,
.inia-spend-status:empty {
  margin: 0;
}

.inia-spend-error {
  color: var(--accent-error);
  font-size: 0.875rem;
  margin-top: var(--spacing-sm, 0.5rem);
}

.inia-spend-status {
  color: var(--accent-success);
  font-size: 0.875rem;
  margin-top: var(--spacing-sm, 0.5rem);
}
</style>
