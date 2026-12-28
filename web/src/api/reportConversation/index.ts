import { computed, type MaybeRefOrGetter, toValue } from 'vue'
import { useIsMutating, useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { isClientError } from '@/lib/queryRetry'
import { WORKFLOW_REPORT_QUERY_KEYS } from '../workflowReports'
import Service from './service'
import { isTurnInFlight, type ReportConversation, type ReportConversationSummary, type ReportProposalSet, type SendReportMessageRequest } from './schema'
import type { ServiceParams } from '../schema'

export const REPORT_CONVERSATION_QUERY_KEY = WORKFLOW_REPORT_QUERY_KEYS.conversation
export const REPORT_CONVERSATIONS_QUERY_KEY = 'workflow-report-conversations'
export const TURN_POLL_INTERVAL_MS = 1_000
export const SEND_MESSAGE_MUTATION_KEY = 'workflow-report-conversation-send'

export type SetDecision = 'accept' | 'discard' | 'restore'

export const hasTurnInFlight = (conversation: ReportConversation | undefined): boolean =>
  conversation?.turns.some(turn => isTurnInFlight(turn.status)) ?? false

export default class {
  service: Service
  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  useListConversations(executionId: MaybeRefOrGetter<string>, enabled: MaybeRefOrGetter<boolean> = true) {
    return useQuery({
      enabled: () => toValue(enabled),
      queryKey: computed(() => [REPORT_CONVERSATIONS_QUERY_KEY, toValue(executionId)]),
      queryFn: () => this.service.listConversations(toValue(executionId)),
      staleTime: Infinity,
      refetchInterval: query => (query.state.data?.some(summary => summary.answering) ? TURN_POLL_INTERVAL_MS : false),
    })
  }

  useGetConversation(executionId: MaybeRefOrGetter<string>, conversationId: MaybeRefOrGetter<string | null>) {
    return useQuery({
      queryKey: computed(() => [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId), toValue(conversationId)]),
      queryFn: () => this.service.getConversation(toValue(executionId), toValue(conversationId)!),
      enabled: computed(() => !!toValue(conversationId)),
      refetchInterval: query =>
        !isClientError(query.state.error) && hasTurnInFlight(query.state.data) ? TURN_POLL_INTERVAL_MS : false,
    })
  }

  useStartConversation(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    return useMutation({
      mutationFn: () => this.service.startConversation(toValue(executionId)),
      onSuccess: started =>
        queryClient.setQueryData<ReportConversationSummary[]>([REPORT_CONVERSATIONS_QUERY_KEY, toValue(executionId)], listed => [
          started,
          ...(listed ?? []).filter(summary => summary.id !== started.id),
        ]),
    })
  }

  useSendMessage(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    return useMutation({
      mutationKey: computed(() => [SEND_MESSAGE_MUTATION_KEY, toValue(executionId)]),
      mutationFn: ({ conversationId, request }: { conversationId: string; request: SendReportMessageRequest }) =>
        this.service.sendMessage(toValue(executionId), conversationId, request),
      onSuccess: async (turn, { conversationId }) => {
        const queryKey = [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId), conversationId]
        await queryClient.cancelQueries({ queryKey })
        queryClient.setQueryData<ReportConversation>(queryKey, conversation =>
          conversation ? { ...conversation, turns: [...conversation.turns.filter(existing => existing.id !== turn.id), turn] } : conversation,
        )
        await Promise.all([
          queryClient.invalidateQueries({ queryKey }),
          queryClient.invalidateQueries({ queryKey: [REPORT_CONVERSATIONS_QUERY_KEY, toValue(executionId)] }),
        ])
      },
    })
  }

  useIsSendingMessage(executionId: MaybeRefOrGetter<string>) {
    const sending = useIsMutating({ mutationKey: computed(() => [SEND_MESSAGE_MUTATION_KEY, toValue(executionId)]) })
    return computed(() => sending.value > 0)
  }

  useCancelMessage(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    return useMutation({
      mutationFn: ({ conversationId, messageId }: { conversationId: string; messageId: string }) =>
        this.service.cancelMessage(toValue(executionId), conversationId, messageId),
      onSettled: (_result, _error, { conversationId }) =>
        queryClient.invalidateQueries({ queryKey: [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId), conversationId] }),
    })
  }

  useDecideSet(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    const reread = (decision: SetDecision) => {
      const keys =
        decision === 'discard'
          ? [REPORT_CONVERSATION_QUERY_KEY]
          : [REPORT_CONVERSATION_QUERY_KEY, WORKFLOW_REPORT_QUERY_KEYS.sections, WORKFLOW_REPORT_QUERY_KEYS.reports, WORKFLOW_REPORT_QUERY_KEYS.workbookVersions]
      return Promise.all(keys.map(key => queryClient.invalidateQueries({ queryKey: [key, toValue(executionId)] })))
    }
    return useMutation({
      mutationFn: ({ decision, set, confirmed = false }: { decision: SetDecision; set: ReportProposalSet; confirmed?: boolean }) => {
        const id = toValue(executionId)
        if (decision === 'accept') {
          return this.service.acceptSet(id, set.id, set.version, confirmed)
        }
        return decision === 'discard' ? this.service.discardSet(id, set.id) : this.service.restoreSet(id, set.id)
      },
      onSettled: (_data, _error, { decision }) => reread(decision),
    })
  }
}
