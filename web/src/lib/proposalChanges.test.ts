import { describe, expect, it } from 'vitest'
import type { ChangeView } from './proposalChanges'
import { additionOf, changesAFigure, figureChangeOf, likeness, markChanges, sourceReferencesOf, WHOLE_REPLACEMENT_BELOW } from './proposalChanges'
import { renderContent } from './renderContent'

const LABELS = { removed: 'removed:', added: 'added:' }
const marked = (before: string, after: string, view: ChangeView = 'changes') => {
  const host = document.createElement('div')
  host.innerHTML = markChanges(before, after, LABELS, view)
  return host
}
const PLEDGE = 'Pledge by the Borrower to the Lender that they will not incur additional debt without the prior written approval of the Lender.'
const REWRITTEN = "The Borrower and the partners pledge not to take on more debt without the Lender's prior written approval."
const shownText = (element: Element) => element.textContent!.replace('removed: ', '').replace('added: ', '')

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

  it('keeps the direction and language marks of right-to-left text as the report shows them', () => {
    const before = renderContent('<table><tbody><tr><td><span dir="rtl" lang="ar">شركة المثال</span></td><td>40%</td></tr></tbody></table>')
    const after = renderContent('<table><tbody><tr><td><span dir="rtl" lang="ar">شركة المثال</span></td><td>45%</td></tr></tbody></table>')

    const span = marked(before, after).querySelector('td span')!
    expect(span.getAttribute('dir')).toBe('rtl')
    expect(span.getAttribute('lang')).toBe('ar')
    expect(span.textContent).toBe('شركة المثال')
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

describe('readable change marks', () => {
  it('shows a mostly rewritten sentence whole: the old one struck through, then the new one, with nothing interleaved', () => {
    const host = marked(`<p>${PLEDGE}</p>`, `<p>${REWRITTEN}</p>`)

    expect(likeness(PLEDGE, REWRITTEN)).toBeLessThan(WHOLE_REPLACEMENT_BELOW)
    const dels = host.querySelectorAll('del')
    const inses = host.querySelectorAll('ins')
    expect(dels).toHaveLength(1)
    expect(inses).toHaveLength(1)
    expect(dels[0]!.classList).toContain('change-whole')
    expect(shownText(dels[0]!)).toBe(PLEDGE)
    expect(inses[0]!.classList).toContain('change-whole')
    expect(shownText(inses[0]!)).toBe(REWRITTEN)
    expect(dels[0]!.compareDocumentPosition(inses[0]!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it('marks a small edit word by word, with the changed figure as one token', () => {
    const host = marked('<p>Loan Amount USD 200,000</p>', '<p>Loan Amount USD 250,000</p>')

    expect(host.querySelector('del')!.textContent).toBe('removed: 200,000')
    expect(host.querySelector('ins')!.textContent).toBe('added: 250,000')
    expect(host.querySelector('.change-whole')).toBeNull()
    expect(host.querySelector('p')!.textContent).toBe('Loan Amount USD removed: 200,000added: 250,000')
  })

  it('highlights the changed figure inside a whole replacement, and leaves the sentences around it alone', () => {
    const host = marked(
      `<p>The loan is unsecured. ${PLEDGE} The rate is fixed.</p>`,
      "<p>The loan is unsecured. The Borrower pledges not to borrow more than USD 250,000 without the Lender's written approval. The rate is fixed.</p>",
    )

    expect(shownText(host.querySelector('del.change-whole')!)).toBe(PLEDGE)
    const added = host.querySelector('ins.change-whole')!
    expect(shownText(added)).toBe("The Borrower pledges not to borrow more than USD 250,000 without the Lender's written approval.")
    expect(added.querySelector('mark.change-figure')!.textContent).toBe('250,000')
    expect(host.querySelector('p')!.textContent!.startsWith('The loan is unsecured. ')).toBe(true)
    expect(host.querySelector('p')!.textContent!.endsWith(' The rate is fixed.')).toBe(true)
  })

  it('joins a short unchanged run between two edits into one deletion and one insertion', () => {
    const host = marked('<p>The firm held a loan in the bank.</p>', '<p>The firm kept a note in the bank.</p>')

    expect(host.querySelectorAll('del')).toHaveLength(1)
    expect(host.querySelectorAll('ins')).toHaveLength(1)
    expect(host.querySelector('del')!.textContent).toBe('removed: held a loan')
    expect(host.querySelector('ins')!.textContent).toBe('added: kept a note')
  })

  it('shows the new text without removed words, and the original as it is today', () => {
    const before = `<p>Loan Amount USD 200,000. ${PLEDGE}</p>`
    const after = `<p>Loan Amount USD 250,000. ${REWRITTEN}</p>`

    const asNew = marked(before, after, 'new')
    expect(asNew.querySelector('del')).toBeNull()
    expect(asNew.querySelector('p')!.textContent).toBe(`Loan Amount USD added: 250,000. added: ${REWRITTEN}`)
    expect(marked(before, after, 'original').innerHTML).toBe(before)
  })

  it('keeps each table cell and each bullet a unit of its own', () => {
    const host = marked(
      '<table><tbody><tr><td>USD 200,000</td><td>Fixed</td></tr></tbody></table><ul><li>Paid monthly</li><li>Secured</li></ul>',
      '<table><tbody><tr><td>USD 250,000</td><td>Floating rate</td></tr></tbody></table><ul><li>Paid monthly</li><li>Unsecured</li></ul>',
    )

    const cells = host.querySelectorAll('td')
    expect(cells).toHaveLength(2)
    expect(cells[0]!.querySelector('del')!.textContent).toBe('removed: 200,000')
    expect(shownText(cells[1]!.querySelector('del.change-whole')!)).toBe('Fixed')
    expect(shownText(cells[1]!.querySelector('ins.change-whole')!)).toBe('Floating rate')
    const bullets = host.querySelectorAll('li')
    expect(bullets).toHaveLength(2)
    expect(bullets[0]!.querySelector('del, ins')).toBeNull()
    expect(bullets[1]!.querySelector('ins')).not.toBeNull()
  })

  it('splits right-to-left text into its sentences and marks only the changed figure', () => {
    const host = marked('<p>يجب على المقترض سداد القرض. المبلغ 200,000 دولار.</p>', '<p>يجب على المقترض سداد القرض. المبلغ 250,000 دولار.</p>')

    expect(host.querySelector('del')!.textContent).toBe('removed: 200,000')
    expect(host.querySelector('ins')!.textContent).toBe('added: 250,000')
    expect(host.querySelector('p')!.textContent).toBe('يجب على المقترض سداد القرض. المبلغ removed: 200,000added: 250,000 دولار.')
  })

  it('keeps a citation whole inside a whole replacement, and highlights its figure', () => {
    const host = marked(`<p>${PLEDGE}</p>`, '<p>The Borrower may borrow up to <fact id="c0">$5.0m</fact> more with no approval.</p>')

    const figure = host.querySelector('ins.change-whole mark.change-figure fact')!
    expect(figure.getAttribute('id')).toBe('c0')
    expect(host.querySelectorAll('fact')).toHaveLength(1)
  })

  it.each([
    ['Net debt was approx. 3.5x EBITDA at year end.', 'Leverage stood near four times earnings when the books closed.'],
    ['Acme Co. Ltd lent the money to the group.', 'The group borrowed from a bank in London.'],
    ['Costs such as rent, e.g. the London office, rose.', 'Overheads climbed across every site.'],
    ['Mr. Smith signed vs. the board in No. 4 Street.', 'The board signed the papers itself.'],
  ])('keeps a sentence with an abbreviation one unit: %s', (before, after) => {
    const host = marked(`<p>${before}</p>`, `<p>${after}</p>`)

    expect(host.querySelectorAll('del')).toHaveLength(1)
    expect(shownText(host.querySelector('del.change-whole')!)).toBe(before)
    expect(shownText(host.querySelector('ins.change-whole')!)).toBe(after)
  })

  it('still splits at a sentence end followed by a capital', () => {
    const host = marked('<p>Net debt was low. Revenue rose by a tenth.</p>', '<p>Net debt was low. Sales fell sharply in every region.</p>')

    expect(host.querySelector('p')!.textContent!.startsWith('Net debt was low. ')).toBe(true)
    expect(shownText(host.querySelector('del.change-whole')!)).toBe('Revenue rose by a tenth.')
  })

  it('shows a fully rewritten paragraph of 14 sentences as whole replacements, quickly', () => {
    const before = Array.from({ length: 14 }, (_, index) => `The borrower reported revenue growth of ${index + 3} percent across the northern division during this year, as its annual report states plainly.`)
    const after = Array.from({ length: 14 }, (_, index) => `Management now expects weaker margins, because input prices keep climbing in region ${index + 40}.`)
    const beforeHtml = `<p>${before.join(' ')}</p>`
    expect(beforeHtml.length).toBeGreaterThan(1500)
    expect(beforeHtml.length).toBeLessThan(2100)

    const started = performance.now()
    const host = marked(beforeHtml, `<p>${after.join(' ')}</p>`)
    const elapsed = performance.now() - started

    expect(elapsed).toBeLessThan(50)
    expect(Array.from(host.querySelectorAll('del.change-whole'), shownText)).toEqual(before)
    expect(host.querySelectorAll('del:not(.change-whole)')).toHaveLength(0)
  })

  it('compares a clause too long for characters word by word, so a one-figure edit stays one figure mark', () => {
    const clause = (multiple: string) =>
      `The Borrower shall ensure that the ratio of Consolidated Net Debt to Consolidated EBITDA in respect of any Relevant Period shall not exceed ${multiple}:1, where Consolidated Net Debt means the aggregate amount of all obligations of members of the Group for or in respect of Borrowing, ` +
      'including any amount raised under any note purchase facility or the issue of bonds, notes, debentures, loan stock or any similar instrument, any amount raised pursuant to any issue of shares which are expressed to be redeemable, ' +
      'any receivables sold or discounted other than on a non-recourse basis, and the amount of any liability in respect of any lease or hire purchase contract which would be treated as a finance or capital lease in accordance with the Accounting Principles, ' +
      'but excluding any such obligations to any other member of the Group and deducting the aggregate amount of freely available cash and cash equivalent investments held by any member of the Group at that time, ' +
      'and so that no amount shall be included or excluded more than once in the calculation of that ratio for any purpose under this Agreement or any other Finance Document.'
    const before = clause('3.5x')
    expect(before.length).toBeGreaterThan(1100)

    const host = marked(`<p>${before}</p>`, `<p>${clause('4.0x')}</p>`)

    expect(host.querySelector('.change-whole')).toBeNull()
    expect(Array.from(host.querySelectorAll('del, ins'), element => element.textContent)).toEqual(['removed: 3.5x', 'added: 4.0x'])
  })

  it('keeps a sentence end after "etc." before a capital, and joins it before a lowercase word', () => {
    const split = marked('<p>We paid rent, rates etc. The bank lent more.</p>', '<p>We paid rent, rates etc. Sales fell sharply in every region.</p>')
    expect(split.querySelector('p')!.textContent!.startsWith('We paid rent, rates etc. ')).toBe(true)
    expect(shownText(split.querySelector('del.change-whole')!)).toBe('The bank lent more.')

    const joined = marked('<p>We paid rent, rates etc. and the bank lent more.</p>', '<p>Overheads climbed across every site in the year.</p>')
    expect(shownText(joined.querySelector('del.change-whole')!)).toBe('We paid rent, rates etc. and the bank lent more.')
  })

  it('lets no markup through from the text of a change', () => {
    const host = marked(`<p>${PLEDGE} &lt;img src=x onerror=alert(1)&gt;</p>`, `<p>${REWRITTEN} &lt;script&gt;alert(1)&lt;/script&gt; 9%</p>`)

    expect(host.querySelector('img, script')).toBeNull()
    expect(host.querySelector('del')!.textContent).toContain('<img src=x onerror=alert(1)>')
    expect(host.textContent).toContain('<script>alert(1)</script>')
    expect(Array.from(host.querySelectorAll('*'), element => element.localName).every(name => ['p', 'del', 'ins', 'span', 'mark'].includes(name))).toBe(true)
  })
})

describe('figures of a change', () => {
  it('names the figures the change removes and adds', () => {
    expect(figureChangeOf({ oldText: 'Ratio was 18.4% on $421.6m.', newText: 'Ratio was 18.0% on $412.6m.' })).toEqual({
      before: ['18.4%', '$421.6m'],
      after: ['18.0%', '$412.6m'],
    })
  })

  const TABLE = '<table><tr><td>FY27</td><td>49,646</td></tr></table>'

  it.each([
    ['a note after the old text', '<p>Revenue was 48,200.</p>', '<p>Revenue was 48,200.</p><p>At 3% growth it is 49,646.</p>', 'text'],
    ['words inside a sentence', 'Revenue rose 8%.', 'Revenue rose 8%, or 3% a year.', 'text'],
    ['a figure whose source mark is renumbered', '<p>It was <fact id="c0">8%</fact>.</p>', '<p>It was <fact id="c4">8%</fact>. It may rise.</p>', 'text'],
    ['a table', '<p>Revenue was 48,200.</p>', `<p>Revenue was 48,200.</p>${TABLE}`, 'table'],
    ['a table with a line over it', '<p>Revenue was 48,200.</p>', `<p>Revenue was 48,200.</p><p>Projection</p>${TABLE}`, 'textAndTable'],
    ['a row of a table that was there', TABLE, TABLE.replace('</table>', '<tr><td>FY28</td><td>51,135</td></tr></table>'), 'text'],
    ['a text where there was none', '', '<p>Revenue was 48,200.</p>', 'text'],
  ])('says what a change adds: %s', (_name, oldText, newText, addition) => {
    expect(additionOf({ oldText, newText })).toBe(addition)
  })

  it.each([
    ['replaces a figure', 'Revenue rose 8%.', 'Revenue rose 9%, or 3% a year.'],
    ['replaces a word', 'Funding was stable.', 'Funding fell 4%.'],
    ['removes a sentence', 'Revenue rose. Costs fell.', 'Revenue rose. Margins held at 5%.'],
    ['gives a figure another unit', 'Net debt was $4.', 'Net debt was $4 million.'],
    ['only changes the style', '<p>Revenue rose.</p>', '<p><strong>Revenue</strong> rose.</p>'],
  ])('names no addition where a change %s', (_name, oldText, newText) => {
    expect(additionOf({ oldText, newText })).toBeNull()
  })

  it('says whether a set changes a figure', () => {
    expect(changesAFigure([{ oldText: 'Revenue rose.', newText: 'Revenue rose sharply.' }])).toBe(false)
    expect(changesAFigure([{ oldText: 'Revenue rose 8%.', newText: 'Revenue rose 9%.' }])).toBe(true)
  })

  it('names each document page once, with every figure taken from it, and the figures from you in one reference', () => {
    expect(
      sourceReferencesOf({
        sources: [
          { figure: '$412.6m', fromYou: false, document: 'Regulatory filing.pdf', page: 14 },
          { figure: '4%', fromYou: true },
          { figure: '18.0%', fromYou: false, document: 'Regulatory filing.pdf', page: 14 },
          { figure: '$2.29bn', fromYou: false, document: 'Regulatory filing.pdf', page: 9 },
          { figure: '$412.6m', fromYou: false, document: 'Regulatory filing.pdf', page: 14 },
          { figure: '5%', fromYou: true, document: 'Ignored.pdf', page: 2 },
        ],
      }),
    ).toEqual([
      { fromYou: false, document: 'Regulatory filing.pdf', page: 14, figures: ['$412.6m', '18.0%'] },
      { fromYou: true, document: null, page: null, figures: ['4%', '5%'] },
      { fromYou: false, document: 'Regulatory filing.pdf', page: 9, figures: ['$2.29bn'] },
    ])
  })

  it('leaves out a figure that names neither you nor a document, and keeps a document with no page', () => {
    expect(
      sourceReferencesOf({
        sources: [
          { figure: '9%', fromYou: false, document: null, page: 4 },
          { figure: '8%', fromYou: false, document: '', page: null },
          { figure: '7%', fromYou: false, document: 'Annual report.pdf', page: null },
        ],
      }),
    ).toEqual([{ fromYou: false, document: 'Annual report.pdf', page: null, figures: ['7%'] }])
  })
})
