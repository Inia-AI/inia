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

export interface ReportTurn {
  id: string
  number: number
  senderId: string
  senderName: string
  message: string
  place?: ReportTurnPlace | null
  status: ReportTurnStatus
  reason?: string | null
  stoppedBy?: string | null
  answer?: string | null
  citations: ReportTurnCitation[]
  step?: string | null
  steps: string[]
  createdAt: string
  completedAt?: string | null
}

export interface ReportConversation {
  executionId: string
  enabled: boolean
  turns: ReportTurn[]
}

export interface SendReportMessageRequest {
  message: string
  place: IniaPlaceRequest | null
}
