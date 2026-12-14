import type { InjectionKey, Ref } from 'vue'
import type { ReportSection } from '@/api/workflowReports/schema'
import type { ReportTurnPlace, ReportTurnStatus } from '@/api/reportConversation/schema'
import type { IniaPageSource, SourcePage } from '@/utils/pagePreviewEvents'
import { textWithoutSources } from '@/lib/factText'

export const INIA_QUERY = 'inia'
export const INIA_QUERY_OPEN = 'open'
export const INIA_ASK_EVENT = 'inia:ask'
export const INIA_READY_ATTRIBUTE = 'data-inia-ready'

export const PARAGRAPH_ID_PREFIX = 'subsection-'
const QUOTE_LIMIT = 48
const OPEN_LAYER = '[role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"]'

export interface IniaPlace {
  quote: string
  paragraphId: string | null
  page?: SourcePage
}

export type IniaAskEventDetail = IniaPageSource

export type IniaPlaceRequest =
  | { paragraphId: string; quote: string }
  | { documentId: string; page: number; quote: string }

export function placeRequest(place: IniaPlace | null): IniaPlaceRequest | null {
  const quote = place?.quote.trim() ?? ''
  if (!place || !quote) {
    return null
  }
  if (place.page) {
    return { documentId: place.page.documentId, page: place.page.page, quote }
  }
  return place.paragraphId ? { paragraphId: place.paragraphId, quote } : null
}

export type Translate = (key: string, values?: Record<string, unknown>) => string

export const SENDING = 'sending'

export const placeOfTurn = (place: ReportTurnPlace): IniaPlace => ({
  quote: place.quote,
  paragraphId: place.paragraphId ?? null,
  page: place.documentId && place.page ? { documentId: place.documentId, documentName: place.document ?? '', page: place.page } : undefined,
})

export const whereOfTurn = (place: Pick<ReportTurnPlace, 'section' | 'subheading'>): string | null => [place.section, place.subheading].filter(Boolean).join(' · ') || null

export function describePlace(t: Translate, place: IniaPlace, where: string | null): string {
  const quote = shortQuote(place.quote)
  const quoted = where ? t('shared.inia.place.quoted', { quote, where }) : t('shared.inia.place.quotedOnly', { quote })
  return place.page ? t('shared.inia.place.fromPage', { place: quoted, page: place.page.page, document: place.page.documentName }) : quoted
}

export function workingLineOf(t: Translate, status: ReportTurnStatus | typeof SENDING, step: string | null | undefined): string {
  if (status === SENDING) {
    return t('shared.inia.thread.sending')
  }
  if (status === 'waiting') {
    return t('shared.inia.thread.waiting')
  }
  return step || t('shared.inia.thread.starting')
}

export interface IniaDraft {
  text: Ref<string>
  problem: Ref<string>
  place: Ref<IniaPlace | null>
}

export interface IniaEntry {
  canOpen: Readonly<Ref<boolean>>
  isOpen: Readonly<Ref<boolean>>
  open: (place: IniaPlace) => void
}

export const OPEN_INIA_KEY = Symbol('openInia') as InjectionKey<IniaEntry>

export function shortQuote(quote: string): string {
  const text = quote.replace(/\s+/g, ' ').trim()
  return text.length > QUOTE_LIMIT ? `${text.slice(0, QUOTE_LIMIT - 1).trimEnd()}…` : text
}

const plainText = (html: string | null | undefined): string =>
  html ? (new DOMParser().parseFromString(html, 'text/html').body.textContent ?? '').replace(/\s+/g, ' ').trim() : ''

export const whereOf = (title: string | null | undefined, subtitle: string | null | undefined): string | null =>
  [plainText(title), plainText(subtitle)].filter(Boolean).join(' · ') || null

export function placeWhere(sections: readonly ReportSection[], paragraphId: string | null): string | null {
  if (!paragraphId) {
    return null
  }
  for (const section of sections) {
    const paragraph = section.paragraphs?.find(candidate => candidate.id === paragraphId)
    if (paragraph) {
      return whereOf(section.title, paragraph.subtitle)
    }
  }
  return null
}

export const paragraphElementId = (paragraphId: string) => `${PARAGRAPH_ID_PREFIX}${paragraphId}`

export const CHANGE_FLASH_CLASS = 'inia-change-flash'
export const CHANGE_FLASH_MS = 1600
const RENDER_FRAMES = 30
const CHANGE_MARK = '.change-marks ins, .change-marks del'

/** The element once it has rendered, waiting one frame at a time up to a bound; null if it never does. */
export async function renderedElement(id: string, nextFrame: () => Promise<void>, frames = RENDER_FRAMES): Promise<HTMLElement | null> {
  for (let frame = 0; ; frame++) {
    const element = document.getElementById(id)
    if (element || frame >= frames) {
      return element
    }
    await nextFrame()
  }
}

/** The paragraph's first added or removed mark, or the paragraph itself when it shows none. */
export const firstChangeMark = (paragraph: HTMLElement) => paragraph.querySelector<HTMLElement>(CHANGE_MARK) ?? paragraph

/** Scrolls the paragraph's first change into the middle of the view and highlights it briefly. */
export function showChange(paragraph: HTMLElement): HTMLElement {
  const target = firstChangeMark(paragraph)
  target.scrollIntoView({ behavior: 'smooth', block: 'center' })
  target.classList.remove(CHANGE_FLASH_CLASS)
  void target.offsetWidth
  target.classList.add(CHANGE_FLASH_CLASS)
  window.setTimeout(() => target.classList.remove(CHANGE_FLASH_CLASS), CHANGE_FLASH_MS)
  return target
}

export function paragraphIdOf(node: Node | null | undefined): string | null {
  const element = node instanceof Element ? node : node?.parentElement
  const paragraph = element?.closest<HTMLElement>(`[id^="${PARAGRAPH_ID_PREFIX}"]`)
  return paragraph ? paragraph.id.slice(PARAGRAPH_ID_PREFIX.length) : null
}

export const figureOf = (fact: HTMLElement): string => textWithoutSources(fact).replace(/\s+/g, ' ').trim()

export const isApplePlatform = () => /Mac|iPhone|iPad/.test(navigator.platform)

export const isIniaShortcut = (event: KeyboardEvent) => {
  const command = isApplePlatform() ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey
  return command && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'k'
}

export const isLayerOpen = () =>
  Array.from(document.querySelectorAll<HTMLElement>(OPEN_LAYER)).some(
    layer => !layer.closest('[inert]') && layer.getClientRects().length > 0 && getComputedStyle(layer).visibility !== 'hidden',
  )
