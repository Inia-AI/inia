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
}

export type ReportProposalSetState = 'open' | 'accepted' | 'discarded' | 'stale' | 'restored'

export type ReportProposalStaleReason = 'handEdit' | 'restore' | 'otherSet' | 'paragraphChanged'

export interface ReportProposalSource {
  figure: string
  fromYou: boolean
  document?: string | null
  page?: number | null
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
