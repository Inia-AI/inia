import type { RouteLocationNormalized, RouterScrollBehavior } from 'vue-router'

const RESTORE_DEADLINE_MS = 1000

interface PageScrollOptions {
  scroller: () => HTMLElement | null
}

const historyEntry = (): number | undefined => window.history.state?.position

const USER_SCROLL_EVENTS = ['wheel', 'touchstart', 'keydown'] as const

const anchorOf = (to: RouteLocationNormalized) => (to.hash ? document.getElementById(to.hash.slice(1)) : null)

const scrollUntilReached = (scroller: HTMLElement, top: number) =>
  new Promise<void>(resolve => {
    const deadline = performance.now() + RESTORE_DEADLINE_MS
    let userScrolled = false
    const onUserScroll = () => {
      userScrolled = true
    }
    USER_SCROLL_EVENTS.forEach(type => scroller.addEventListener(type, onUserScroll, { passive: true }))
    const finish = () => {
      USER_SCROLL_EVENTS.forEach(type => scroller.removeEventListener(type, onUserScroll))
      resolve()
    }
    const step = () => {
      if (userScrolled) {
        finish()
        return
      }
      scroller.scrollTop = top
      if (Math.abs(scroller.scrollTop - top) <= 1 || performance.now() >= deadline) {
        finish()
        return
      }
      requestAnimationFrame(step)
    }
    step()
  })

/**
 * Router scroll handling for a layout whose page scrolls inside an element, not the window, which
 * the router's own scroll positions never move. A new page opens at its top, a change of only the
 * query keeps the place, a link to an anchor scrolls to it, and Back or Forward return to the place
 * the user left that entry, waiting up to a second for the page to grow tall enough unless the user
 * scrolls first.
 */
export const pageScroll = ({ scroller }: PageScrollOptions) => {
  const places = new Map<number, number>()
  let shownEntry: number | undefined

  const remember = () => {
    const element = scroller()
    if (element && shownEntry !== undefined) {
      places.set(shownEntry, element.scrollTop)
    }
  }

  const track = () => {
    shownEntry = historyEntry()
  }

  const scrollBehavior: RouterScrollBehavior = async (to, from, savedPosition) => {
    const element = scroller()
    if (savedPosition) {
      const entry = historyEntry()
      if (element) {
        await scrollUntilReached(element, (entry !== undefined ? places.get(entry) : undefined) ?? 0)
      }
      return savedPosition
    }
    const anchor = anchorOf(to)
    if (anchor) {
      anchor.scrollIntoView()
      return false
    }
    if (to.path === from.path) {
      return false
    }
    if (element) {
      element.scrollTop = 0
    }
    return { top: 0 }
  }

  return { remember, track, scrollBehavior }
}
