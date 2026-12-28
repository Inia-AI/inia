import { describe, expect, it } from 'vitest'
import { fullFileName, readableFileName, readableFileNames } from './fileName'

describe('fullFileName', () => {
  it('appends the extension when the stored name lacks it', () => {
    expect(fullFileName({ name: 'Topics_10_Pages', extension: '.pdf' })).toBe('Topics_10_Pages.pdf')
  })

  it('does not double the extension when the stored name already carries it', () => {
    expect(fullFileName({ name: 'CIS_Reg_Fmk_8_25v2.pdf', extension: '.pdf' })).toBe(
      'CIS_Reg_Fmk_8_25v2.pdf',
    )
  })

  it('matches the extension regardless of case', () => {
    expect(fullFileName({ name: 'REPORT.PDF', extension: '.pdf' })).toBe('REPORT.PDF')
    expect(fullFileName({ name: 'report.pdf', extension: '.PDF' })).toBe('report.pdf')
  })

  it('trims a trailing space off the stem, as the server composition does', () => {
    expect(fullFileName({ name: 'Report.pdf  ', extension: '.pdf' })).toBe('Report.pdf')
    expect(fullFileName({ name: 'Report  ', extension: '.pdf' })).toBe('Report.pdf')
  })

  it('returns the name unchanged when there is no extension', () => {
    expect(fullFileName({ name: 'no_extension', extension: '' })).toBe('no_extension')
    expect(fullFileName({ name: 'no_extension', extension: undefined })).toBe('no_extension')
  })

  it('does not mistake a name that merely contains the extension for one that ends in it', () => {
    expect(fullFileName({ name: 'pdf_summary', extension: '.pdf' })).toBe('pdf_summary.pdf')
  })
})

describe('readableFileName', () => {
  const ID = '3f0c9a52-7d14-4be8-9f27-61c0b8a4e2d5'

  it('drops the id a run adds at the end of a file name, and nothing else', () => {
    expect(readableFileName(`Credit model-${ID}.xlsx`)).toBe('Credit model.xlsx')
    expect(readableFileName(`Credit model_${ID.toUpperCase()}`)).toBe('Credit model')
    expect(readableFileName('Credit model-2027.xlsx')).toBe('Credit model-2027.xlsx')
    expect(readableFileName(`${ID}.xlsx`)).toBe(`${ID}.xlsx`)
    expect(readableFileName(`Model-${ID} v2.xlsx`)).toBe(`Model-${ID} v2.xlsx`)
  })

  it('keeps the full names of two files that would read the same', () => {
    const other = `Credit model-${ID.replace('3f', '4a')}.xlsx`

    expect([...readableFileNames([`Credit model-${ID}.xlsx`, other, `Peers-${ID}.xlsx`]).values()]).toEqual([`Credit model-${ID}.xlsx`, other, 'Peers.xlsx'])
  })
})
