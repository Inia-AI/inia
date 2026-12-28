import type { IniaPlaceRequest } from '@/lib/iniaWorkspace'

export const IN_FLIGHT_TURN_STATUSES = ['waiting', 'running'] as const

export type ReportTurnStatus = (typeof IN_FLIGHT_TURN_STATUSES)[number] | 'completed' | 'failed' | 'cancelled' | 'stoppedAtCap' | 'refused'

export const isTurnInFlight = (status: string): boolean => (IN_FLIGHT_TURN_STATUSES as readonly string[]).includes(status)

export interface ReportTurnPlace {
  paragraphId?: string | null
  section?: string | null
  subheading?: string | null
  documentId?: string | null
  document?: string | null
  page?: number | null
  quote: string
}

export interface ReportTurnCitation {
  text: string
  quote: string
  document: string
  page: number
  documentId?: string | null
  pageId?: string | null
  pageNumber?: number | null
  filePageNumber?: number | null
}

export type ReportProposalSetState = 'open' | 'accepted' | 'discarded' | 'stale' | 'restored'

export type ReportProposalStaleReason = 'handEdit' | 'restore' | 'otherSet' | 'paragraphChanged'

export interface ReportProposalSource {
  figure: string
  fromYou: boolean
  document?: string | null
  page?: number | null
}

export interface ReportProposalCell {
  cell: string
  oldValue?: string | null
  newValue?: string | null
  oldShown?: string | null
  newShown?: string | null
  oldFormula?: string | null
  newFormula?: string | null
  row?: string | null
  /** The heading of the cell's column, such as FY2027. Absent when the sheet gives no clear one, and on an older draft. */
  column?: string | null
}

export interface ReportProposalBesideCell {
  cell: string
  shown: string
  column?: string | null
}

export interface ReportProposalKeptCell {
  cell: string
  value: string
  calculated: string
}

export interface ReportProposalWorkbook {
  documentId: string
  name: string
  paragraphIds: string[]
  checked: boolean
  passed: boolean
  recalculated: boolean
  pendingDocumentId?: string | null
  cells: ReportProposalCell[]
  movedResultCount: number
  movedResults: ReportProposalCell[]
  /** The moved results an analyst reads first, read past the limit of `movedResults`. Absent on an older draft. */
  keyResults?: ReportProposalCell[]
  /** The filled cells before each cell Inia filled, in its row. Absent on an older draft. */
  beside?: ReportProposalBesideCell[]
  keptCells: ReportProposalKeptCell[]
  headline?: string[]
}

export interface ReportProposalItem {
  id: string
  kind: 'paragraph' | 'workbook'
  paragraphId: string
  section?: string | null
  subheading?: string | null
  oldText?: string | null
  newText: string
  explanation: string
  sources: ReportProposalSource[]
  workbook?: ReportProposalWorkbook | null
}

export interface ReportProposalSet {
  id: string
  state: ReportProposalSetState
  staleReason?: ReportProposalStaleReason | null
  version: string
  summary: string
  headlineWarning?: string | null
  figureNotice?: string | null
  incomplete?: boolean
  items: ReportProposalItem[]
}

export interface ReportTurn {
  id: string
  number: number
  message: string
  place?: ReportTurnPlace | null
  status: ReportTurnStatus
  reason?: string | null
  answer?: string | null
  citations: ReportTurnCitation[]
  step?: string | null
  steps: string[]
  proposalSet?: ReportProposalSet | null
  createdAt: string
  completedAt?: string | null
}

export interface ReportConversation {
  id: string
  executionId: string
  enabled: boolean
  turns: ReportTurn[]
}

export interface ReportConversationSummary {
  id: string
  firstMessage: string | null
  messageCount: number
  startedAt: string
  answering: boolean
}

export interface SendReportMessageRequest {
  message: string
  place: IniaPlaceRequest | null
}
