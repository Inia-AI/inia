import { browserCookies } from './cookies'

export type AnalyticsChoice = 'accepted' | 'rejected'

const CHOICE_COOKIE = 'analytics_consent'
const ONE_YEAR_SECONDS = 365 * 24 * 60 * 60

export function readAnalyticsChoice(): AnalyticsChoice | null {
  const value = browserCookies().find(([name]) => name === CHOICE_COOKIE)?.[1]
  return value === 'accepted' || value === 'rejected' ? value : null
}

export function saveAnalyticsChoice(choice: AnalyticsChoice) {
  const secure = window.location.protocol === 'https:' ? '; Secure' : ''
  document.cookie = `${CHOICE_COOKIE}=${choice}; Max-Age=${ONE_YEAR_SECONDS}; Path=/; SameSite=Lax${secure}`
}
