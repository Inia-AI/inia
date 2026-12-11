import { describe, expect, it } from 'vitest'
import { changesAFigure, figureChangeOf, markChanges, placeKindOf } from './proposalChanges'

const LABELS = { removed: 'removed:', added: 'added:' }
const marked = (before: string, after: string) => {
  const host = document.createElement('div')
  host.innerHTML = markChanges(before, after, LABELS)
  return host
}

describe('markChanges', () => {
  it('marks removed words in del and added words in ins, each with hidden text', () => {
    const host = marked('<p>Headroom was $307.0m in the year.</p>', '<p>Headroom was $298.0m in the year.</p>')

    const del = host.querySelector('del')!
    const ins = host.querySelector('ins')!
    expect(del.textContent).toBe('removed: $307.0m')
    expect(ins.textContent).toBe('added: $298.0m')
    expect(del.querySelector('.sr-only')!.textContent).toBe('removed: ')
    expect(ins.querySelector('.sr-only')!.textContent).toBe('added: ')
    expect(host.querySelector('p')!.textContent).toBe('Headroom was removed: $307.0madded: $298.0m in the year.')
  })

  it('keeps a citation whole, so the added one still opens its source and the removed one shows as text', () => {
    const host = marked(
      '<p>Net capital was <fact id="c0">$421.6m</fact> at the year end.</p>',
      '<p>Net capital was <fact id="c0">$412.6m</fact> at the year end.</p>',
    )

    const added = host.querySelector('ins fact')!
    expect(added.getAttribute('id')).toBe('c0')
    expect(added.textContent).toBe('$412.6m')
    expect(host.querySelector('del fact')).toBeNull()
    expect(host.querySelector('del')!.textContent).toBe('removed: $421.6m')
    expect(host.querySelectorAll('fact')).toHaveLength(1)
  })

  it('takes the structure of the proposed text, keeping new emphasis outside the marks', () => {
    const host = marked('<p>Margin held.</p>', '<p>Margin held at <strong>12.4%</strong>.</p>')

    expect(host.querySelector('ins strong')).toBeNull()
    expect(host.querySelector('strong ins')!.textContent).toBe('12.4%')
    expect(host.querySelector('ins')!.textContent).toBe('added: at ')
    expect(host.querySelector('del')).toBeNull()
    expect(host.querySelectorAll('p')).toHaveLength(1)
  })

  it('marks nothing when the text is the same', () => {
    const host = marked('<p>Unchanged text.</p>', '<p>Unchanged text.</p>')

    expect(host.querySelector('del, ins')).toBeNull()
    expect(host.innerHTML).toBe('<p>Unchanged text.</p>')
  })
})

describe('figures of a change', () => {
  it('names the figures the change removes and adds', () => {
    expect(figureChangeOf({ oldText: 'Ratio was 18.4% on $421.6m.', newText: 'Ratio was 18.0% on $412.6m.' })).toEqual({
      before: ['18.4%', '$421.6m'],
      after: ['18.0%', '$412.6m'],
    })
  })

  it('says whether a set changes a figure', () => {
    expect(changesAFigure([{ oldText: 'Revenue rose.', newText: 'Revenue rose sharply.' }])).toBe(false)
    expect(changesAFigure([{ oldText: 'Revenue rose 8%.', newText: 'Revenue rose 9%.' }])).toBe(true)
  })

  it('takes the kind of a place from its sources', () => {
    expect(placeKindOf({ sources: [] })).toBe('reworded')
    expect(placeKindOf({ sources: [{ figure: '9%', fromYou: false, document: 'Annual report.pdf', page: 4 }] })).toBe('fromDocument')
    expect(placeKindOf({ sources: [{ figure: '9%', fromYou: true }] })).toBe('fromYou')
  })
})
