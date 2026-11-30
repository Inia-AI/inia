import { readonly, ref } from 'vue'
import { readAnalyticsChoice, saveAnalyticsChoice, type AnalyticsChoice } from '@/lib/analytics/consent'
import { googleAnalyticsId, startGoogleAnalytics, stopGoogleAnalytics } from '@/lib/analytics/googleAnalytics'

const choice = ref<AnalyticsChoice | null>(null)

export function useAnalyticsConsent() {
  const measurementId = googleAnalyticsId()
  choice.value = readAnalyticsChoice()

  const choose = (next: AnalyticsChoice) => {
    saveAnalyticsChoice(next)
    choice.value = next
    if (!measurementId) {
      return
    }
    if (next === 'accepted') {
      startGoogleAnalytics(measurementId)
    } else {
      stopGoogleAnalytics(measurementId)
    }
  }

  return { measurementId, choice: readonly(choice), choose }
}
