import { afterEach, describe, expect, it } from 'vitest'
import { resetAnalytics } from '@/test/helpers/googleAnalytics'
import { readAnalyticsChoice, saveAnalyticsChoice } from './consent'

afterEach(resetAnalytics)

describe('the analytics choice', () => {
  it('is unknown until the visitor makes one', () => {
    expect(readAnalyticsChoice()).toBeNull()
  })

  it.each(['accepted', 'rejected'] as const)('remembers %s', choice => {
    saveAnalyticsChoice(choice)

    expect(readAnalyticsChoice()).toBe(choice)
  })

  it('ignores a value it never wrote', () => {
    document.cookie = 'analytics_consent=maybe; Path=/'

    expect(readAnalyticsChoice()).toBeNull()
  })
})
