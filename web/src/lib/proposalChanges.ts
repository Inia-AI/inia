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
  boundary: boolean
}

export interface ChangeLabels {
  removed: string
  added: string
}

export type ChangeView = 'changes' | 'new' | 'original'
export const CHANGE_VIEWS: readonly ChangeView[] = ['changes', 'new', 'original']

// Python difflib's get_close_matches cutoff: a sentence, bullet or cell whose old and new text are less alike than this shows as a
// whole replacement, the old text struck through above the new.
export const WHOLE_REPLACEMENT_BELOW = 0.75

const WHOLE_ELEMENTS = new Set(['fact', 'fact_source', 'cited-text', 'img', 'br', 'hr'])
const VOID_ELEMENTS = new Set(['img', 'br', 'hr', 'col'])
const BOUNDARY_ELEMENTS = new Set([
  'p', 'div', 'ul', 'ol', 'li', 'table', 'thead', 'tbody', 'tfoot', 'tr', 'td', 'th', 'caption',
  'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'blockquote', 'pre', 'br', 'hr',
])
const MAX_COMPARED_PAIRS = 1_500_000
const MAX_ALIGNED_UNITS = 10_000
// Character pairs one sentence pair may compare; a longer pair is compared word by word.
export const MAX_PAIR_WORK = 1_000_000
// Character pairs one paragraph may compare in all; the pairs past it show as whole replacements.
export const MAX_PARAGRAPH_WORK = 100_000_000
// A sentence end the segmenter finds after one of these is not one: "approx. 3.5x", "Acme Co. said". After "etc." only
// a following digit or lowercase letter continues the sentence.
const ABBREVIATION_END = /(?:^|[\s(])(?:approx|e\.g|i\.e|vs|cf|Co|Ltd|Inc|Corp|Mr|Mrs|Ms|Dr|St|No|Nos)\.\s*$/i
const CONTINUES_SENTENCE = /^\s*[\p{Ll}\d]/u
// A comma or full stop between two digits stays inside the number, so a figure is one token.
const WORD_BOUNDARY = /(\s+|[;:!?()،؛؟]|(?<!\d),|,(?!\d)|(?<!\d)\.|\.(?!\d))/
const FIGURE = /[$£€]?\d[\d,]*(?:\.\d+)?(?:\s?(?:%|bn|m|k|x|times|million|billion|thousand)\b|%)?/gi
const STARTS_AS_FIGURE = /^[$£€]?\d/
const WHOLE_CLASS = 'change-whole'
const FIGURE_CLASS = 'change-figure'
const KEY_SEPARATOR = '\u0000'
const sentences = new Intl.Segmenter(undefined, { granularity: 'sentence' })

const openTag = (element: Element): string =>
  `<${element.localName}${Array.from(element.attributes)
    .map(attribute => ` ${attribute.name}="${escapeHtml(attribute.value)}"`)
    .join('')}>`

const textToken = (text: string): Token => ({ key: text, html: escapeHtml(text), text, kind: 'text', boundary: false })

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
    const boundary = BOUNDARY_ELEMENTS.has(name)
    if (WHOLE_ELEMENTS.has(name)) {
      tokens.push({ key: node.outerHTML, html: node.outerHTML, text: textWithoutSources(node), kind: 'text', boundary })
      return
    }
    const open = openTag(node)
    tokens.push({ key: open, html: open, text: '', kind: 'tag', boundary })
    node.childNodes.forEach(walk)
    if (!VOID_ELEMENTS.has(name)) {
      tokens.push({ key: `</${name}>`, html: `</${name}>`, text: '', kind: 'tag', boundary })
    }
  }
  new DOMParser().parseFromString(html, 'text/html').body.childNodes.forEach(walk)
  return tokens
}

const isBlank = (token: Token) => token.kind === 'text' && /^\s+$/.test(token.text)
const isClosingTag = (token: Token) => token.kind === 'tag' && token.key.startsWith('</')
const htmlOf = (tokens: readonly Token[]) => tokens.map(token => token.html).join('')
const textOf = (tokens: readonly Token[]) => tokens.map(token => token.text).join('')

// A sentence, a bullet, a table cell, or one tag that opens or closes one of them.
interface Unit {
  tokens: Token[]
  key: string
  text: string
  structure: boolean
}

function endOfText(tokens: readonly Token[]): number {
  let end = tokens.length
  while (end > 0 && isBlank(tokens[end - 1]!)) {
    end--
  }
  return end
}

function unitOf(tokens: Token[], structure = false): Unit {
  const end = endOfText(tokens)
  return { tokens, key: tokens.slice(0, end).map(token => token.key).join(KEY_SEPARATOR), text: textOf(tokens).trim(), structure }
}

function sentencesOf(run: Token[]): Unit[] {
  if (run.length === 0) {
    return []
  }
  const text = textOf(run)
  const starts = new Set(
    Array.from(sentences.segment(text), segment => segment.index).filter(
      start => !CONTINUES_SENTENCE.test(text.slice(start)) && !ABBREVIATION_END.test(text.slice(0, start)),
    ),
  )
  const units: Unit[] = []
  let current: Token[] = []
  let offset = 0
  for (const token of run) {
    if (offset > 0 && starts.has(offset) && current.length > 0 && !isClosingTag(token)) {
      units.push(unitOf(current))
      current = []
    }
    current.push(token)
    offset += token.text.length
  }
  units.push(unitOf(current))
  return units
}

function unitsOf(tokens: Token[]): Unit[] {
  const units: Unit[] = []
  let run: Token[] = []
  for (const token of tokens) {
    if (token.boundary) {
      units.push(...sentencesOf(run), unitOf([token], true))
      run = []
    } else {
      run.push(token)
    }
  }
  return [...units, ...sentencesOf(run)]
}

type Step<T> = { op: '=' | '-' | '+'; item: T }

function diffMiddle<T>(before: T[], after: T[], keyOf: (item: T) => string): Step<T>[] {
  if (before.length * after.length > MAX_COMPARED_PAIRS) {
    return [...before.map(item => ({ op: '-' as const, item })), ...after.map(item => ({ op: '+' as const, item }))]
  }
  const beforeKeys = before.map(keyOf)
  const afterKeys = after.map(keyOf)
  const width = after.length + 1
  const common = new Uint32Array((before.length + 1) * width)
  for (let i = before.length - 1; i >= 0; i--) {
    for (let j = after.length - 1; j >= 0; j--) {
      common[i * width + j] =
        beforeKeys[i] === afterKeys[j]
          ? common[(i + 1) * width + j + 1]! + 1
          : Math.max(common[(i + 1) * width + j]!, common[i * width + j + 1]!)
    }
  }
  const steps: Step<T>[] = []
  let i = 0
  let j = 0
  while (i < before.length || j < after.length) {
    if (i < before.length && j < after.length && beforeKeys[i] === afterKeys[j]) {
      steps.push({ op: '=', item: after[j]! })
      i++
      j++
    } else if (j < after.length && (i === before.length || common[i * width + j + 1]! >= common[(i + 1) * width + j]!)) {
      steps.push({ op: '+', item: after[j]! })
      j++
    } else {
      steps.push({ op: '-', item: before[i]! })
      i++
    }
  }
  return steps
}

function diffBy<T>(before: T[], after: T[], keyOf: (item: T) => string): Step<T>[] {
  let start = 0
  while (start < before.length && start < after.length && keyOf(before[start]!) === keyOf(after[start]!)) {
    start++
  }
  let end = 0
  while (end < before.length - start && end < after.length - start && keyOf(before[before.length - 1 - end]!) === keyOf(after[after.length - 1 - end]!)) {
    end++
  }
  const same = (items: T[]) => items.map(item => ({ op: '=' as const, item }))
  return [
    ...same(after.slice(0, start)),
    ...diffMiddle(before.slice(start, before.length - end), after.slice(start, after.length - end), keyOf),
    ...same(after.slice(after.length - end)),
  ]
}

const diffTokens = (before: Token[], after: Token[]) => diffBy(before, after, token => token.key)

function commonLength(before: readonly string[], after: readonly string[]): number {
  let previous = new Uint32Array(after.length + 1)
  let row = new Uint32Array(after.length + 1)
  for (const item of before) {
    for (let j = 0; j < after.length; j++) {
      row[j + 1] = item === after[j] ? previous[j]! + 1 : Math.max(previous[j + 1]!, row[j]!)
    }
    ;[previous, row] = [row, previous]
  }
  return previous[after.length]!
}

/**
 * How alike two texts are: twice the length of their longest common subsequence of characters over the characters of
 * both. It has the form of Python difflib's ratio, which counts matching blocks instead.
 */
export function likeness(before: string, after: string): number {
  if (before.length + after.length === 0) {
    return 1
  }
  const byWord = before.length * after.length > MAX_COMPARED_PAIRS
  const left = byWord ? before.split(/\s+/) : [...before]
  const right = byWord ? after.split(/\s+/) : [...after]
  return (2 * commonLength(left, right)) / (left.length + right.length)
}

// Text only added, or only removed, never interleaves, so its word marks stay however little is alike.
const wordsOf = (unit: Unit) => unit.tokens.filter(token => token.kind === 'text' && !isBlank(token)).map(token => token.key)

// Shared words over the words of both, for units too long to compare character by character.
function wordLikeness(before: Unit, after: Unit): number {
  const left = wordsOf(before)
  const right = wordsOf(after)
  if (left.length + right.length === 0) {
    return 1
  }
  return left.length * right.length > MAX_COMPARED_PAIRS ? 0 : (2 * commonLength(left, right)) / (left.length + right.length)
}

function keepsWordMarks(before: Unit, after: Unit, byWord: boolean): number {
  if (before.structure || after.structure) {
    return 0
  }
  const alike = byWord ? wordLikeness(before, after) : likeness(before.text, after.text)
  if (alike >= WHOLE_REPLACEMENT_BELOW) {
    return alike
  }
  const beforeKeys = before.tokens.map(token => token.key)
  const afterKeys = after.tokens.map(token => token.key)
  const shorter = Math.min(beforeKeys.length, afterKeys.length)
  return beforeKeys.length * afterKeys.length <= MAX_COMPARED_PAIRS && commonLength(beforeKeys, afterKeys) === shorter ? WHOLE_REPLACEMENT_BELOW : 0
}

interface Budget {
  left: number
}

type Piece = { kind: 'pair'; before: Unit; after: Unit } | { kind: 'removed' | 'added'; unit: Unit }

// Pairs each changed unit with the new unit it became, in order, keeping the pairs that are most alike.
function aligned(removed: Unit[], added: Unit[], budget: Budget): Piece[] {
  const scored = (before: Unit, after: Unit) => {
    const byWord = before.text.length * after.text.length > MAX_PAIR_WORK
    const work = byWord ? before.tokens.length * after.tokens.length : before.text.length * after.text.length
    if (work > budget.left) {
      return 0
    }
    budget.left -= work
    return keepsWordMarks(before, after, byWord)
  }
  const scores = removed.length * added.length > MAX_ALIGNED_UNITS ? null : removed.map(before => added.map(after => scored(before, after)))
  const score = (i: number, j: number) => (scores ? scores[i]![j]! : 0)
  const best = Array.from({ length: removed.length + 1 }, () => new Float64Array(added.length + 1))
  for (let i = removed.length - 1; i >= 0; i--) {
    for (let j = added.length - 1; j >= 0; j--) {
      best[i]![j] = Math.max(best[i + 1]![j]!, best[i]![j + 1]!, score(i, j) > 0 ? score(i, j) + best[i + 1]![j + 1]! : 0)
    }
  }
  const pieces: Piece[] = []
  let gapRemoved: Piece[] = []
  let gapAdded: Piece[] = []
  const closeGap = () => {
    pieces.push(...gapRemoved, ...gapAdded)
    gapRemoved = []
    gapAdded = []
  }
  let i = 0
  let j = 0
  while (i < removed.length || j < added.length) {
    if (i < removed.length && j < added.length && score(i, j) > 0 && best[i]![j] === score(i, j) + best[i + 1]![j + 1]!) {
      closeGap()
      pieces.push({ kind: 'pair', before: removed[i]!, after: added[j]! })
      i++
      j++
    } else if (i < removed.length && (j === added.length || best[i]![j] === best[i + 1]![j])) {
      gapRemoved.push({ kind: 'removed', unit: removed[i]! })
      i++
    } else {
      gapAdded.push({ kind: 'added', unit: added[j]! })
      j++
    }
  }
  closeGap()
  return pieces
}

const charsOf = (steps: readonly Step<Token>[], op?: Step<Token>['op']) =>
  steps.reduce((sum, step) => sum + (op === undefined || step.op === op ? step.item.text.length : 0), 0)
const editSize = (steps: readonly Step<Token>[]) => Math.max(charsOf(steps, '-'), charsOf(steps, '+'))

function runsOf(steps: Step<Token>[]): Step<Token>[][] {
  const runs: Step<Token>[][] = []
  steps.forEach((step, index) => {
    if (index > 0 && (step.op === '=') === (steps[index - 1]!.op === '=')) {
      runs.at(-1)!.push(step)
    } else {
      runs.push([step])
    }
  })
  return runs
}

// diff-match-patch's semantic cleanup: an unchanged run no longer than the edits on both sides of it joins them,
// so the unit shows one deletion and one insertion. A run that holds a tag keeps the structure and stays.
function mergedEdits(steps: Step<Token>[]): Step<Token>[] {
  let current = steps
  for (;;) {
    const runs = runsOf(current)
    const at = runs.findIndex(
      (run, index) =>
        run[0]!.op === '=' &&
        index > 0 &&
        index < runs.length - 1 &&
        !run.some(step => step.item.kind === 'tag') &&
        charsOf(run) <= editSize(runs[index - 1]!) &&
        charsOf(run) <= editSize(runs[index + 1]!),
    )
    if (at < 0) {
      return current
    }
    current = runs.flatMap((run, index) =>
      index === at ? [...run.map(step => ({ op: '-' as const, item: step.item })), ...run.map(step => ({ op: '+' as const, item: step.item }))] : run,
    )
  }
}

function wrapped(tag: 'del' | 'ins', label: string, tokens: Token[], className = ''): string {
  const opening = className ? `<${tag} class="${className}">` : `<${tag}>`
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
      html += `${opening}${labelled ? '' : `<span class="sr-only">${escapeHtml(label)} </span>`}`
      open = true
      labelled = true
    }
    html += tag === 'del' ? escapeHtml(token.text) : token.html
  }
  return open ? `${html}</${tag}>` : html
}

function wordMarks(steps: Step<Token>[], labels: ChangeLabels, showRemoved: boolean): string {
  let html = ''
  let removed: Token[] = []
  let added: Token[] = []
  const flush = () => {
    html += (showRemoved ? wrapped('del', labels.removed, removed) : '') + wrapped('ins', labels.added, added)
    removed = []
    added = []
  }
  for (const step of steps) {
    if (step.op === '=') {
      flush()
      html += step.item.html
    } else if (step.op === '-') {
      if (step.item.kind === 'text') {
        removed.push(step.item)
      }
    } else {
      added.push(step.item)
    }
  }
  flush()
  return html
}

const figureTexts = (units: readonly Unit[]) =>
  units.flatMap(unit => unit.tokens.map(token => token.text.trim()).filter(text => STARTS_AS_FIGURE.test(text)))

const highlighted = (token: Token): Token => ({ ...token, html: `<mark class="${FIGURE_CLASS}">${token.html}</mark>` })

function regionMarks(removed: Unit[], added: Unit[], labels: ChangeLabels, showRemoved: boolean, budget: Budget): string {
  const newFigures = new Set(without(figureTexts(added), figureTexts(removed)))
  return aligned(removed, added, budget)
    .map(piece => {
      if (piece.kind === 'pair') {
        return wordMarks(mergedEdits(diffTokens(piece.before.tokens, piece.after.tokens)), labels, showRemoved)
      }
      const { unit } = piece
      if (piece.kind === 'removed') {
        return unit.structure || !showRemoved || !unit.text
          ? ''
          : `<del class="${WHOLE_CLASS}"><span class="sr-only">${escapeHtml(labels.removed)} </span>${escapeHtml(unit.text)}</del>`
      }
      if (unit.structure) {
        return htmlOf(unit.tokens)
      }
      const end = endOfText(unit.tokens)
      const tokens = unit.tokens.slice(0, end).map(token => (newFigures.has(token.text.trim()) ? highlighted(token) : token))
      return wrapped('ins', labels.added, tokens, WHOLE_CLASS) + htmlOf(unit.tokens.slice(end))
    })
    .join('')
}

/**
 * The proposed text with its changes marked, unit by unit: a sentence, a bullet or a table cell. A unit mostly
 * rewritten shows whole, the old text struck through above the new, with each new figure highlighted; any other
 * changed unit shows its changed words. A long unit is compared word by word. The new view leaves out what is removed; the original view is the text today.
 */
export function markChanges(currentHtml: string, proposedHtml: string, labels: ChangeLabels, view: ChangeView = 'changes'): string {
  if (view === 'original') {
    return currentHtml
  }
  const showRemoved = view === 'changes'
  const budget: Budget = { left: MAX_PARAGRAPH_WORK }
  let html = ''
  let removed: Unit[] = []
  let added: Unit[] = []
  const flush = () => {
    html += regionMarks(removed, added, labels, showRemoved, budget)
    removed = []
    added = []
  }
  for (const step of diffBy(unitsOf(tokensOf(currentHtml)), unitsOf(tokensOf(proposedHtml)), unit => unit.key)) {
    if (step.op === '=') {
      flush()
      html += htmlOf(step.item.tokens)
    } else if (step.op === '-') {
      removed.push(step.item)
    } else {
      added.push(step.item)
    }
  }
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

type Addition = 'text' | 'table' | 'textAndTable'

const wordsOfHtml = (html: string): string[] =>
  tokensOf(html)
    .map(token => token.text.trim() || (token.key.startsWith('<img') ? token.key : ''))
    .filter(Boolean)

function readForAdditions(content: string | null | undefined) {
  const { body } = new DOMParser().parseFromString(renderContent(content), 'text/html')
  const words = wordsOfHtml(body.innerHTML)
  const tables = body.querySelectorAll('table')
  tables.forEach(table => table.remove())
  return { words, tables: tables.length, wordsOutside: wordsOfHtml(body.innerHTML).length }
}

/** What a change adds when it keeps every word of the old text in its order; null when it removes or replaces any. */
export function additionOf(item: Pick<ReportProposalItem, 'oldText' | 'newText'>): Addition | null {
  const before = readForAdditions(item.oldText)
  const after = readForAdditions(item.newText)
  let kept = 0
  after.words.forEach(word => (kept += word === before.words[kept] ? 1 : 0))
  if (kept < before.words.length || after.words.length === kept || figureChangeOf(item).before.length > 0) {
    return null
  }
  if (after.tables <= before.tables) {
    return 'text'
  }
  return after.wordsOutside > before.wordsOutside ? 'textAndTable' : 'table'
}

export const changesAFigure = (items: readonly Pick<ReportProposalItem, 'oldText' | 'newText'>[]): boolean =>
  items.some(item => {
    const change = figureChangeOf(item)
    return change.before.length > 0 || change.after.length > 0
  })

export interface SourceReference {
  fromYou: boolean
  document: string | null
  page: number | null
  figures: string[]
}

export function sourceReferencesOf(item: Pick<ReportProposalItem, 'sources'>): SourceReference[] {
  const references = new Map<string, SourceReference>()
  for (const source of item.sources) {
    const document = source.fromYou ? null : source.document || null
    if (!source.fromYou && !document) {
      continue
    }
    const page = document ? (source.page ?? null) : null
    const key = document ? [document, page ?? ''].join(KEY_SEPARATOR) : KEY_SEPARATOR
    const reference = references.get(key) ?? { fromYou: source.fromYou, document, page, figures: [] }
    if (!reference.figures.includes(source.figure)) {
      reference.figures.push(source.figure)
    }
    references.set(key, reference)
  }
  return [...references.values()]
}
