import type { Citation } from '@/api/workflows/schema'
import type { ReportTurnCitation } from '@/api/reportConversation/schema'
import { escapeHtml } from '@/lib/escapeHtml'
import { renderAnswer } from '@/lib/renderContent'
import type { Translate } from '@/lib/iniaWorkspace'

export interface IniaAnswerSource {
  text: string
  citations: readonly ReportTurnCitation[]
  scope: string
  message: number
  t: Translate
}

const TOKEN_OPEN = '\uE000'
const TOKEN_CLOSE = '\uE001'
const TOKEN_CHARACTERS = /[\uE000\uE001]/g
const TOKEN = /\uE000(\d+)\uE001/g
const TABLE_OPEN = /<table>/g
const TABLE_CLOSE = /<\/table>/g
const NAME_MARKUP = /[`*]|\\(?=[[\]<!])/g

export const citationId = (scope: string, index: number) => `${scope}-cite-${index}`

const isResolved = (citation: ReportTurnCitation): citation is ReportTurnCitation & { pageId: string } => !!citation.pageId

export function answerCitations(scope: string, citations: readonly ReportTurnCitation[]): Citation[] {
  return citations.flatMap((citation, index) =>
    isResolved(citation)
      ? [
          {
            id: citationId(scope, index),
            sources: [
              {
                type: 'Document' as const,
                citedText: citation.quote,
                documentId: citation.documentId ?? undefined,
                documentName: citation.document,
                pageId: citation.pageId,
                pageNumber: citation.pageNumber ?? citation.page,
                filePageNumber: citation.filePageNumber ?? undefined,
              },
            ],
          },
        ]
      : [],
  )
}

const placeAsWritten = (text: string): string => {
  const at = text.lastIndexOf('(')
  return at < 0 ? '' : text.slice(at).replace(NAME_MARKUP, '')
}

const citationHtml = (citation: ReportTurnCitation, index: number, { scope, t }: IniaAnswerSource): string => {
  const quoted = escapeHtml(t('shared.inia.answer.quoted', { quote: citation.quote }))
  if (isResolved(citation)) {
    return `<fact id="${escapeHtml(citationId(scope, index))}">${quoted}</fact>`
  }
  return `${quoted} ${escapeHtml(placeAsWritten(citation.text))}`
}

export function renderIniaAnswer(source: IniaAnswerSource): string {
  let text = source.text.replace(TOKEN_CHARACTERS, '')
  let from = 0
  source.citations.forEach((citation, index) => {
    const at = citation.text ? text.indexOf(citation.text, from) : -1
    if (at < 0) {
      return
    }
    const token = `${TOKEN_OPEN}${index}${TOKEN_CLOSE}`
    text = text.slice(0, at) + token + text.slice(at + citation.text.length)
    from = at + token.length
  })

  let table = 0
  return renderAnswer(text)
    .replace(TOKEN, (_, index: string) => {
      const citation = source.citations[Number(index)]
      return citation ? citationHtml(citation, Number(index), source) : ''
    })
    .replace(TABLE_OPEN, () => {
      table += 1
      const name = escapeHtml(source.t('shared.inia.answer.table', { number: table, message: source.message }))
      return `<div class="inia-answer-table" role="region" tabindex="0" aria-label="${name}"><table>`
    })
    .replace(TABLE_CLOSE, '</table></div>')
}
