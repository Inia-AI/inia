import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import { createRouter, createWebHistory, type Router } from 'vue-router'
import { pageScroll } from './pageScroll'

const PAGE = { render: () => null }

let router: Router
let main: HTMLElement

const arrive = () => new Promise<void>(resolve => {
  const stop = router.afterEach(() => {
    stop()
    resolve()
  })
})

const settle = async () => {
  await flushPromises()
  await new Promise(resolve => setTimeout(resolve, 0))
  await flushPromises()
}

const go = async (to: string) => {
  await router.push(to)
  await settle()
}

const back = async () => {
  const arrived = arrive()
  router.back()
  await arrived
  await settle()
}

beforeEach(async () => {
  document.body.innerHTML = '<main><h2 id="details">Details</h2></main>'
  main = document.querySelector('main')!
  window.history.replaceState(null, '', '/')
  const scroll = pageScroll({ scroller: () => document.querySelector('main') })
  router = createRouter({
    history: createWebHistory(),
    routes: [
      { path: '/', component: PAGE },
      { path: '/workflow-reports', component: PAGE },
      { path: '/workflow-reports/:id/edit', component: PAGE },
    ],
    scrollBehavior: scroll.scrollBehavior,
  })
  router.beforeEach(scroll.remember)
  router.afterEach(scroll.track)
  await go('/workflow-reports')
})

afterEach(() => {
  router.options.history.destroy()
  document.body.innerHTML = ''
})

describe('page scroll on a page change', () => {
  it('opens another page at its top', async () => {
    main.scrollTop = 640

    await go('/workflow-reports/r1/edit')

    expect(main.scrollTop).toBe(0)
  })

  it('keeps the place when only the query of the same page changes', async () => {
    main.scrollTop = 640

    await go('/workflow-reports?user=u1')
    await go('/workflow-reports?user=u1&page=2')

    expect(main.scrollTop).toBe(640)
  })

  it('returns to the place the user left when Back is pressed', async () => {
    main.scrollTop = 640
    await go('/workflow-reports/r1/edit')
    main.scrollTop = 90

    await back()

    expect(router.currentRoute.value.fullPath).toBe('/workflow-reports')
    expect(main.scrollTop).toBe(640)
  })

  it('returns to the place on the later page when Forward is pressed', async () => {
    main.scrollTop = 640
    await go('/workflow-reports/r1/edit')
    main.scrollTop = 90
    await back()

    const arrived = arrive()
    router.forward()
    await arrived
    await settle()

    expect(main.scrollTop).toBe(90)
  })

  it('scrolls to an anchor whose id holds a percent sign', async () => {
    main.insertAdjacentHTML('beforeend', '<h2 id="growth-10%">Growth</h2>')
    const heading = document.getElementById('growth-10%')!
    const scrollIntoView = vi.spyOn(heading, 'scrollIntoView')

    await go('/workflow-reports/r1/edit#growth-10%25')

    expect(scrollIntoView).toHaveBeenCalled()
  })

  it('stops returning to the place once the user scrolls while the page still grows', async () => {
    main.scrollTop = 640
    await go('/workflow-reports/r1/edit')
    let room = 100
    let place = 0
    Object.defineProperty(main, 'scrollTop', {
      configurable: true,
      get: () => place,
      set: (top: number) => {
        place = Math.min(top, room)
      },
    })

    const arrived = arrive()
    router.back()
    await arrived
    await settle()
    expect(place).toBe(100)

    main.dispatchEvent(new WheelEvent('wheel', { bubbles: true }))
    place = 40
    room = 2000
    await new Promise(resolve => setTimeout(resolve, 100))

    expect(place).toBe(40)
  })

  it('scrolls to the anchor a link names', async () => {
    const heading = document.getElementById('details')!
    const scrollIntoView = vi.spyOn(heading, 'scrollIntoView')

    await go('/workflow-reports/r1/edit#details')

    expect(scrollIntoView).toHaveBeenCalled()
  })
})
