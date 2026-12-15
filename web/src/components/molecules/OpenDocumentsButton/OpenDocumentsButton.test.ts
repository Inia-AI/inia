import { describe, expect, it, vi, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createMemoryHistory, createRouter } from 'vue-router'
import { EN } from '@/test/helpers/messages'

import OpenDocumentsButton from './OpenDocumentsButton.vue'

const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false, fallbackWarn: false })
const router = createRouter({
  history: createMemoryHistory(),
  routes: [{ path: '/documents', name: 'Documents', component: { template: '<div />' } }],
})

const NEW_TAB = '(opens in a new tab)'

const mountButton = (props: Record<string, unknown> = {}) =>
  mount(OpenDocumentsButton, { props, global: { plugins: [i18n, router] } })

describe('OpenDocumentsButton', () => {
  const openMock = vi.fn()

  beforeEach(() => {
    openMock.mockReset()
    vi.stubGlobal('open', openMock)
  })

  it('renders nothing when jobId is null', () => {
    const wrapper = mountButton({ jobId: null })
    expect(wrapper.find('button').exists()).toBe(false)
  })

  it('renders nothing when jobId is an empty string', () => {
    const wrapper = mountButton({ jobId: '' })
    expect(wrapper.find('button').exists()).toBe(false)
  })

  it('renders nothing when jobId is undefined', () => {
    const wrapper = mountButton()
    expect(wrapper.find('button').exists()).toBe(false)
  })

  it('names the row it opens documents for and says the documents open in a new tab', () => {
    const button = mountButton({ jobId: 'job-1', subject: 'Alpha Fund, Aug 2026' }).get('button')

    expect(button.attributes('aria-label')).toBe(`Open documents for Alpha Fund, Aug 2026 ${NEW_TAB}`)
    expect(button.attributes('title')).toBe(button.attributes('aria-label'))
  })

  it('says the documents open in a new tab when it has no row to name', () => {
    const button = mountButton({ jobId: 'job-1' }).get('button')

    expect(button.attributes('aria-label')).toBe(`Open documents for this job ${NEW_TAB}`)
    expect(button.attributes('title')).toBe(button.attributes('aria-label'))
  })

  it.each(['Alpha Fund, Aug 2026', undefined])('says a new tab opens whenever a click opens one (subject %s)', async subject => {
    const button = mountButton({ jobId: 'job-123', subject }).get('button')

    await button.trigger('click')

    expect(openMock).toHaveBeenCalledWith('/documents?jobId=job-123', '_blank', 'noopener,noreferrer')
    expect(button.attributes('aria-label')?.endsWith(NEW_TAB)).toBe(true)
    expect(button.attributes('title')).toBe(button.attributes('aria-label'))
  })

  it('stops click propagation so parent row-click handlers do not fire', async () => {
    const parentHandler = vi.fn()
    const Parent = {
      components: { OpenDocumentsButton },
      template: `<div @click="onParentClick"><OpenDocumentsButton job-id="abc" /></div>`,
      setup() {
        return { onParentClick: parentHandler }
      },
    }
    const wrapper = mount(Parent, { global: { plugins: [i18n, router] } })
    await wrapper.find('button').trigger('click')
    expect(parentHandler).not.toHaveBeenCalled()
  })
})
