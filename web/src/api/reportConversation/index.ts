import { computed, type MaybeRefOrGetter, toValue } from 'vue'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { isClientError } from '@/lib/queryRetry'
import Service from './service'
import { isTurnInFlight, type ReportConversation, type SendReportMessageRequest } from './schema'
import type { ServiceParams } from '../schema'

export const REPORT_CONVERSATION_QUERY_KEY = 'workflow-report-conversation'
export const TURN_POLL_INTERVAL_MS = 1_000

export const hasTurnInFlight = (conversation: ReportConversation | undefined): boolean =>
  conversation?.turns.some(turn => isTurnInFlight(turn.status)) ?? false

export default class {
  service: Service
  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  useGetConversation(executionId: MaybeRefOrGetter<string>) {
    return useQuery({
      queryKey: computed(() => [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId)]),
      queryFn: () => this.service.getConversation(toValue(executionId)),
      refetchInterval: query =>
        !isClientError(query.state.error) && hasTurnInFlight(query.state.data) ? TURN_POLL_INTERVAL_MS : false,
    })
  }

  useSendMessage(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    return useMutation({
      mutationFn: (request: SendReportMessageRequest) => this.service.sendMessage(toValue(executionId), request),
      onSuccess: async turn => {
        const queryKey = [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId)]
        await queryClient.cancelQueries({ queryKey })
        queryClient.setQueryData<ReportConversation>(queryKey, conversation =>
          conversation ? { ...conversation, turns: [...conversation.turns.filter(existing => existing.id !== turn.id), turn] } : conversation,
        )
        await queryClient.invalidateQueries({ queryKey })
      },
    })
  }

  useCancelMessage(executionId: MaybeRefOrGetter<string>) {
    const queryClient = useQueryClient()
    return useMutation({
      mutationFn: (messageId: string) => this.service.cancelMessage(toValue(executionId), messageId),
      onSettled: () => queryClient.invalidateQueries({ queryKey: [REPORT_CONVERSATION_QUERY_KEY, toValue(executionId)] }),
    })
  }
}
