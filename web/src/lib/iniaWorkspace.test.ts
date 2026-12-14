import { afterEach, describe, expect, it, vi } from 'vitest'
import { CHANGE_FLASH_CLASS, firstChangeMark, placeRequest, renderedElement, showChange, whereOf } from './iniaWorkspace'

describe('placeRequest', () => {
  it('sends a source page as its document and the page of the file', () => {
    const page = { documentId: 'doc-1', documentName: 'Annual Report.pdf', page: 81 }

    expect(placeRequest({ quote: ' $421.6m ', paragraphId: 'p1', page })).toEqual({ documentId: 'doc-1', page: 81, quote: '$421.6m' })
  })

  it('sends a selection in the report as its paragraph', () => {
    expect(placeRequest({ quote: 'net capital', paragraphId: 'p1' })).toEqual({ paragraphId: 'p1', quote: 'net capital' })
  })

  it.each([
    ['no place', null],
    ['a selection outside any paragraph', { quote: 'net capital', paragraphId: null }],
    ['an empty selection', { quote: '  ', paragraphId: 'p1' }],
  ])('sends no place for %s', (_, place) => {
    expect(placeRequest(place)).toBeNull()
  })
})

describe('going to a change', () => {
  afterEach(() => {
    document.body.innerHTML = ''
    vi.restoreAllMocks()
  })

  const paragraph = (html: string) => {
    const element = document.body.appendChild(document.createElement('div'))
    element.id = 'subsection-p1'
    element.innerHTML = html
    return element
  }

  it('waits frame by frame until the paragraph renders', async () => {
    let frames = 0
    const nextFrame = async () => {
      frames++
      if (frames === 3) {
        paragraph('<p>Net capital.</p>')
      }
    }

    const found = await renderedElement('subsection-p1', nextFrame)

    expect(found?.id).toBe('subsection-p1')
    expect(frames).toBe(3)
  })

  it('stops waiting after the bound when the paragraph never renders', async () => {
    const nextFrame = vi.fn(async () => {})

    expect(await renderedElement('subsection-p1', nextFrame, 5)).toBeNull()
    expect(nextFrame).toHaveBeenCalledTimes(5)
  })

  it('scrolls the first change mark, not the paragraph top, into the middle of the view and highlights it', () => {
    const shown = paragraph('<div class="change-marks"><p>A long paragraph that runs on. Net capital was <del>$421.6m</del><ins>$412.6m</ins>.</p></div>')
    const scrolled = vi.spyOn(Element.prototype, 'scrollIntoView')

    const target = showChange(shown)

    expect(target.tagName).toBe('DEL')
    expect(scrolled).toHaveBeenCalledTimes(1)
    expect(scrolled.mock.contexts[0]).toBe(target)
    expect(scrolled).toHaveBeenCalledWith({ behavior: 'smooth', block: 'center' })
    expect(target.classList).toContain(CHANGE_FLASH_CLASS)
  })

  it('falls back to the paragraph when it shows no change mark', () => {
    const shown = paragraph('<p>Net capital was <ins>$412.6m</ins>.</p>')

    expect(firstChangeMark(shown)).toBe(shown)
  })
})

describe('whereOf', () => {
  it('names a place by the plain text of its section and subheading', () => {
    expect(whereOf('Capital <em>Adequacy</em>', '<p>Net  capital</p>')).toBe('Capital Adequacy · Net capital')
    expect(whereOf('Capital Adequacy', null)).toBe('Capital Adequacy')
    expect(whereOf('', '')).toBeNull()
  })
})
