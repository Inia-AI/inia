import { beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { axiosError } from '@/test/helpers/axiosError'
import { SIGN_IN_TOKENS } from '@/test/helpers/answerService'
import { MEASUREMENT_ID, analyticsEvents, resetAnalytics } from '@/test/helpers/googleAnalytics'
import { startGoogleAnalytics } from '@/lib/analytics/googleAnalytics'

const { login, toast } = vi.hoisted(() => ({ login: vi.fn(), toast: vi.fn() }))

vi.mock('@/api', () => ({
  default: { Authentication: { useLogin: () => ({ mutateAsync: login }) } },
}))
vi.mock('@/components/ui/toast/use-toast', () => ({ useToast: () => ({ toast }) }))
vi.mock('@/composables/refreshToken', () => ({ useRefreshToken: () => ({ setRefreshTokenTimer: vi.fn() }) }))
vi.mock('vue-i18n', async importOriginal => ({
  ...(await importOriginal<typeof import('vue-i18n')>()),
  useI18n: () => ({ t: (key: string) => key }),
}))

import LoginView from './LoginView.vue'

const refusal = (status: number) => axiosError(status)

const mountView = () => {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/', name: 'Home', component: { template: '<div />' } }],
  })
  return mount(LoginView, { global: { plugins: [router], stubs: { LoginForm: true } } })
}

const signIn = async () => {
  const wrapper = mountView()
  wrapper.findComponent({ name: 'LoginForm' }).vm.$emit('submit', { username: 'analyst@example.com', password: 'secret' })
  await flushPromises()
}

describe('LoginView', () => {
  beforeEach(() => {
    login.mockReset()
    toast.mockReset()
  })

  it('names the sign-in limit when the API answers 429', async () => {
    login.mockRejectedValue(refusal(429))

    await signIn()

    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ description: 'page.login.errors.tooManyAttempts' }))
  })

  it('answers a refused password with the wrong-credentials message', async () => {
    login.mockRejectedValue(refusal(403))

    await signIn()

    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ description: 'page.login.errors.loginFailed' }))
  })

  it.each([
    ['created the account', { ...SIGN_IN_TOKENS, signed_up: true }, [['event', 'sign_up', expect.objectContaining({ method: 'email-code' })]]],
    ['signed in to an existing account', SIGN_IN_TOKENS, []],
  ])('counts a sign-up with its method only when the sign-in %s', async (_, tokens, events) => {
    startGoogleAnalytics(MEASUREMENT_ID)
    onTestFinished(resetAnalytics)
    const wrapper = mountView()

    wrapper.findComponent({ name: 'LoginForm' }).vm.$emit('signed-in', tokens, 'email-code')
    await flushPromises()

    expect(analyticsEvents('sign_up')).toEqual(events)
  })
})
