import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { MEASUREMENT_ID as ID, analyticsCommands, analyticsEvents, cookieNames, nameMeasurementId, resetAnalytics, tagScripts } from '@/test/helpers/googleAnalytics'
import { saveAnalyticsChoice } from './consent'
import { googleAnalyticsId, measurePage, startGoogleAnalytics, startGoogleAnalyticsIfAccepted, stopGoogleAnalytics, trackEvent } from './googleAnalytics'

beforeEach(resetAnalytics)
afterEach(resetAnalytics)

describe('googleAnalyticsId', () => {
  it('reads the measurement ID the container names in the page', () => {
    nameMeasurementId()

    expect(googleAnalyticsId()).toBe(ID)
  })

  it('is null on a deployment that names none', () => {
    expect(googleAnalyticsId()).toBeNull()
  })
})

describe('startGoogleAnalytics', () => {
  it('loads Google\'s tag once, with advertising consent denied and Google signals and ad personalisation off', () => {
    startGoogleAnalytics(ID)
    startGoogleAnalytics(ID)

    expect(tagScripts().map(script => script.src)).toEqual([`https://www.googletagmanager.com/gtag/js?id=${ID}`])
    expect(analyticsCommands()[0]).toEqual(['consent', 'default', { ad_storage: 'denied', ad_user_data: 'denied', ad_personalization: 'denied', analytics_storage: 'granted' }])
    expect(analyticsCommands()).toContainEqual([
      'config',
      ID,
      expect.objectContaining({ send_page_view: false, allow_google_signals: false, allow_ad_personalization_signals: false }),
    ])
  })

  it('sends its first page view with the page the app named, never the browser\'s address or title', () => {
    measurePage({ location: 'https://app.example/reset-password', title: 'Set a new password · Inia AI' })

    startGoogleAnalytics(ID)

    const page = { page_location: 'https://app.example/reset-password', page_title: 'Set a new password · Inia AI' }
    expect(analyticsCommands()).toContainEqual(['config', ID, expect.objectContaining(page)])
    expect(analyticsEvents('page_view')).toEqual([['event', 'page_view', page]])
  })

  it('gives the tag the page and no page view of its own before the js command, when the tag configures itself', () => {
    measurePage({ location: 'https://app.example/reset-password', title: 'Set a new password · Inia AI' })

    startGoogleAnalytics(ID)

    const commands = analyticsCommands()
    const settings = commands.findIndex(
      command =>
        command[0] === 'set' &&
        expect.objectContaining({
          send_page_view: false,
          allow_google_signals: false,
          allow_ad_personalization_signals: false,
          page_location: 'https://app.example/reset-password',
          page_title: 'Set a new password · Inia AI',
        }).asymmetricMatch(command[1]),
    )
    const js = commands.findIndex(command => command[0] === 'js')
    expect(settings).toBeGreaterThanOrEqual(0)
    expect(settings).toBeLessThan(js)
  })

  it('hands the tag an arguments object, the only data layer entry gtag.js reads as a command', () => {
    startGoogleAnalytics(ID)

    expect(Array.isArray(window.dataLayer![0])).toBe(false)
    expect(Object.prototype.toString.call(window.dataLayer![0])).toBe('[object Arguments]')
  })

  it('sends measurements again after a stop, without a second script', () => {
    startGoogleAnalytics(ID)
    stopGoogleAnalytics(ID)
    startGoogleAnalytics(ID)

    expect(window[`ga-disable-${ID}`]).toBe(false)
    expect(analyticsCommands()).toContainEqual(['consent', 'update', { analytics_storage: 'granted' }])
    expect(analyticsEvents('page_view')).toHaveLength(2)
    expect(tagScripts()).toHaveLength(1)
  })
})

describe('startGoogleAnalyticsIfAccepted', () => {
  it('starts the tag for a visitor who accepted on an earlier visit', () => {
    nameMeasurementId()
    saveAnalyticsChoice('accepted')

    startGoogleAnalyticsIfAccepted()

    expect(tagScripts()).toHaveLength(1)
  })

  it.each([
    ['a visitor who has not chosen', () => nameMeasurementId()],
    ['a visitor who rejected', () => { nameMeasurementId(); saveAnalyticsChoice('rejected') }],
    ['a deployment that names no ID', () => saveAnalyticsChoice('accepted')],
  ])('loads nothing for %s', (_, arrange) => {
    arrange()

    startGoogleAnalyticsIfAccepted()

    expect(tagScripts()).toEqual([])
    expect(window.dataLayer).toBeUndefined()
  })
})

describe('stopGoogleAnalytics', () => {
  it('stops the tag sending, withdraws consent and deletes the Google Analytics cookies only', () => {
    startGoogleAnalytics(ID)
    document.cookie = '_ga=GA1.1.1.1; Path=/'
    document.cookie = '_ga_ABC123DEF4=GS1.1; Path=/'
    document.cookie = 'analytics_consent=accepted; Path=/'

    stopGoogleAnalytics(ID)

    expect(window[`ga-disable-${ID}`]).toBe(true)
    expect(analyticsCommands().at(-1)).toEqual(['consent', 'update', { analytics_storage: 'denied' }])
    expect(cookieNames()).toEqual(['analytics_consent'])
  })

  it('loads nothing when Google Analytics never started', () => {
    stopGoogleAnalytics(ID)

    expect(tagScripts()).toEqual([])
    expect(window.dataLayer).toBeUndefined()
  })
})

describe('measurePage', () => {
  it('sends a page view and sets the page for later events once Google Analytics runs', () => {
    startGoogleAnalytics(ID)
    const page = { page_location: 'https://app.example/workflow-reports/:id/:action', page_title: 'Report · Inia AI' }

    measurePage({ location: page.page_location, title: page.page_title })

    expect(analyticsCommands().slice(-2)).toEqual([['set', page], ['event', 'page_view', page]])
  })

  it('only remembers the page before the visitor accepts', () => {
    measurePage({ location: 'https://app.example/', title: 'Dashboard · Inia AI' })

    expect(window.dataLayer).toBeUndefined()
  })
})

describe('trackEvent', () => {
  it('sends the event with the page the app named once Google Analytics runs', () => {
    measurePage({ location: 'https://app.example/login', title: 'Sign in · Inia AI' })
    startGoogleAnalytics(ID)

    trackEvent('sign_up', { method: 'email-code' })

    expect(analyticsEvents('sign_up')).toEqual([
      ['event', 'sign_up', { page_location: 'https://app.example/login', page_title: 'Sign in · Inia AI', method: 'email-code' }],
    ])
  })

  it('sends nothing before the visitor accepts', () => {
    trackEvent('sign_up', { method: 'email-code' })

    expect(window.dataLayer).toBeUndefined()
  })
})
