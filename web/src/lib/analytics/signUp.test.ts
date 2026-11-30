import { afterEach, describe, expect, it } from 'vitest'
import { SIGN_IN_TOKENS } from '@/test/helpers/answerService'
import { MEASUREMENT_ID, analyticsEvents, resetAnalytics } from '@/test/helpers/googleAnalytics'
import { startGoogleAnalytics } from './googleAnalytics'
import { countSignUp } from './signUp'

afterEach(resetAnalytics)

describe('countSignUp', () => {
  it('counts a sign-up with its method when the sign-in created the account', () => {
    startGoogleAnalytics(MEASUREMENT_ID)

    countSignUp({ ...SIGN_IN_TOKENS, signed_up: true }, 'google')

    expect(analyticsEvents('sign_up')).toEqual([['event', 'sign_up', expect.objectContaining({ method: 'google' })]])
  })

  it('counts nothing when the account already existed', () => {
    startGoogleAnalytics(MEASUREMENT_ID)

    countSignUp(SIGN_IN_TOKENS, 'google')

    expect(analyticsEvents('sign_up')).toEqual([])
  })
})
