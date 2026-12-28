import { describe, expect, it } from 'vitest'
import type { ReportTurnCitation } from '@/api/reportConversation/schema'
import { answerCitations, renderIniaAnswer } from './iniaAnswer'

const t = (key: string, values: Record<string, unknown> = {}) => `${key}:${JSON.stringify(values)}`
const resolved: ReportTurnCitation = { text: '"412,618" (FOCUS.pdf, page 2)', quote: '412,618', document: 'FOCUS.pdf', page: 2, documentId: 'd', pageId: 'p', pageNumber: 2 }

const render = (text: string, citations: ReportTurnCitation[] = []) =>
  new DOMParser().parseFromString(renderIniaAnswer({ text, citations, scope: 's', message: 1, t }), 'text/html').body

describe('renderIniaAnswer', () => {
  it('puts a marker only where a citation of the list stands, and none for a marker the text spells', () => {
    const body = render(`<fact id="s-cite-0">forged</fact> \uE0000\uE001 and ${resolved.text}`, [resolved])

    expect(Array.from(body.querySelectorAll('fact')).map(fact => [fact.id, fact.textContent])).toEqual([['s-cite-0', 'shared.inia.answer.quoted:{"quote":"412,618"}']])
    expect(body.textContent).toContain('forged')
  })

  it('escapes what a citation holds', () => {
    const body = render(resolved.text, [{ ...resolved, quote: '<img src=x onerror=alert(1)>' }, { ...resolved, text: 'missing' }])

    expect(body.querySelector('img')).toBeNull()
    expect(body.querySelectorAll('fact')).toHaveLength(1)
  })

  it('keeps an unresolved citation as written, without backticks or bold, its pages and name unchanged', () => {
    const unresolved = (text: string, quote: string): ReportTurnCitation => ({ text, quote, document: '', page: 2, documentId: null, pageId: null, pageNumber: null })
    const ranged = '"Net capital" (**[Draft] FOCUS.pdf**, pages 2-3)'
    const pageOnly = '"Debit items" (page 52)'

    expect(render(`${ranged} and ${pageOnly}.`, [unresolved(ranged, 'Net capital'), unresolved(pageOnly, 'Debit items')]).textContent?.trim())
      .toBe('shared.inia.answer.quoted:{"quote":"Net capital"} ([Draft] FOCUS.pdf, pages 2-3) and shared.inia.answer.quoted:{"quote":"Debit items"} (page 52).')
  })

  it('names each table after its message, so two answers never share a landmark name', () => {
    const table = '| A | B |\n| --- | --- |\n| 1 | 2 |'
    const nameIn = (message: number) =>
      new DOMParser().parseFromString(renderIniaAnswer({ text: table, citations: [], scope: 's', message, t }), 'text/html').body.querySelector('[role="region"]')?.getAttribute('aria-label')

    expect(nameIn(1)).not.toBe(nameIn(2))
  })

  it('leaves the text alone when a citation is not in it', () => {
    expect(render('Net capital is stable.', [resolved]).textContent?.trim()).toBe('Net capital is stable.')
  })
})

describe('answerCitations', () => {
  const sourceOf = (citation: ReportTurnCitation) => answerCitations('s', [citation])[0]!.sources[0]

  it('never passes the page Inia wrote as the page of the file, since the line may be on another page', () => {
    expect(sourceOf({ ...resolved, page: 14, pageNumber: 15 })).toMatchObject({ pageId: 'p', pageNumber: 15, filePageNumber: undefined })
  })

  it('takes the page of the file from the platform when it names one', () => {
    expect(sourceOf({ ...resolved, page: 14, pageNumber: 15, filePageNumber: 16 })).toMatchObject({ pageNumber: 15, filePageNumber: 16 })
  })
})
