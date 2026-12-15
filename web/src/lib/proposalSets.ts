import type { InjectionKey } from 'vue'
import {
  isTurnInFlight,
  type ReportProposalItem,
  type ReportProposalSet,
  type ReportTurn,
  type ReportTurnPlace,
} from '@/api/reportConversation/schema'
import type { ReportSection } from '@/api/workflowReports/schema'
import type { ChangeView } from '@/lib/proposalChanges'

export interface ProposalRequest {
  turnId: string
  message: string
  place: ReportTurnPlace | null
}

export interface ProposalSetEntry {
  set: ReportProposalSet
  request: ProposalRequest
  cardTurnId: string
  incomplete: boolean
  working: boolean
}

export interface ParagraphChange {
  item: ReportProposalItem
  entry: ProposalSetEntry
  state: 'open' | 'stale'
}

export interface ChangeStep {
  number: number
  count: number
  visited: boolean
}

export interface IniaReview {
  executionId: string
  conversationId: () => string | null
  changeAt: (paragraphId: string) => ParagraphChange | null
  entryOf: (setId: string) => ProposalSetEntry | null
  currentContentOf: (paragraphId: string) => string | null
  goToParagraph: (paragraphId: string) => void
  draft: () => ProposalSetEntry | null
  reviewDraft: () => void
  changeStep: () => ChangeStep | null
  stepChange: (by: number) => void
  changeView: () => ChangeView
  setChangeView: (view: ChangeView) => void
}

export const INIA_REVIEW_KEY = Symbol('iniaReview') as InjectionKey<IniaReview>

export function proposalSetsOf(turns: readonly ReportTurn[]): Map<string, ProposalSetEntry> {
  const entries = new Map<string, ProposalSetEntry>()
  turns.forEach((turn, index) => {
    const set = turn.proposalSet
    if (!set) {
      return
    }
    const known = entries.get(set.id)
    entries.set(set.id, {
      set,
      request: known?.request ?? { turnId: turn.id, message: turn.message, place: turn.place ?? null },
      cardTurnId: turn.id,
      incomplete: !!set.incomplete,
      working: turns.slice(index).some(feeding => isTurnInFlight(feeding.status)),
    })
  })
  return entries
}

export const isReviewable = (entry: ProposalSetEntry) => entry.set.state === 'open' && !entry.incomplete

export function draftOf(entries: ReadonlyMap<string, ProposalSetEntry>): ProposalSetEntry | null {
  return [...entries.values()].filter(entry => entry.set.state === 'open').at(-1) ?? null
}

export const paragraphItems = (set: ReportProposalSet) => set.items.filter(item => item.kind === 'paragraph')

// Each paragraph change of the draft by id, with the text it proposes, to compare a draft before and after an answer.
export const proposedTexts = (entry: ProposalSetEntry | null): Map<string, string> =>
  new Map(entry ? paragraphItems(entry.set).map(item => [item.id, item.newText]) : [])

// The paragraphs whose change in the draft an answer added or replaced since `before`.
export const paragraphsTouchedSince = (before: ReadonlyMap<string, string>, entry: ProposalSetEntry | null): Set<string> =>
  new Set(entry ? paragraphItems(entry.set).filter(item => before.get(item.id) !== item.newText).map(item => item.paragraphId) : [])

export const hasMoved = (item: ReportProposalItem, currentContent: string | null): boolean =>
  currentContent !== null && currentContent !== (item.oldText ?? '')

export const staleReasonKey = (set: ReportProposalSet) => `shared.inia.changes.staleReason.${set.staleReason ?? 'handEdit'}`

export function paragraphChangesOf(
  entries: Iterable<ProposalSetEntry>,
  currentContentOf: (paragraphId: string) => string | null,
): Map<string, ParagraphChange> {
  const changes = new Map<string, ParagraphChange>()
  for (const entry of entries) {
    const live = isReviewable(entry) || entry.set.state === 'stale'
    for (const item of live ? paragraphItems(entry.set) : []) {
      const moved = hasMoved(item, currentContentOf(item.paragraphId))
      if (isReviewable(entry) && !moved) {
        changes.set(item.paragraphId, { item, entry, state: 'open' })
      } else if (moved && changes.get(item.paragraphId)?.state !== 'open') {
        changes.set(item.paragraphId, { item, entry, state: 'stale' })
      }
    }
  }
  return changes
}

export function openChangesInReportOrder(sections: readonly ReportSection[], changes: ReadonlyMap<string, ParagraphChange>): string[] {
  return sections.flatMap(section =>
    (section.paragraphs ?? []).filter(paragraph => changes.get(paragraph.id)?.state === 'open').map(paragraph => paragraph.id),
  )
}
