import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { EN } from '@/assets/locales/en'
import type { ReportProposalWorkbook } from '@/api/reportConversation/schema'
import type { WorkbookPreview as Preview } from '@/api/workflowReports/schema'
import { storyOf } from '@/lib/workbookStory'
import { readText } from '@/test/helpers/readText'
import { previewSheet, previewWith, quietSheet } from '@/test/helpers/workbookPreview'
import WorkbookPreview from './WorkbookPreview.vue'

const WORKBOOK: ReportProposalWorkbook = {
  documentId: 'wb-1',
  name: 'Example spread.xlsx',
  paragraphIds: [],
  checked: true,
  passed: true,
  recalculated: true,
  pendingDocumentId: 'wb-2',
  cells: [{ cell: 'Inputs!B3', oldValue: '0.02', newValue: '0.1' }],
  movedResultCount: 0,
  movedResults: [],
  keptCells: [],
}

const INPUTS = previewSheet('Inputs', {
  A1: 'Assumption',
  B1: 'Year 1',
  C1: 'Year 2',
  A2: 'Revenue',
  B2: { shown: '53,020', wasShown: '49,164', mark: 'moved', formula: 'B1*(1+B3)' },
  C2: '54,611',
  A3: 'Revenue growth',
  B3: { shown: '10%', wasShown: '2%', mark: 'edited' },
  C3: '3%',
  A4: 'Other income',
  B4: { shown: '385', wasShown: '410', mark: 'edited', wasFormula: 'SUM(C4:C8)' },
})
const RESULTS = previewSheet('Results', {
  A1: 'Cover',
  B1: 'FY2027',
  A5: 'DSCR',
  B5: { shown: '1.36x', wasShown: '1.13x', mark: 'moved', formula: 'B2/B3' },
  A6: 'Reserve',
  B6: { shown: '1.23', wasShown: '1.23', mark: 'moved' },
  A7: 'Yield',
  B7: '4.6%',
})

const listed: string[] = []
let wrapper: VueWrapper | null = null
const show = async (preview: Preview, workbook: Partial<ReportProposalWorkbook> = {}, stored = false) => {
  wrapper = mount(WorkbookPreview, {
    attachTo: document.body,
    props: { preview, story: storyOf({ ...WORKBOOK, ...workbook }), stored, onList: () => listed.push('list') },
    global: { plugins: [createI18n({ legacy: false, locale: 'en', messages: { en: EN }, missingWarn: false })] },
  })
  await flushPromises()
}

const all = (testId: string) => [...document.querySelectorAll<HTMLElement>(`[data-testid="${testId}"]`)]
const one = (testId: string) => all(testId)[0] ?? null
const cellAt = (place: string) => document.querySelector<HTMLElement>(`[data-place="${place}"]`)!
const focused = () => (document.activeElement as HTMLElement).dataset.place
const press = async (key: string, options: KeyboardEventInit = {}) => {
  document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...options }))
  await flushPromises()
}
const open = async (place: string) => {
  cellAt(place).click()
  await flushPromises()
}
const bar = () => [readText(one('workbook-preview-address')), readText(one('workbook-preview-cell'))]
const tab = (name: string) => all('workbook-preview-tab').find(candidate => candidate.textContent!.includes(name))!

afterEach(() => {
  listed.length = 0
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
})

describe('WorkbookPreview', () => {
  it('opens on the first cell Inia changed, with its address, its values and its formula in one line', async () => {
    await show(previewWith(quietSheet('Notes'), INPUTS, RESULTS))

    expect(tab('Inputs').getAttribute('aria-selected')).toBe('true')
    expect(bar()).toEqual(['B3', '2% → to 10%'])

    await open('2:2')
    expect(bar()).toEqual(['B2', '49,164 → to 53,020 =B1*(1+B3)'])

    await open('3:3')
    expect(bar()).toEqual(['C3', '3%'])
  })

  it('says a value was typed in where a formula stood, with the formula it replaced', async () => {
    await show(previewWith(INPUTS))
    await open('4:2')

    expect(bar()[1]).toBe('410 → to 385 =SUM(C4:C8) Typed in, not a formula')
    expect(readText(cellAt('4:2'))).toContain('*')
    expect(readText(one('workbook-preview-key'))).toBe('Changed by Inia Recalculated * Typed in, not a formula')
  })

  it('shows the old value above the new one in a changed cell, and says both and who changed it to a screen reader', async () => {
    await show(previewWith(INPUTS))

    expect(cellAt('3:2').getAttribute('aria-label')).toBe('10%, was 2%, changed by Inia')
    expect(cellAt('2:2').getAttribute('aria-label')).toBe('53,020, was 49,164, recalculated')
    expect(readText(cellAt('3:2').querySelector('del, s, [class*="was"]'))).toBe('2%')
    expect(cellAt('2:3').getAttribute('aria-label')).toBeNull()
  })

  it('says a result moved by less than the cell shows', async () => {
    await show(previewWith(INPUTS, RESULTS))
    tab('Results').click()
    await flushPromises()
    await open('6:2')

    expect(bar()[1]).toBe('1.23 Moved by less than the cell shows')
    expect(cellAt('6:2').getAttribute('aria-label')).toBe('1.23, recalculated')
  })

  it('says why a cell Inia changed reads the same: the stored values, or less than the cell shows', async () => {
    const same = previewSheet('Inputs', { A3: 'Margin', B3: { shown: '18.4%', wasShown: '18.4%', mark: 'edited' }, B4: { shown: '5.0%', wasShown: '5.0%', mark: 'edited' } })
    await show(previewWith(same), { cells: [{ cell: 'Inputs!$B$3', oldValue: '0.1841', newValue: '0.1844', oldShown: '18.4%', newShown: '18.4%' }] })

    expect(bar()[1]).toBe('18.4% 0.1841 → to 0.1844')
    expect(cellAt('3:2').getAttribute('aria-label')).toBe('18.4%, changed by Inia')
    await open('4:2')
    expect(bar()[1]).toBe('5.0% Changed by less than the cell shows')
  })

  it('does not call a result empty when the file stores none for its formula', async () => {
    const sheet = previewSheet('Inputs', { A3: 'Margin', B3: { wasShown: '18.4%', mark: 'edited', formula: 'B1/B2', wasFormula: 'B1/B4' }, B4: { shown: '5', mark: 'edited', formula: 'A1', wasFormula: 'A2' } })
    await show(previewWith(sheet))

    expect(bar()[1]).toBe('18.4% → to new value not known =B1/B4 =B1/B2 Not known until you open the file in Excel')
    expect(cellAt('3:2').getAttribute('aria-label')).toBe('new value not known, was 18.4%, changed by Inia, Not known until you open the file in Excel')
    await open('4:2')
    expect(bar()[1]).toBe('5 =A2 =A1')
  })

  it('marks a cell the recalculation could not calculate, and never says its value is known', async () => {
    await show(previewWith(INPUTS, RESULTS), { keptCells: [{ cell: 'Results!$B$7', value: '4.6%', calculated: '#NAME?' }] })
    tab('Results').click()
    await flushPromises()

    expect(readText(one('workbook-preview-key'))).toContain('? Not known until you open the file in Excel')
    expect(cellAt('7:2').getAttribute('aria-label')).toBe('4.6%, Not known until you open the file in Excel')
    await open('7:2')
    expect(bar()[1]).toBe('4.6% Not known until you open the file in Excel')
  })

  it("calls the moved results the ones Inia's file stores when the workbook was not recalculated", async () => {
    await show(previewWith(INPUTS), {}, true)

    expect(readText(one('workbook-preview-key'))).toContain("Result in Inia's file, not recalculated")
    expect(cellAt('2:2').getAttribute('aria-label')).toBe("53,020, was 49,164, result in Inia's file, not recalculated")
  })

  it("counts Inia's own changes on each tab, marks a sheet whose results moved, and opens the list for one it does not hold", async () => {
    await show(previewWith(quietSheet('Notes'), INPUTS, { ...RESULTS, hidden: true }, quietSheet('Ledger', { moved: 1200 })))

    expect(all('workbook-preview-tab').map(readText)).toEqual(['Notes', 'Inputs 2', 'Results hidden'])
    expect(all('workbook-preview-tab').map(candidate => candidate.getAttribute('aria-label'))).toEqual([
      'Notes, nothing changed on this sheet',
      'Inputs, 2 cells changed by Inia, 1 result moved',
      'Results, hidden in the workbook, 2 results moved',
    ])
    expect(all('workbook-preview-tab').map(candidate => !!candidate.querySelector('[data-testid="workbook-preview-moved"]'))).toEqual([false, false, true])

    const left = one('workbook-preview-unopened')!
    expect([readText(left), left.getAttribute('aria-label'), left.title]).toEqual(['Ledger', ...Array(2).fill('Ledger, 1,200 results moved, not shown here. See the list of changes')])
    left.click()
    expect(listed).toEqual(['list'])
    expect(tab('Inputs').getAttribute('aria-selected')).toBe('true')
  })

  it('folds the sheets where nothing changed into one count when there are many', async () => {
    await show(previewWith(INPUTS, ...Array.from({ length: 9 }, (_, index) => quietSheet(`Notes ${index}`))))

    expect(all('workbook-preview-tab')).toHaveLength(1)
    expect(readText(one('workbook-preview-folded'))).toBe('9 sheets with no change')
  })

  it('steps through the cells Inia changed, over the sheets, and says where it stands', async () => {
    const more = previewSheet('Terms', { A1: 'Margin', B1: { shown: '3.75%', wasShown: '3.25%', mark: 'edited' } })
    await show(previewWith(INPUTS, more))
    expect(readText(one('workbook-preview-at'))).toBe('Change 1 of 3')

    one('workbook-preview-previous')!.click()
    await flushPromises()

    expect(readText(one('workbook-preview-at'))).toBe('Change 3 of 3')
    expect(bar()[0]).toBe('B1')
    expect(readText(document.querySelector('[role="status"]'))).toBe('Terms, B1, 3.75%, was 3.25%, changed by Inia')

    one('workbook-preview-next')!.click()
    await flushPromises()
    expect(tab('Inputs').getAttribute('aria-selected')).toBe('true')
    expect(bar()[0]).toBe('B3')

    await open('1:1')
    expect(readText(one('workbook-preview-at'))).toBe('3 changes')
  })

  it('says how many changes it steps through when some are out of the rows shown, and shows no steps for one change', async () => {
    await show(previewWith({ ...INPUTS, edited: 40 }))
    expect(readText(one('workbook-preview-at'))).toBe('Change 1 of 2 shown')

    wrapper!.unmount()
    await show(previewWith(previewSheet('Inputs', { A1: 'Growth', B1: { shown: '10%', wasShown: '2%', mark: 'edited' } })))
    expect(one('workbook-preview-next')).toBeNull()
  })

  it('moves between cells with the arrow keys, Home and End, over a merged cell as one, with one cell in the tab order', async () => {
    const merged = { ...INPUTS, merges: ['B1:C1'] }
    await show(previewWith(merged))
    await open('2:2')
    expect(document.querySelectorAll('[data-place][tabindex="0"]')).toHaveLength(1)

    await press('ArrowRight')
    expect(focused()).toBe('2:3')
    await press('ArrowUp')
    expect(focused()).toBe('1:2')
    await press('Home')
    expect(focused()).toBe('1:1')
    await press('ArrowDown', { ctrlKey: true })
    expect(Number(focused()!.split(':')[0])).toBeGreaterThan(4)
    await press('Home', { ctrlKey: true })
    expect(focused()).toBe('1:1')
  })

  it('goes the way of the sheet with the arrow keys on a right-to-left one', async () => {
    await show(previewWith({ ...INPUTS, rightToLeft: true }))
    await open('2:2')

    await press('ArrowLeft')
    expect(focused()).toBe('2:3')
  })

  it('changes sheet with the arrow keys on the tabs, past one that cannot be opened', async () => {
    await show(previewWith(INPUTS, quietSheet('Notes'), RESULTS))
    tab('Inputs').focus()

    await press('ArrowRight')
    expect(document.activeElement).toBe(tab('Results'))
    expect(tab('Results').getAttribute('aria-selected')).toBe('true')
    expect(bar()[0]).toBe('B5')
  })

  it('says which rows and columns are left out, and opens the list of the changes on them', async () => {
    const long = {
      ...INPUTS,
      rowGaps: [{ first: 5, last: 90, edited: 0, moved: 12 }, { first: 91, last: 99, edited: 0, moved: 0 }],
      columnGaps: [{ first: 4, last: 4, edited: 0, moved: 0, hidden: true }, { first: 5, last: 9, edited: 1, moved: 0 }],
    }
    await show(previewWith(long))

    const gaps = all('workbook-sheet-gap')
    expect(gaps.map(readText)).toEqual(['Rows 5 to 90 are not shown, with 12 changed cells See the list of changes', 'Rows 91 to 99 are not shown'])
    expect(document.body.innerHTML).toContain('Column D is hidden in the workbook')
    const buttons = all('workbook-sheet-left-out')
    expect(buttons.map(readText)).toEqual(['E to I . Columns E to I are not shown, with 1 changed cell. See the list of changes', 'See the list of changes'])
    buttons.forEach(button => button.click())
    expect(listed).toEqual(['list', 'list'])
  })

  it('marks a number typed into an empty cell also where no other cell holds a formula, but not the heading of a new column', async () => {
    const filled = previewSheet('Ratios', { A4: 'Year', F4: '2026', G4: { shown: '2027', mark: 'edited' }, A6: 'Revenue', F6: '48,200', G6: { shown: '49,646', mark: 'edited' } })
    await show(previewWith(filled), {
      cells: [{ cell: 'Ratios!G4', newValue: '2027', column: '2027' }, { cell: 'Ratios!G6', newValue: '49646', newShown: '49,646', column: '2027' }],
      beside: [{ cell: 'Ratios!F4', shown: '2026', column: '2026' }, { cell: 'Ratios!F6', shown: '48,200', column: '2026' }],
    })

    expect([readText(cellAt('4:7')), readText(cellAt('6:7'))]).toEqual(['2027', '* 49,646'])
  })

  it('leaves out the empty side where every changed cell was empty, and marks the typed-in ones among formulas', async () => {
    const filled = previewSheet('Ratios', {
      A1: 'Revenue',
      A2: 'Depreciation',
      C1: { shown: '49,646', mark: 'edited', formula: 'B1*1.03' },
      C2: { shown: '1,290', mark: 'edited' },
    })
    await show(previewWith(filled), { cells: [{ cell: 'Ratios!C1', newValue: '49646', newFormula: 'B1*1.03' }, { cell: 'Ratios!C2', newValue: '1290' }] })

    expect(bar()[1]).toBe('49,646 =B1*1.03')
    await open('2:3')
    expect(bar()[1]).toBe('1,290 Typed in, not a formula')
  })
})
