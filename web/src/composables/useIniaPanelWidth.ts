import { computed, ref, toValue, type MaybeRefOrGetter } from 'vue'

export const INIA_PANEL_WIDTH_KEY = 'inia-panel-width'
export const INIA_PANEL_MIN_WIDTH = 320
export const INIA_PANEL_MAX_WIDTH = 760
export const INIA_PANEL_DEFAULT_WIDTH = 400
export const INIA_REPORT_MIN_WIDTH = 320
export const INIA_PANEL_HANDLE_WIDTH = 1
const KEY_STEP = 24

const storedWidth = (): number | null => {
  try {
    const stored = Number(localStorage.getItem(INIA_PANEL_WIDTH_KEY))
    return Number.isFinite(stored) && stored > 0 ? stored : null
  } catch {
    return null
  }
}

const storeWidth = (width: number) => {
  try {
    localStorage.setItem(INIA_PANEL_WIDTH_KEY, String(width))
  } catch {
    return
  }
}

export function useIniaPanelWidth(room: MaybeRefOrGetter<number>) {
  const chosen = ref(storedWidth() ?? INIA_PANEL_DEFAULT_WIDTH)

  const maxWidth = computed(() => {
    const available = Math.floor(toValue(room))
    return available > 0 ? Math.max(INIA_PANEL_MIN_WIDTH, Math.min(INIA_PANEL_MAX_WIDTH, available)) : INIA_PANEL_MAX_WIDTH
  })
  const clamp = (width: number) => Math.round(Math.min(maxWidth.value, Math.max(INIA_PANEL_MIN_WIDTH, width)))
  const width = computed(() => clamp(chosen.value))

  const setWidth = (next: number) => {
    chosen.value = clamp(next)
    storeWidth(chosen.value)
  }

  const onKeydown = (event: KeyboardEvent) => {
    const next = {
      ArrowLeft: width.value + KEY_STEP,
      ArrowRight: width.value - KEY_STEP,
      Home: INIA_PANEL_MIN_WIDTH,
      End: maxWidth.value,
    }[event.key]
    if (next !== undefined) {
      event.preventDefault()
      setWidth(next)
    }
  }

  const onPointerdown = (event: PointerEvent) => {
    if (event.button !== 0) {
      return
    }
    event.preventDefault()
    const handle = event.currentTarget as HTMLElement
    const startX = event.clientX
    const startWidth = width.value
    handle.setPointerCapture?.(event.pointerId)
    const move = (moved: PointerEvent) => {
      chosen.value = clamp(startWidth + startX - moved.clientX)
    }
    const end = () => {
      handle.removeEventListener('pointermove', move)
      handle.removeEventListener('pointerup', end)
      handle.removeEventListener('pointercancel', end)
      storeWidth(chosen.value)
    }
    handle.addEventListener('pointermove', move)
    handle.addEventListener('pointerup', end)
    handle.addEventListener('pointercancel', end)
  }

  const slotStyle = computed(() => ({ '--inia-panel-width': `${width.value}px` }))

  return { width, maxWidth, slotStyle, onKeydown, onPointerdown }
}
