import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import type { ChangeStep } from '@/lib/proposalSets'
import ChangeStepper from './ChangeStepper.vue'

const mountStepper = (step: ChangeStep, announce = false) =>
  mount(ChangeStepper, {
    props: { step, announce, testIdPrefix: 'stepper' },
    global: { plugins: [createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })] },
  })

describe('ChangeStepper', () => {
  it('names the change it is on and steps either way, but not past either end', async () => {
    const wrapper = mountStepper({ number: 2, count: 3, visited: true })

    expect(wrapper.get('[data-testid="stepper-count"]').text()).toBe('Change 2 of 3 in the text')
    expect(wrapper.get('[data-testid="stepper-count"]').attributes('role')).toBeUndefined()
    await wrapper.get('[data-testid="stepper-previous"]').trigger('click')
    await wrapper.get('[data-testid="stepper-next"]').trigger('click')
    expect(wrapper.emitted('step')).toEqual([[-1], [1]])

    await wrapper.setProps({ step: { number: 3, count: 3, visited: true } })
    expect(wrapper.get('[data-testid="stepper-next"]').attributes('aria-disabled')).toBe('true')
    await wrapper.get('[data-testid="stepper-next"]').trigger('click')
    expect(wrapper.emitted('step')).toHaveLength(2)
  })

  it('lets Next go to the first change before any change was visited, even when there is only one', async () => {
    const wrapper = mountStepper({ number: 1, count: 1, visited: false }, true)

    expect(wrapper.get('[data-testid="stepper-previous"]').attributes('aria-disabled')).toBe('true')
    expect(wrapper.get('[data-testid="stepper-next"]').attributes('aria-disabled')).toBeUndefined()
    expect(wrapper.get('[data-testid="stepper-count"]').attributes('role')).toBe('status')
    await wrapper.get('[data-testid="stepper-next"]').trigger('click')
    expect(wrapper.emitted('step')).toEqual([[1]])
  })
})
