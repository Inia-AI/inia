import { afterEach, describe, expect, it, vi } from 'vitest'
import { INIA_PANEL_MAX_WIDTH, INIA_PANEL_MIN_WIDTH, INIA_PANEL_WIDTH_KEY, useIniaPanelWidth } from './useIniaPanelWidth'

const press = (onKeydown: (event: KeyboardEvent) => void, key: string) => onKeydown(new KeyboardEvent('keydown', { key }))

describe('useIniaPanelWidth', () => {
  afterEach(() => {
    localStorage.clear()
    vi.restoreAllMocks()
  })

  it('widens with ArrowLeft, narrows with ArrowRight, keeps to its bounds and remembers the width', () => {
    const { width, slotStyle, onKeydown } = useIniaPanelWidth()
    expect(slotStyle.value).toEqual({ '--inia-panel-width': '400px' })

    press(onKeydown, 'ArrowLeft')
    expect(width.value).toBe(424)
    expect(slotStyle.value).toEqual({ '--inia-panel-width': '424px' })
    press(onKeydown, 'ArrowRight')
    press(onKeydown, 'ArrowRight')
    expect(width.value).toBe(376)
    press(onKeydown, 'End')
    expect(width.value).toBe(INIA_PANEL_MAX_WIDTH)
    press(onKeydown, 'Home')
    expect(width.value).toBe(INIA_PANEL_MIN_WIDTH)

    expect(localStorage.getItem(INIA_PANEL_WIDTH_KEY)).toBe(String(INIA_PANEL_MIN_WIDTH))
    expect(useIniaPanelWidth().width.value).toBe(INIA_PANEL_MIN_WIDTH)
  })

  it('keeps a stored width inside the bounds', () => {
    localStorage.setItem(INIA_PANEL_WIDTH_KEY, '5000')

    expect(useIniaPanelWidth().width.value).toBe(INIA_PANEL_MAX_WIDTH)
  })

  it('works when the browser blocks storage', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    const { width, onKeydown } = useIniaPanelWidth()

    press(onKeydown, 'ArrowLeft')

    expect(width.value).toBe(424)
  })
})
