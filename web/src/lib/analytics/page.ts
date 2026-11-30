import type { RouteLocationNormalized } from 'vue-router'
import { APP_NAME } from '@/composables/useDocumentTitle'
import type { AnalyticsPage } from './googleAnalytics'

export function analyticsPage(route: RouteLocationNormalized, translate: (key: string) => string): AnalyticsPage {
  const pattern = route.matched.at(-1)?.path ?? '/'
  return {
    location: `${window.location.origin}${pattern}`,
    title: [route.meta.title ? translate(route.meta.title) : undefined, APP_NAME].filter(Boolean).join(' · '),
  }
}
