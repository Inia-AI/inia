import { computed, toValue, type MaybeRefOrGetter, type Ref } from 'vue'
import { useLocalStorage } from '@vueuse/core'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import api from '@/api'
import { isTurnInFlight, type ReportTurn, type SendReportMessageRequest } from '@/api/reportConversation/schema'
import { problemDetailsMessage, refusalDetail, type ProblemDetails } from '@/api/base/errors'
import { isClientError } from '@/lib/queryRetry'
import type { IniaPlace } from '@/lib/iniaWorkspace'
import { openPagePreview } from '@/utils/pagePreviewEvents'

export const OPEN_CONVERSATION_KEY_PREFIX = 'inia-conversation:'

const unreached = (error: unknown) => isAxiosError(error) && !error.response

const platformMessage = (error: unknown): string | undefined =>
  refusalDetail(error) ?? (isAxiosError(error) ? problemDetailsMessage(error.response?.data as ProblemDetails | undefined) : undefined)

export function useOpenReportConversation(executionId: MaybeRefOrGetter<string>, enabled: MaybeRefOrGetter<boolean> = true) {
  const list = api.ReportConversation.useListConversations(executionId, enabled)
  const remembered = useLocalStorage<string | null>(() => OPEN_CONVERSATION_KEY_PREFIX + toValue(executionId), null)
  const conversations = computed(() => list.data.value ?? [])
  const openId = computed(() => {
    if (!toValue(enabled)) {
      return null
    }
    return list.data.value === undefined
      ? remembered.value
      : (conversations.value.find(summary => summary.id === remembered.value)?.id ?? conversations.value[0]?.id ?? null)
  })
  const conversation = api.ReportConversation.useGetConversation(executionId, openId)
  return { list, remembered, conversations, openId, conversation }
}

export function useReportConversation(executionId: MaybeRefOrGetter<string>, problem: Ref<string>) {
  const { t } = useI18n()
  const { list, remembered, conversations, openId, conversation } = useOpenReportConversation(executionId)
  const starting = api.ReportConversation.useStartConversation(executionId)
  const sending = api.ReportConversation.useSendMessage(executionId)
  const cancelling = api.ReportConversation.useCancelMessage(executionId)

  const turns = computed<ReportTurn[]>(() => conversation.data.value?.turns ?? [])
  const failedRead = computed(() => (list.isError.value ? list : conversation.isError.value ? conversation : null))
  const loadFailed = computed(() => {
    const read = failedRead.value
    return !!read && (!read.data.value || isClientError(read.error.value))
  })
  const loadProblem = computed(() => platformMessage(failedRead.value?.error.value) ?? t('shared.inia.thread.loadFailed'))
  const canReload = computed(() => !isClientError(failedRead.value?.error.value))

  const inFlightTurn = computed(() => (loadFailed.value ? null : (turns.value.find(turn => isTurnInFlight(turn.status)) ?? null)))
  const answeringElsewhere = computed(() => conversations.value.some(summary => summary.answering && summary.id !== openId.value))
  const isSending = computed(() => sending.isPending.value || starting.isPending.value)
  const busy = computed(() => inFlightTurn.value !== null || isSending.value || answeringElsewhere.value)
  const newestFailedId = computed(() => {
    const newest = turns.value.at(-1)
    return newest?.status === 'failed' ? newest.id : null
  })

  const open = (conversationId: string) => {
    remembered.value = conversationId
  }

  const startNew = async (): Promise<string | null> => {
    problem.value = ''
    try {
      const started = await starting.mutateAsync()
      open(started.id)
      return started.id
    } catch (error) {
      problem.value = platformMessage(error) ?? t('shared.inia.conversations.newFailed')
      return null
    }
  }

  const send = async (request: SendReportMessageRequest): Promise<ReportTurn | null> => {
    problem.value = ''
    if (list.data.value === undefined) {
      await list.refetch()
    }
    const conversationId = openId.value ?? (await startNew())
    if (!conversationId) {
      return null
    }
    try {
      const sent = await sending.mutateAsync({ conversationId, request })
      return turns.value.find(turn => turn.id === sent.id) ?? sent
    } catch (error) {
      void conversation.refetch()
      void list.refetch()
      problem.value = platformMessage(error) ?? t(unreached(error) ? 'shared.inia.thread.sendUnreached' : 'shared.inia.thread.sendFailed')
      return null
    }
  }

  const stop = async (turn: ReportTurn) => {
    const conversationId = openId.value
    if (!conversationId) {
      return
    }
    problem.value = ''
    try {
      await cancelling.mutateAsync({ conversationId, messageId: turn.id })
    } catch (error) {
      problem.value = platformMessage(error) ?? t('shared.inia.thread.stopFailed')
    }
  }

  const openDocumentPage = async (place: IniaPlace, opener: HTMLElement) => {
    problem.value = ''
    const page = place.page
    const pages = page ? await api.Documents.service.getDocumentPages(page.documentId, { $filter: `filePageNumber eq ${page.page}`, $top: 1 }) : null
    const pageId = pages?.value[0]?.id
    const named = { document: page?.documentName ?? '', page: page?.page }
    if (!pageId) {
      problem.value = t('shared.inia.thread.pageFailed', named)
      return
    }
    openPagePreview({ pageId, title: t('shared.inia.thread.sourceTitle', named), opener })
  }

  return {
    conversations,
    openId,
    open,
    turns,
    busy,
    isSending,
    answeringElsewhere,
    loadFailed,
    loadProblem,
    canReload,
    inFlightTurn,
    isStopping: cancelling.isPending,
    reload: () => Promise.all([list.refetch(), conversation.refetch()]),
    newestFailedId,
    send,
    stop,
    startNew,
    openDocumentPage,
  }
}
