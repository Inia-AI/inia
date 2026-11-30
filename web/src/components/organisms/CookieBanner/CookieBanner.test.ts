import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import { nameMeasurementId, resetAnalytics, tagScripts } from '@/test/helpers/googleAnalytics'
import CookieBanner from './CookieBanner.vue'

let wrapper: VueWrapper | undefined

const mountBanner = async ({ measured = true, choice }: { measured?: boolean; choice?: string } = {}) => {
  if (measured) {
    nameMeasurementId()
  }
  if (choice) {
    document.cookie = `analytics_consent=${choice}; Path=/`
  }
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:any(.*)*', component: { template: '<div/>' } }] })
  await router.push('/')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN } })
  document.body.innerHTML = '<main id="page"></main>'
  wrapper = mount(CookieBanner, { global: { plugins: [router, i18n] }, attachTo: document.body })
  return wrapper
}

const button = (name: string) => wrapper!.findAll('button').find(found => found.text() === name)!

const reset = () => {
  wrapper?.unmount()
  wrapper = undefined
  document.body.innerHTML = ''
  resetAnalytics()
}

beforeEach(reset)
afterEach(reset)

describe('CookieBanner', () => {
  it('shows nothing on a deployment that measures nothing', async () => {
    await mountBanner({ measured: false })

    expect(wrapper!.html()).toBe('<!--v-if-->')
  })

  it.each(['accepted', 'rejected'])('shows nothing once the visitor has %s analytics cookies', async choice => {
    await mountBanner({ choice })

    expect(wrapper!.find('[data-testid="cookie-banner"]').exists()).toBe(false)
  })

  it('asks a new visitor, in a named region, with Accept and Reject alike and a way to the cookies page', async () => {
    await mountBanner()

    const banner = wrapper!.get('[data-testid="cookie-banner"]')
    expect(banner.attributes('role')).toBe('region')
    expect(banner.attributes('aria-label')).toBe('Cookies on Inia AI')
    expect(banner.get('h2').text()).toBe('Cookies on Inia AI')
    expect(banner.findAll('p').map(paragraph => paragraph.text())).toEqual([
      'We use some essential cookies to make this app work.',
      "We'd also like to use Google Analytics cookies so we can see how people use the app and make it better.",
    ])
    expect(button('Accept analytics cookies').classes()).toEqual(button('Reject analytics cookies').classes())
    expect(banner.get('a').text()).toBe('View cookies')
    expect(banner.get('a').attributes('href')).toBe('/cookies')
  })

  it('loads nothing from Google before the visitor answers', async () => {
    await mountBanner()

    expect(tagScripts()).toEqual([])
    expect(window.dataLayer).toBeUndefined()
  })

  it('starts Google Analytics on Accept, remembers it, and confirms with focus on the message', async () => {
    await mountBanner()

    await button('Accept analytics cookies').trigger('click')

    expect(document.cookie).toContain('analytics_consent=accepted')
    expect(tagScripts()).toHaveLength(1)
    const confirmation = wrapper!.get('[data-testid="cookie-banner-confirmation"]')
    expect(confirmation.text()).toContain("You've accepted analytics cookies. You can change your cookie settings at any time.")
    expect(confirmation.get('a').attributes('href')).toBe('/cookies')
    expect(confirmation.attributes('role')).toBe('alert')
    expect(document.activeElement).toBe(confirmation.element)
  })

  it('loads nothing on Reject, remembers it, and confirms', async () => {
    await mountBanner()

    await button('Reject analytics cookies').trigger('click')

    expect(document.cookie).toContain('analytics_consent=rejected')
    expect(tagScripts()).toEqual([])
    expect(wrapper!.get('[data-testid="cookie-banner-confirmation"]').text()).toContain("You've rejected analytics cookies.")
  })

  it('goes away on Hide and gives focus to the page', async () => {
    await mountBanner()
    await button('Reject analytics cookies').trigger('click')

    await button('Hide cookie message').trigger('click')

    expect(wrapper!.find('[data-testid="cookie-banner"]').exists()).toBe(false)
    expect(document.activeElement?.id).toBe('page')
  })
})
