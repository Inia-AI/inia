import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import MultiSelect from './MultiSelect.vue'

const i18n = createI18n({
  legacy: false,
  locale: 'en',
  messages: { en: EN },
  missingWarn: false,
  fallbackWarn: false,
})

const OPTIONS = [
  { label: 'Hedge Funds Monitoring', value: 'HedgeFundsMonitoring' },
  { label: 'Private Equity Monitoring', value: 'PrivateEquityMonitoring' },
]

const settle = async () => {
  await flushPromises()
  await new Promise(resolve => setTimeout(resolve, 10))
  await flushPromises()
}

const press = async (key: string) => {
  ;(document.activeElement ?? document.body).dispatchEvent(
    new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }),
  )
  await settle()
}

const popover = () => document.querySelector('[role="dialog"]')
const searchBox = () => document.querySelector<HTMLInputElement>('input[placeholder="Search..."]')

const mounted: VueWrapper[] = []

const mountFilter = async (modelValue: string[] = []) => {
  const wrapper = mount(MultiSelect, {
    attachTo: document.body,
    props: { options: OPTIONS, modelValue, 'aria-label': 'Report type' },
    global: { plugins: [i18n] },
  })
  mounted.push(wrapper)
  const trigger = wrapper.find('[role="combobox"]').element as HTMLButtonElement
  trigger.focus()
  trigger.click()
  await settle()
  return { wrapper, trigger }
}

afterEach(() => {
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  document.body.innerHTML = ''
})

describe('MultiSelect popover from the keyboard', () => {
  it('opens with focus in the search box', async () => {
    await mountFilter()

    expect(popover()).not.toBeNull()
    expect(document.activeElement).toBe(searchBox())
  })

  it('closes on Escape and hands focus back to its combobox', async () => {
    const { trigger } = await mountFilter()

    await press('Escape')

    expect(popover()).toBeNull()
    expect(document.activeElement).toBe(trigger)
    expect(trigger.getAttribute('aria-expanded')).toBe('false')
  })

  it('still closes on Escape after a value is chosen from the keyboard, and keeps the value', async () => {
    const { wrapper, trigger } = await mountFilter()

    await press('ArrowDown')
    await press('Enter')

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([['PrivateEquityMonitoring']])
    expect(popover()).not.toBeNull()

    await press('Escape')

    expect(popover()).toBeNull()
    expect(document.activeElement).toBe(trigger)
    expect(wrapper.emitted('update:modelValue')).toHaveLength(1)
  })

  it('leaves nothing on the page hidden from assistive technology once it closes', async () => {
    await mountFilter()

    await press('Escape')

    expect(document.querySelectorAll('[aria-hidden="true"]:not([data-reka-focus-guard])')).toHaveLength(0)
  })

  it('reopens from its combobox after Escape closed it', async () => {
    const { trigger } = await mountFilter()
    await press('Escape')

    trigger.click()
    await settle()

    expect(popover()).not.toBeNull()
  })

  it('closes when the trigger is clicked a second time', async () => {
    const { trigger } = await mountFilter()

    trigger.click()
    await settle()

    expect(popover()).toBeNull()
  })

  it('closes on a click outside', async () => {
    await mountFilter()
    const outside = document.createElement('h1')
    document.body.appendChild(outside)

    outside.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, button: 0 }))
    outside.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }))
    outside.dispatchEvent(new MouseEvent('pointerup', { bubbles: true, button: 0 }))
    outside.dispatchEvent(new MouseEvent('click', { bubbles: true, button: 0 }))
    await settle()

    expect(popover()).toBeNull()
  })

  it('stays open while an option is clicked, so several can be chosen', async () => {
    const { wrapper } = await mountFilter()
    const option = Array.from(document.querySelectorAll<HTMLElement>('[role="option"]')).find(
      element => element.textContent?.includes('Private Equity Monitoring'),
    )

    option!.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, button: 0 }))
    option!.click()
    await settle()

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([['PrivateEquityMonitoring']])
    expect(popover()).not.toBeNull()
  })

  it('clears the search when it closes', async () => {
    const { trigger } = await mountFilter()
    const search = searchBox()!
    search.value = 'private'
    search.dispatchEvent(new Event('input', { bubbles: true }))
    await settle()

    await press('Escape')
    trigger.click()
    await settle()

    expect(searchBox()!.value).toBe('')
    expect(document.querySelectorAll('[role="option"]')).toHaveLength(2)
  })
})

describe('MultiSelect with many choices', () => {
  const many = ['HedgeFundsMonitoring', 'PrivateEquityMonitoring']

  it('puts no control of its own inside its combobox', async () => {
    const wrapper = mount(MultiSelect, {
      attachTo: document.body,
      props: { options: OPTIONS, modelValue: many, maxBadges: 1, 'aria-label': 'Report type' },
      global: { plugins: [i18n] },
    })
    mounted.push(wrapper)

    const trigger = wrapper.get('[role="combobox"]')
    expect(trigger.findAll('button, [role="button"], [tabindex]')).toHaveLength(0)
  })

  it('offers clearing every choice from the keyboard, inside the list', async () => {
    const wrapper = mount(MultiSelect, {
      attachTo: document.body,
      props: { options: OPTIONS, modelValue: many, maxBadges: 1, 'aria-label': 'Report type' },
      global: { plugins: [i18n] },
    })
    mounted.push(wrapper)
    const trigger = wrapper.get('[role="combobox"]').element as HTMLButtonElement
    trigger.focus()
    trigger.click()
    await settle()

    const clear = [...document.querySelectorAll('[role="option"]')].find(option => option.textContent?.includes('Clear 2 selections'))
    expect(clear).toBeDefined()
    ;(clear as HTMLElement).click()
    await settle()

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([[]])
  })
})

describe('MultiSelect chosen value in its combobox', () => {
  const mountChosen = (modelValue: string[], maxBadges = 1) => {
    const wrapper = mount(MultiSelect, {
      attachTo: document.body,
      props: { options: OPTIONS, modelValue, maxBadges, 'aria-label': 'Report type' },
      global: { plugins: [i18n] },
    })
    mounted.push(wrapper)
    return wrapper
  }

  const mouseClick = async (element: Element) => {
    element.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, button: 0 }))
    element.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }))
    element.dispatchEvent(new MouseEvent('pointerup', { bubbles: true, button: 0 }))
    element.dispatchEvent(new MouseEvent('click', { bubbles: true, button: 0 }))
    await settle()
  }

  const chipOf = (wrapper: VueWrapper, label: string) =>
    wrapper.get('[role="combobox"]').findAll('div').find(element => element.text() === label && !element.find('div').exists())!

  it('opens its list on a click on the chosen value, and keeps the value', async () => {
    const wrapper = mountChosen(['HedgeFundsMonitoring'])

    await mouseClick(chipOf(wrapper, 'Hedge Funds Monitoring').element)

    expect(popover()).not.toBeNull()
    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
    expect(wrapper.get('[role="combobox"]').text()).toContain('Hedge Funds Monitoring')
  })

  it('removes the chosen value on a click on its x, and opens no list', async () => {
    const wrapper = mountChosen(['HedgeFundsMonitoring'])

    await mouseClick(chipOf(wrapper, 'Hedge Funds Monitoring').get('svg').element)

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([[]])
    expect(popover()).toBeNull()
  })

  it('opens its list on a click on the "2 selected" summary too, and keeps both values', async () => {
    const wrapper = mountChosen(['HedgeFundsMonitoring', 'PrivateEquityMonitoring'])

    await mouseClick(chipOf(wrapper, '2 selected').element)

    expect(popover()).not.toBeNull()
    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
  })
})

describe('MultiSelect options for assistive technology', () => {
  const mountBound = async (modelValue: string[]) => {
    const wrapper: VueWrapper = mount(MultiSelect, {
      attachTo: document.body,
      props: {
        options: OPTIONS,
        modelValue,
        maxBadges: 1,
        'aria-label': 'Report type',
        'onUpdate:modelValue': (next: string[]) => wrapper.setProps({ modelValue: next }),
      },
      global: { plugins: [i18n] },
    })
    mounted.push(wrapper)
    const trigger = wrapper.get('[role="combobox"]').element as HTMLButtonElement
    trigger.focus()
    trigger.click()
    await settle()
    return wrapper
  }

  const optionNamed = (label: string) =>
    [...document.querySelectorAll<HTMLElement>('[role="option"]')].find(option => option.textContent?.trim() === label)!

  it('marks the chosen option selected and every other option not selected', async () => {
    await mountBound(['PrivateEquityMonitoring'])

    expect(optionNamed('Private Equity Monitoring').getAttribute('aria-selected')).toBe('true')
    expect(optionNamed('Private Equity Monitoring').getAttribute('data-state')).toBe('checked')
    expect(optionNamed('Hedge Funds Monitoring').getAttribute('aria-selected')).toBe('false')
    expect(optionNamed('Clear 1 selection').getAttribute('aria-selected')).toBe('false')
  })

  it('says its list accepts several values', async () => {
    await mountBound([])

    expect(document.querySelector('[role="listbox"]')!.getAttribute('aria-multiselectable')).toBe('true')
  })

  it('moves the selected state with each choice made in the list', async () => {
    await mountBound(['PrivateEquityMonitoring'])

    optionNamed('Hedge Funds Monitoring').click()
    await settle()

    expect(optionNamed('Hedge Funds Monitoring').getAttribute('aria-selected')).toBe('true')
    expect(optionNamed('Private Equity Monitoring').getAttribute('aria-selected')).toBe('true')

    optionNamed('Private Equity Monitoring').click()
    await settle()

    expect(optionNamed('Private Equity Monitoring').getAttribute('aria-selected')).toBe('false')
  })
})
