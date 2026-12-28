import { describe, expect, it } from 'vitest'
import { cssRules } from '@/test/helpers/cssRules'
import { sfcOf } from '@/test/helpers/templateAst'
import { BODY_TEXT_RATIO, contrastRatio, resolveColor, THEMES } from '@/test/helpers/themeColors'

const rules = sfcOf('components/molecules/WorkbookPreview/WorkbookSheet.vue').styles.flatMap(style => cssRules(style.content))
const valueOf = (selector: string, property: string) => rules.filter(rule => rule.selector === selector).map(rule => rule.declarations.get(property)).find(Boolean)

describe('the colours of a changed cell', () => {
  it.each(THEMES.flatMap(theme => (['edited', 'moved'] as const).map(mark => [mark, theme] as const)))('keep the old value, the new one and the marks of a cell that %s readable in the %s theme', (mark, theme) => {
    const cell = `.sheet__cell--${mark}`
    const ground = resolveColor(valueOf(cell, 'background')!, theme)!
    const inks = [valueOf(`${cell} .sheet__old`, 'color') ?? valueOf('.sheet__old', 'color'), valueOf('.sheet__note', 'color'), valueOf(cell, 'color') ?? valueOf('.sheet', 'color')]

    expect(inks.map(ink => contrastRatio(resolveColor(ink!, theme)!, ground)).filter(ratio => ratio < BODY_TEXT_RATIO)).toEqual([])
  })
})
