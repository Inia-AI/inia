import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { EN } from '@/assets/locales/en'
import { MEASUREMENT_ID as ID, nameMeasurementId, resetAnalytics, tagScripts } from '@/test/helpers/googleAnalytics'
import CookiesView from './CookiesView.vue'

let wrapper: VueWrapper | undefined

const mountPage = async ({ measured = true, choice }: { measured?: boolean; choice?: string } = {}) => {
  if (measured) {
    nameMeasurementId()
  }
  if (choice) {
    document.cookie = `analytics_consent=${choice}; Path=/`
  }
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/cookies', component: CookiesView }] })
  await router.push('/cookies')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN } })
  wrapper = mount(CookiesView, { global: { plugins: [router, i18n, createPinia()] }, attachTo: document.body })
  return wrapper
}

const radio = (label: string) => wrapper!.findAll('label').find(found => found.text() === label)!.find('input')

const reset = () => {
  wrapper?.unmount()
  wrapper = undefined
  resetAnalytics()
}

beforeEach(reset)
afterEach(reset)

describe('CookiesView', () => {
  it('lists what the essential cookies do, and offers no analytics on a deployment that measures nothing', async () => {
    await mountPage({ measured: false })

    expect(wrapper!.get('h1').text()).toBe('Cookies')
    expect(wrapper!.findAll('h2').map(heading => heading.text())).toEqual(['Essential cookies'])
    expect(wrapper!.findAll('li').map(item => item.text())).toEqual([
      'keep you signed in',
      'remember the organization you work in and your colour theme',
      'keep a report you are setting up when the page reloads',
      'protect sign-in from automated attacks, where the app uses this protection',
      'remember your cookie settings for one year',
    ])
    expect(wrapper!.find('form').exists()).toBe(false)
  })

  it('names each Google Analytics cookie, with its purpose and how long it lasts', async () => {
    await mountPage()

    expect(wrapper!.findAll('h2').map(heading => heading.text())).toEqual(['Essential cookies', 'Analytics cookies (optional)'])
    expect(wrapper!.get('caption').text()).toBe('Google Analytics cookies')
    expect(wrapper!.findAll('th').map(cell => [cell.text(), cell.attributes('scope')])).toEqual([
      ['Name', 'col'],
      ['Purpose', 'col'],
      ['Expires', 'col'],
      ['_ga', 'row'],
      ['_ga_ABC123DEF4', 'row'],
    ])
    expect(wrapper!.findAll('tbody tr').map(row => row.findAll('td').map(cell => cell.text()))).toEqual([
      ['Tells Google Analytics whether you have visited before, so each visitor counts once', '2 years'],
      ['Keeps track of your current visit', '2 years'],
    ])
  })

  it('asks in a fieldset, with No chosen until the visitor accepts', async () => {
    await mountPage()

    expect(wrapper!.get('legend').text()).toBe('Do you want to accept analytics cookies?')
    expect(radio('No').element.checked).toBe(true)
    expect(radio('Yes').element.checked).toBe(false)
  })

  it('shows the choice the visitor made in the banner', async () => {
    await mountPage({ choice: 'accepted' })

    expect(radio('Yes').element.checked).toBe(true)
  })

  it('starts Google Analytics when the visitor saves Yes, and says so in a status already on the page', async () => {
    await mountPage()
    const status = wrapper!.get('[role="status"]')
    expect(status.text()).toBe('')
    expect(status.attributes('role')).toBe('status')

    await radio('Yes').setValue()
    await wrapper!.get('form').trigger('submit')

    expect(document.cookie).toContain('analytics_consent=accepted')
    expect(tagScripts()).toHaveLength(1)
    expect(status.text()).toBe("You've set your cookie settings. Go back to the page you were looking at")
    expect(status.get('a').attributes('href')).toBe('/')
  })

  it('stops Google Analytics and deletes its cookies when the visitor saves No', async () => {
    await mountPage({ choice: 'accepted' })
    document.cookie = '_ga=GA1.1.1.1; Path=/'

    await radio('No').setValue()
    await wrapper!.get('form').trigger('submit')

    expect(document.cookie).toContain('analytics_consent=rejected')
    expect(document.cookie).not.toContain('_ga=')
    expect(window[`ga-disable-${ID}`]).toBe(true)
  })
})
