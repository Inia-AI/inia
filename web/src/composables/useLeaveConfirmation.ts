import { ref, watch } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router'
import { useEventListener } from '@vueuse/core'

/** Asks before the reader leaves the page with text it has not saved. The page shows the question while `isAsking`. */
export function useLeaveConfirmation(hasUnsavedText: () => boolean) {
  const isAsking = ref(false)
  let answer: ((leaves: boolean) => void) | null = null

  const settle = (leaves: boolean) => {
    const settled = answer
    answer = null
    isAsking.value = false
    settled?.(leaves)
  }

  const mayLeave = (): boolean | Promise<boolean> => {
    if (!hasUnsavedText()) {
      return true
    }
    settle(false)
    isAsking.value = true
    return new Promise<boolean>(resolve => {
      answer = resolve
    })
  }

  onBeforeRouteLeave(mayLeave)
  onBeforeRouteUpdate((to, from) => to.path === from.path || mayLeave())

  useEventListener(window, 'beforeunload', (event: BeforeUnloadEvent) => {
    if (hasUnsavedText()) {
      event.preventDefault()
    }
  })

  // A save sent before the reader left can finish while the question is open: nothing is left to lose.
  watch(hasUnsavedText, unsaved => {
    if (!unsaved) {
      settle(true)
    }
  })

  return { isAsking, stay: () => settle(false), leave: () => settle(true) }
}
