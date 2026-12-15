<template>
  <div class="page-view">
    <h1 class="page-title">{{ $t('page.health.title') }}</h1>
    <p v-if="isLoading" class="text-muted-foreground" role="status">{{ $t('page.health.checking') }}</p>
    <p v-else-if="refusal" class="health-refusal">{{ $t(refusal) }}</p>
    <p v-else-if="error" class="text-error font-bold" role="alert">{{ $t('page.health.unreachable') }}</p>
    <template v-else-if="data">
      <p class="health-overall" data-testid="overall-status">
        {{ $t('page.health.overall') }}
        <strong :class="toneOf(data.status)">{{ data.status }}</strong>
      </p>
      <div class="card-panel">
        <table class="data-table health-checks">
          <caption class="sr-only">{{ $t('page.health.checksCaption') }}</caption>
          <thead>
            <tr>
              <th scope="col">{{ $t('page.health.check') }}</th>
              <th scope="col">{{ $t('page.health.status') }}</th>
              <th scope="col">{{ $t('page.health.details') }}</th>
              <th scope="col">{{ $t('page.health.error') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="check in data.checks" :key="check.name">
              <th scope="row">{{ check.name }}</th>
              <td :class="toneOf(check.status)">{{ check.status }}</td>
              <td>{{ check.description ?? '' }}</td>
              <td>{{ check.error ?? '' }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import API from '@/api'

const TONES: Record<string, string> = {
  Healthy: 'text-success',
  Degraded: 'text-warning',
  Unhealthy: 'text-error',
}

const REFUSALS: Record<number, string> = {
  401: 'page.health.signedOut',
  403: 'page.health.forbidden',
}

const { isLoading, data, error } = API.Health.useSystemHealth()

const refusal = computed(() => {
  const status = (error.value as { response?: { status?: number } } | null)?.response?.status
  return status === undefined ? undefined : REFUSALS[status]
})

const toneOf = (status: string) => TONES[status] ?? ''
</script>

<style scoped>
.health-overall {
  margin-bottom: var(--spacing-md);
}

.health-refusal {
  color: var(--text-secondary);
}

.health-checks tbody th {
  font-size: inherit;
  text-transform: none;
  letter-spacing: normal;
  color: inherit;
  font-weight: 600;
  padding: 8px;
}
</style>
