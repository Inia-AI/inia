import { readAnalyticsChoice } from './consent'
import { browserCookies } from './cookies'

const MEASUREMENT_ID_META = 'meta[name="google-analytics-id"]'
const TAG_SCRIPT = 'https://www.googletagmanager.com/gtag/js'
const GOOGLE_ANALYTICS_COOKIE = /^_ga(_|$)/

type Gtag = (...command: unknown[]) => void

declare global {
  interface Window {
    dataLayer?: unknown[]
    gtag?: Gtag
    [disable: `ga-disable-${string}`]: boolean | undefined
  }
}

export interface AnalyticsPage {
  location: string
  title: string
}

let page: AnalyticsPage = { location: `${window.location.origin}/`, title: document.title }

const pageParameters = () => ({ page_location: page.location, page_title: page.title })

const tagSettings = () => ({ send_page_view: false, allow_google_signals: false, allow_ad_personalization_signals: false, ...pageParameters() })

export function googleAnalyticsId(): string | null {
  return document.querySelector<HTMLMetaElement>(MEASUREMENT_ID_META)?.content || null
}

export function startGoogleAnalytics(id: string) {
  window[`ga-disable-${id}`] = false
  if (window.gtag) {
    window.gtag('consent', 'update', { analytics_storage: 'granted' })
    window.gtag('event', 'page_view', pageParameters())
    return
  }

  const dataLayer = (window.dataLayer ??= [])
  const gtag: Gtag = function () {
    // gtag.js runs only data layer entries that are an arguments object, so a rest parameter would not do.
    // eslint-disable-next-line prefer-rest-params
    dataLayer.push(arguments)
  }
  window.gtag = gtag
  gtag('consent', 'default', { ad_storage: 'denied', ad_user_data: 'denied', ad_personalization: 'denied', analytics_storage: 'granted' })
  // The tag configures itself at the js command and then ignores the config command's settings. Without them set
  // first, it sends a page view of its own with the browser's address, query included.
  gtag('set', tagSettings())
  gtag('js', new Date())
  gtag('config', id, tagSettings())
  gtag('event', 'page_view', pageParameters())

  const script = document.createElement('script')
  script.async = true
  script.src = `${TAG_SCRIPT}?id=${encodeURIComponent(id)}`
  document.head.append(script)
}

export function stopGoogleAnalytics(id: string) {
  window[`ga-disable-${id}`] = true
  window.gtag?.('consent', 'update', { analytics_storage: 'denied' })
  deleteGoogleAnalyticsCookies()
}

export function startGoogleAnalyticsIfAccepted() {
  const id = googleAnalyticsId()
  if (id && readAnalyticsChoice() === 'accepted') {
    startGoogleAnalytics(id)
  }
}

export function measurePage(next: AnalyticsPage) {
  page = next
  if (window.gtag) {
    window.gtag('set', pageParameters())
    window.gtag('event', 'page_view', pageParameters())
  }
}

export function trackEvent(name: string, parameters: Record<string, string> = {}) {
  window.gtag?.('event', name, { ...pageParameters(), ...parameters })
}

function deleteGoogleAnalyticsCookies() {
  const names = browserCookies()
    .map(([name]) => name)
    .filter(name => GOOGLE_ANALYTICS_COOKIE.test(name))
  const labels = window.location.hostname.split('.')
  const parentDomains = labels.slice(0, -1).map((_, index) => labels.slice(index).join('.'))
  for (const name of names) {
    document.cookie = `${name}=; Max-Age=0; Path=/`
    for (const domain of parentDomains) {
      document.cookie = `${name}=; Max-Age=0; Path=/; Domain=${domain}`
    }
  }
}
