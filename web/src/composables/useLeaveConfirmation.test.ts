import { afterEach, describe, expect, it } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import { useLeaveConfirmation } from './useLeaveConfirmation'

describe('useLeaveConfirmation', () => {
  let wrapper: VueWrapper | null = null
  const hasUnsaved = ref(false)
  let asking: ReturnType<typeof useLeaveConfirmation>

  const Report = defineComponent({
    setup() {
      asking = useLeaveConfirmation(() => hasUnsaved.value)
      return () => h('p', 'Report')
    },
  })

  const openReport = async (unsaved: boolean) => {
    hasUnsaved.value = unsaved
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', component: { render: () => h('p', 'Home') } },
        { path: '/reports/:id', component: Report },
      ],
    })
    await router.push('/')
    await router.push('/reports/1')
    wrapper = mount(defineComponent({ render: () => h(RouterView) }), { global: { plugins: [router] } })
    await flushPromises()
    return router
  }
  const closeTab = () => {
    const event = new Event('beforeunload', { cancelable: true })
    window.dispatchEvent(event)
    return event.defaultPrevented
  }

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
  })

  it('leaves at once, and lets the tab close, when nothing is unsaved', async () => {
    const router = await openReport(false)

    expect(closeTab()).toBe(false)
    await router.push('/')

    expect(router.currentRoute.value.path).toBe('/')
    expect(asking.isAsking.value).toBe(false)
  })

  it.each([
    ['another page', (router: Awaited<ReturnType<typeof openReport>>) => void router.push('/')],
    ['browser back', (router: Awaited<ReturnType<typeof openReport>>) => router.back()],
    ['another report', (router: Awaited<ReturnType<typeof openReport>>) => void router.push('/reports/2')],
  ])('asks before %s, stays on the report on Stay, and goes on Leave', async (_name, leave) => {
    const router = await openReport(true)

    leave(router)
    await flushPromises()
    expect(asking.isAsking.value).toBe(true)
    asking.stay()
    await flushPromises()
    expect(router.currentRoute.value.path).toBe('/reports/1')
    expect(asking.isAsking.value).toBe(false)

    leave(router)
    await flushPromises()
    asking.leave()
    await flushPromises()
    expect(router.currentRoute.value.path).not.toBe('/reports/1')
  })

  it('does not ask when only the address query changes, as opening the Inia workspace does', async () => {
    const router = await openReport(true)

    await router.replace({ query: { inia: 'open' } })

    expect(asking.isAsking.value).toBe(false)
    expect(router.currentRoute.value.query).toEqual({ inia: 'open' })
  })

  it('goes on without an answer once the text is saved while it asks', async () => {
    const router = await openReport(true)
    void router.push('/')
    await flushPromises()

    hasUnsaved.value = false
    await flushPromises()

    expect(asking.isAsking.value).toBe(false)
    expect(router.currentRoute.value.path).toBe('/')
  })

  it('asks the browser to confirm closing the tab', async () => {
    await openReport(true)

    expect(closeTab()).toBe(true)
  })
})
