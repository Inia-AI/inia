import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import API from '@/api'
import { answerService, type Answer, type Sent } from '@/test/helpers/answerService'
import IniaSpendCap from './IniaSpendCap.vue'

vi.mock('vue-i18n', () => ({
  useI18n: () => ({
    t: (key: string, params?: Record<string, unknown>) => (params ? `${key}:${JSON.stringify(params)}` : key),
  }),
}))

const NO_CAP = {
  monthSpentUsd: 12.5,
  monthlyCapUsd: null,
  dailyCapUsd: 50,
  monthlyCapSetBy: null,
  monthlyCapSetAt: null,
}

const REFUSAL = 'Enter a monthly cap from $3.00 to $1,000,000.00, or clear the field to set no monthly cap.'

function answer(onPut: (request: Sent) => Answer): Sent[] {
  return answerService(API.IniaSpend.service.instance, request =>
    request.method === 'PUT' ? onPut(request) : { status: 200, data: NO_CAP },
  )
}

function mountSection() {
  return mount(IniaSpendCap, {
    global: { plugins: [[VueQueryPlugin, { queryClient: new QueryClient() }]] },
    attachTo: document.body,
  })
}

describe('IniaSpendCap', () => {
  let wrapper: ReturnType<typeof mountSection> | undefined

  afterEach(() => {
    wrapper?.unmount()
  })

  it('shows the month spend and says no monthly cap is set, in dollars with two decimals', async () => {
    answer(() => ({ status: 500 }))
    wrapper = mountSection()
    await flushPromises()

    expect(wrapper.get('[data-testid="inia-month-spent"]').text()).toBe('$12.50')
    expect(wrapper.get('[data-testid="inia-monthly-cap"]').text()).toBe('page.tokenUsage.iniaSpend.noMonthlyCap')
    expect(wrapper.get('section').attributes('aria-labelledby')).toBe('inia-spend-title')
    expect(wrapper.text()).not.toMatch(/credit|allowance/i)
  })

  it('saves a monthly cap and shows it, announcing the save', async () => {
    const sent = answer(request => ({
      status: 200,
      data: { ...NO_CAP, monthlyCapUsd: (request.body as { monthlyCapUsd: number }).monthlyCapUsd, monthlyCapSetBy: 'Ada Admin', monthlyCapSetAt: '2026-12-09T17:00:00Z' },
    }))
    wrapper = mountSection()
    await flushPromises()

    await wrapper.get('#inia-monthly-cap').setValue('10')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(sent.find(request => request.method === 'PUT')).toMatchObject({ url: expect.stringContaining('token-usage/inia-spend/monthly-cap'), body: { monthlyCapUsd: 10 } })
    expect(wrapper.get('[data-testid="inia-monthly-cap"]').text()).toBe('$10.00')
    expect((wrapper.get('#inia-monthly-cap').element as HTMLInputElement).value).toBe('10.00')
    expect(wrapper.get('[role="status"]').text()).toContain('page.tokenUsage.iniaSpend.saved')
    expect(wrapper.text()).toContain('"name":"Ada Admin","date":"9 December 2026"')
  })

  it('clears the monthly cap when the field is saved empty', async () => {
    const sent = answer(() => ({ status: 200, data: NO_CAP }))
    wrapper = mountSection()
    await flushPromises()

    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(sent.find(request => request.method === 'PUT')?.body).toEqual({ monthlyCapUsd: null })
    expect(wrapper.get('[role="status"]').text()).toBe('page.tokenUsage.iniaSpend.cleared')
  })

  it('shows an API refusal as the platform wrote it, keeps the typed value and marks the field', async () => {
    answer(() => ({ status: 400, data: { title: 'One or more validation errors occurred.', errors: { MonthlyCapUsd: [REFUSAL] } } }))
    wrapper = mountSection()
    await flushPromises()

    await wrapper.get('#inia-monthly-cap').setValue('2000000')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const field = wrapper.get('#inia-monthly-cap')
    expect(wrapper.get('[role="alert"]').text()).toBe(REFUSAL)
    expect((field.element as HTMLInputElement).value).toBe('2000000')
    expect(field.attributes('aria-invalid')).toBe('true')
    expect(field.attributes('aria-describedby')).toContain('inia-monthly-cap-error')
    expect(document.activeElement).toBe(field.element)
  })

  it('refuses an amount with more than two decimals before sending it', async () => {
    const sent = answer(() => ({ status: 200, data: NO_CAP }))
    wrapper = mountSection()
    await flushPromises()

    await wrapper.get('#inia-monthly-cap').setValue('10.005')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(sent.some(request => request.method === 'PUT')).toBe(false)
    expect(wrapper.get('[role="alert"]').text()).toBe('page.tokenUsage.iniaSpend.notAnAmount')
  })
})
