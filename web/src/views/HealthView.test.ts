import { afterEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { ref } from 'vue'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import report from '@/api/health/fixtures/systemHealth.json'
import type { SystemHealthReport } from '@/api/health/schema'

const { answer } = vi.hoisted(() => ({
  answer: { data: undefined as unknown, isLoading: false, error: null as Error | null },
}))

vi.mock('@/api', () => ({
  default: {
    Health: {
      useSystemHealth: () => ({ data: ref(answer.data), isLoading: ref(answer.isLoading), error: ref(answer.error) }),
    },
  },
}))

import HealthView from './HealthView.vue'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN } })
const HEALTH = EN.page.health

const mountView = () => mount(HealthView, { global: { plugins: [i18n] } })

const checkRows = (wrapper: ReturnType<typeof mountView>) =>
  wrapper.findAll('tbody tr').map(row => row.findAll('th, td').map(cell => cell.text()))

const refusedWith = (status: number) => Object.assign(new Error(`Request failed with status code ${status}`), { response: { status } })

afterEach(() => {
  answer.data = undefined
  answer.isLoading = false
  answer.error = null
})

describe('HealthView', () => {
  it('shows the overall status of the deployment and the name and status of each of its checks', () => {
    answer.data = report
    const wrapper = mountView()

    expect(wrapper.get('h1').text()).toBe(HEALTH.title)
    expect(wrapper.get('[data-testid="overall-status"]').text()).toContain('Healthy')
    expect(checkRows(wrapper).map(([name, status]) => [name, status])).toEqual(report.checks.map(check => [check.name, check.status]))
  })

  it('shows which check fails, and its error', () => {
    const failing: SystemHealthReport = {
      status: 'Unhealthy',
      checks: report.checks.map(check =>
        check.name === 'SecondDB' ? { ...check, status: 'Unhealthy', description: 'The database did not answer', error: 'Connection refused' } : check,
      ),
    }
    answer.data = failing
    const wrapper = mountView()

    expect(wrapper.get('[data-testid="overall-status"]').text()).toContain('Unhealthy')
    expect(checkRows(wrapper).find(([name]) => name === 'SecondDB')).toEqual(['SecondDB', 'Unhealthy', 'The database did not answer', 'Connection refused'])
  })

  it('says the API cannot be reached when it does not answer', () => {
    answer.error = new Error('Network Error')
    const wrapper = mountView()

    expect(wrapper.get('[role="alert"]').text()).toBe(HEALTH.unreachable)
  })

  it('says only an administrator reads the report when the API refuses the account, not that the API is down', () => {
    answer.error = refusedWith(403)
    const wrapper = mountView()

    expect(wrapper.text()).toContain(HEALTH.forbidden)
    expect(wrapper.text()).not.toContain(HEALTH.unreachable)
  })

  it('asks for a new sign-in when the session has ended, not that the API is down', () => {
    answer.error = refusedWith(401)
    const wrapper = mountView()

    expect(wrapper.text()).toContain(HEALTH.signedOut)
    expect(wrapper.text()).not.toContain(HEALTH.unreachable)
  })
})
