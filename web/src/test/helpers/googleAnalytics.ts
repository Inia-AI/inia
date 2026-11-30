export const MEASUREMENT_ID = 'G-ABC123DEF4'

export const nameMeasurementId = () => {
  document.head.innerHTML = `<meta name="google-analytics-id" content="${MEASUREMENT_ID}">`
}

export const tagScripts = () =>
  [...document.head.querySelectorAll('script')].filter(script => script.src.startsWith('https://www.googletagmanager.com/'))

export const analyticsCommands = () => (window.dataLayer ?? []).map(entry => Array.from(entry as ArrayLike<unknown>))

export const analyticsEvents = (name?: string) =>
  analyticsCommands().filter(command => command[0] === 'event' && (name === undefined || command[1] === name))

export const cookieNames = () => document.cookie.split('; ').filter(Boolean).map(entry => entry.split('=')[0])

export function resetAnalytics() {
  document.head.innerHTML = ''
  delete window.dataLayer
  delete window.gtag
  delete window[`ga-disable-${MEASUREMENT_ID}`]
  for (const name of cookieNames()) {
    document.cookie = `${name}=; Max-Age=0; Path=/`
  }
}
