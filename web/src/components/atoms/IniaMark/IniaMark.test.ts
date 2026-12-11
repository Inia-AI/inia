import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { cssRules } from '@/test/helpers/cssRules'
import { sourceOf } from '@/test/helpers/sourceFiles'
import { resolveColor, toHex, type Theme } from '@/test/helpers/themeColors'

import IniaMark from './IniaMark.vue'

const NAVY = '#1a3850'
const SAND = '#f6f2ec'
const COPPER = '#ad8977'
const DARK_COPPER = '#9c7664'

const styleRule = (path: string, selector: string) => {
  const source = sourceOf(path)
  const style = source.slice(source.indexOf('>', source.indexOf('<style')) + 1)
  return cssRules(style).find(rule => !rule.media && rule.selector === selector)
}

const fillOf = (path: string, selector: string) =>
  styleRule(path, selector)?.declarations.get('fill')

describe('IniaMark', () => {
  it('stays out of the accessibility tree', () => {
    const svg = mount(IniaMark).get('svg')

    expect(svg.attributes('aria-hidden')).toBe('true')
    expect(svg.attributes('focusable')).toBe('false')
  })

  it('draws the joined I and A on a tile with the square inside the A', () => {
    const svg = mount(IniaMark).get('svg')

    expect(svg.attributes('viewBox')).toBe('0 0 32 32')
    expect(svg.findAll('.inia-mark__tile')).toHaveLength(1)
    expect(svg.findAll('.inia-mark__letter')).toHaveLength(2)
    expect(svg.findAll('.inia-mark__dot')).toHaveLength(1)
    expect(svg.find('[fill]').exists()).toBe(false)
  })

  it('takes its colours from the theme', () => {
    const path = 'components/atoms/IniaMark/IniaMark.vue'

    expect(fillOf(path, '.inia-mark__tile')).toBe('var(--mark-tile)')
    expect(fillOf(path, '.inia-mark__letter')).toBe('var(--mark-ink)')
    expect(fillOf(path, '.inia-mark__dot')).toBe('var(--mark-dot)')
  })

  it('shows a navy tile in the light theme and a sand tile in the dark theme', () => {
    const colour = (token: string, theme: Theme) =>
      toHex(resolveColor(`var(${token})`, theme)!)

    expect(
      ['--mark-tile', '--mark-ink', '--mark-dot'].map(token =>
        colour(token, 'light'),
      ),
    ).toEqual([NAVY, SAND, COPPER])
    expect(
      ['--mark-tile', '--mark-ink', '--mark-dot'].map(token =>
        colour(token, 'dark'),
      ),
    ).toEqual([SAND, NAVY, DARK_COPPER])
    expect(colour('--mark-dot-inverse', 'light')).toBe(DARK_COPPER)
    expect(colour('--mark-dot-inverse', 'dark')).toBe(COPPER)
  })

  it('takes the inverse tile on the filled Inia button', () => {
    const button = styleRule(
      'components/molecules/IniaButton/IniaButton.vue',
      '.inia-button',
    )

    expect(button?.declarations.get('--mark-tile')).toBe(
      'var(--primary-foreground)',
    )
    expect(button?.declarations.get('--mark-ink')).toBe('var(--primary)')
    expect(button?.declarations.get('--mark-dot')).toBe(
      'var(--mark-dot-inverse)',
    )
  })

  it('fades the square while Inia works', () => {
    expect(mount(IniaMark).classes()).not.toContain('inia-mark--busy')
    expect(mount(IniaMark, { props: { busy: true } }).classes()).toContain(
      'inia-mark--busy',
    )
  })
})
