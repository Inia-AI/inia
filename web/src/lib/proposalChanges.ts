import { escapeHtml } from '@/lib/escapeHtml'
import { textWithoutSources } from '@/lib/factText'
import { renderContent } from '@/lib/renderContent'
import type { ReportProposalItem } from '@/api/reportConversation/schema'

type TokenKind = 'text' | 'tag'

interface Token {
  key: string
  html: string
  text: string
  kind: TokenKind
}

export interface ChangeLabels {
  removed: string
  added: string
}

const WHOLE_ELEMENTS = new Set(['fact', 'fact_source', 'cited-text', 'img', 'br', 'hr'])
const VOID_ELEMENTS = new Set(['img', 'br', 'hr', 'col'])
const MAX_COMPARED_PAIRS = 1_500_000
const WORD_BOUNDARY = /(\s+|[,;:!?()]|\.(?!\d))/
const FIGURE = /[$£€]?\d[\d,]*(?:\.\d+)?(?:\s?(?:%|bn|m|k|x|times|million|billion|thousand)\b|%)?/gi

const openTag = (element: Element): string =>
  `<${element.localName}${Array.from(element.attributes)
    .map(attribute => ` ${attribute.name}="${escapeHtml(attribute.value)}"`)
    .join('')}>`

const textToken = (text: string): Token => ({ key: text, html: escapeHtml(text), text, kind: 'text' })

function tokensOf(html: string): Token[] {
  const tokens: Token[] = []
  const walk = (node: Node) => {
    if (node.nodeType === Node.TEXT_NODE) {
      ;(node.textContent ?? '').split(WORD_BOUNDARY).filter(Boolean).forEach(piece => tokens.push(textToken(piece)))
      return
    }
    if (!(node instanceof Element)) {
      return
    }
    const name = node.localName
    if (WHOLE_ELEMENTS.has(name)) {
      tokens.push({ key: node.outerHTML, html: node.outerHTML, text: textWithoutSources(node), kind: 'text' })
      return
    }
    const open = openTag(node)
    tokens.push({ key: open, html: open, text: '', kind: 'tag' })
    node.childNodes.forEach(walk)
    if (!VOID_ELEMENTS.has(name)) {
      tokens.push({ key: `</${name}>`, html: `</${name}>`, text: '', kind: 'tag' })
    }
  }
  new DOMParser().parseFromString(html, 'text/html').body.childNodes.forEach(walk)
  return tokens
}

type Step = { op: '=' | '-' | '+'; token: Token }

function diffMiddle(before: Token[], after: Token[]): Step[] {
  if (before.length * after.length > MAX_COMPARED_PAIRS) {
    return [...before.map(token => ({ op: '-' as const, token })), ...after.map(token => ({ op: '+' as const, token }))]
  }
  const width = after.length + 1
  const common = new Uint32Array((before.length + 1) * width)
  for (let i = before.length - 1; i >= 0; i--) {
    for (let j = after.length - 1; j >= 0; j--) {
      common[i * width + j] =
        before[i]!.key === after[j]!.key
          ? common[(i + 1) * width + j + 1]! + 1
          : Math.max(common[(i + 1) * width + j]!, common[i * width + j + 1]!)
    }
  }
  const steps: Step[] = []
  let i = 0
  let j = 0
  while (i < before.length || j < after.length) {
    if (i < before.length && j < after.length && before[i]!.key === after[j]!.key) {
      steps.push({ op: '=', token: after[j]! })
      i++
      j++
    } else if (j < after.length && (i === before.length || common[i * width + j + 1]! >= common[(i + 1) * width + j]!)) {
      steps.push({ op: '+', token: after[j]! })
      j++
    } else {
      steps.push({ op: '-', token: before[i]! })
      i++
    }
  }
  return steps
}

function diffTokens(before: Token[], after: Token[]): Step[] {
  let start = 0
  while (start < before.length && start < after.length && before[start]!.key === after[start]!.key) {
    start++
  }
  let end = 0
  while (end < before.length - start && end < after.length - start && before[before.length - 1 - end]!.key === after[after.length - 1 - end]!.key) {
    end++
  }
  const same = (tokens: Token[]) => tokens.map(token => ({ op: '=' as const, token }))
  return [
    ...same(after.slice(0, start)),
    ...diffMiddle(before.slice(start, before.length - end), after.slice(start, after.length - end)),
    ...same(after.slice(after.length - end)),
  ]
}

const isSpace = (step: Step) => step.op === '=' && step.token.kind === 'text' && /^\s+$/.test(step.token.text)

function wrapped(tag: 'del' | 'ins', label: string, tokens: Token[]): string {
  let html = ''
  let open = false
  let labelled = false
  for (const token of tokens) {
    if (token.kind === 'tag') {
      html += open ? `</${tag}>${token.html}` : token.html
      open = false
      continue
    }
    if (!open && /^\s+$/.test(token.text)) {
      html += tag === 'ins' ? token.html : ''
      continue
    }
    if (!open) {
      html += `<${tag}>${labelled ? '' : `<span class="sr-only">${escapeHtml(label)} </span>`}`
      open = true
      labelled = true
    }
    html += tag === 'del' ? escapeHtml(token.text) : token.html
  }
  return open ? `${html}</${tag}>` : html
}

export function markChanges(currentHtml: string, proposedHtml: string, labels: ChangeLabels): string {
  const steps = diffTokens(tokensOf(currentHtml), tokensOf(proposedHtml))
  let html = ''
  let removed: Token[] = []
  let added: Token[] = []
  const flush = () => {
    html += wrapped('del', labels.removed, removed) + wrapped('ins', labels.added, added)
    removed = []
    added = []
  }
  steps.forEach((step, index) => {
    const changeBefore = index > 0 && steps[index - 1]!.op !== '='
    const changeAfter = index < steps.length - 1 && steps[index + 1]!.op !== '='
    if (isSpace(step) && changeBefore && changeAfter) {
      removed.push(step.token)
      added.push(step.token)
      return
    }
    if (step.op === '=') {
      flush()
      html += step.token.html
    } else if (step.op === '-') {
      if (step.token.kind === 'text') {
        removed.push(step.token)
      }
    } else {
      added.push(step.token)
    }
  })
  flush()
  return html
}

export const plainTextOf = (content: string | null | undefined): string =>
  textWithoutSources(new DOMParser().parseFromString(renderContent(content), 'text/html').body).replace(/\s+/g, ' ').trim()

const figuresIn = (text: string): string[] => text.match(FIGURE) ?? []

function without(figures: string[], others: string[]): string[] {
  const left = [...others]
  return figures.filter(figure => {
    const at = left.indexOf(figure)
    if (at >= 0) {
      left.splice(at, 1)
      return false
    }
    return true
  })
}

export interface FigureChange {
  before: string[]
  after: string[]
}

export function figureChangeOf(item: Pick<ReportProposalItem, 'oldText' | 'newText'>): FigureChange {
  const before = figuresIn(plainTextOf(item.oldText))
  const after = figuresIn(plainTextOf(item.newText))
  return { before: without(before, after), after: without(after, before) }
}

export const changesAFigure = (items: readonly Pick<ReportProposalItem, 'oldText' | 'newText'>[]): boolean =>
  items.some(item => {
    const change = figureChangeOf(item)
    return change.before.length > 0 || change.after.length > 0
  })

export type PlaceKind = 'fromYou' | 'fromDocument' | 'reworded'

export const placeKindOf = (item: Pick<ReportProposalItem, 'sources'>): PlaceKind => {
  if (item.sources.some(source => source.fromYou)) {
    return 'fromYou'
  }
  return item.sources.some(source => source.document) ? 'fromDocument' : 'reworded'
}
