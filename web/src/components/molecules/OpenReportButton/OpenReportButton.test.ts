import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { EN } from '@/test/helpers/messages'

const resolveMock = vi.fn((to: unknown) => {
  if (typeof to === 'string') return { href: to }
  const route = to as { name?: string; params?: { id?: string } }
  return { href: `/workflow-reports/${route.params?.id}/edit` }
})

vi.mock('vue-router', () => ({
  useRouter: () => ({ resolve: resolveMock }),
}))

import OpenReportButton from './OpenReportButton.vue'
import { reportRoute } from '@/lib/routes'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false, fallbackWarn: false })

describe('OpenReportButton', () => {
  beforeEach(() => {
    resolveMock.mockClear()
    vi.restoreAllMocks()
  })

  it('does not render when executionId is null or empty', () => {
    expect(mount(OpenReportButton, { props: { executionId: null }, global: { plugins: [i18n] } }).find('button').exists()).toBe(false)
    expect(mount(OpenReportButton, { props: { executionId: '' }, global: { plugins: [i18n] } }).find('button').exists()).toBe(false)
  })

  it('renders an icon button naming the subject and new tab', () => {
    const wrapper = mount(OpenReportButton, {
      props: { executionId: 'exec-1', subject: 'Alpha Fund, May 2024' },
      global: { plugins: [i18n] },
    })

    const button = wrapper.get('button')
    expect(button.attributes('aria-label')).toBe('Open report for Alpha Fund, May 2024 (opens in a new tab)')
    expect(button.attributes('title')).toBe('Open report for Alpha Fund, May 2024 (opens in a new tab)')
  })

  it('renders a button variant with visible label and new-tab screen-reader text', () => {
    const wrapper = mount(OpenReportButton, {
      props: { executionId: 'exec-2', variant: 'button' },
      global: { plugins: [i18n] },
    })

    expect(wrapper.text()).toContain('Open report')
    expect(wrapper.get('.sr-only').text()).toContain('(opens in a new tab)')
  })

  it('opens the report route in a new tab and stops click propagation', async () => {
    const openSpy = vi.spyOn(window, 'open').mockImplementation(() => null)
    const parentClick = vi.fn()

    const Host = {
      components: { OpenReportButton },
      methods: { parentClick },
      template: '<div @click="parentClick"><OpenReportButton execution-id="exec-42" /></div>',
    }

    const wrapper = mount(Host, { global: { plugins: [i18n] } })
    await wrapper.get('button').trigger('click')

    expect(resolveMock).toHaveBeenCalledWith(reportRoute('exec-42'))
    expect(openSpy).toHaveBeenCalledWith('/workflow-reports/exec-42/edit', '_blank', 'noopener,noreferrer')
    expect(parentClick).not.toHaveBeenCalled()
  })
})
