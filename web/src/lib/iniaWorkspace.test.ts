import { describe, expect, it } from 'vitest'
import { placeRequest, whereOf } from './iniaWorkspace'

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

describe('whereOf', () => {
  it('names a place by the plain text of its section and subheading', () => {
    expect(whereOf('Capital <em>Adequacy</em>', '<p>Net  capital</p>')).toBe('Capital Adequacy · Net capital')
    expect(whereOf('Capital Adequacy', null)).toBe('Capital Adequacy')
    expect(whereOf('', '')).toBeNull()
  })
})
