import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'

import useThemeStore from '@/store/theme'
import ThemeToggle from './ThemeToggle.vue'

beforeEach(() => {
  localStorage.clear()
  document.documentElement.classList.remove('dark')
  setActivePinia(createPinia())
})

afterEach(() => {
  localStorage.clear()
  document.documentElement.classList.remove('dark')
})

describe('ThemeToggle', () => {
  it('is a switch named Dark mode', () => {
    const wrapper = mount(ThemeToggle)
    const toggle = wrapper.get('button')
    expect(toggle.attributes('role')).toBe('switch')
    expect(toggle.attributes('aria-label')).toBe('Dark mode')
  })

  it('switches the theme on click and says whether dark mode is on', async () => {
    const wrapper = mount(ThemeToggle)
    const store = useThemeStore()
    expect(store.theme).toBe('dark')
    expect(wrapper.get('button').attributes('aria-checked')).toBe('true')

    await wrapper.get('button').trigger('click')
    expect(store.theme).toBe('light')
    expect(wrapper.get('button').attributes('aria-checked')).toBe('false')

    await wrapper.get('button').trigger('click')
    expect(store.theme).toBe('dark')
  })
})
