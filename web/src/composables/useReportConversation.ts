import { computed, type MaybeRefOrGetter, type Ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import api from '@/api'
import { hasTurnInFlight } from '@/api/reportConversation'
import type { ReportTurn, SendReportMessageRequest } from '@/api/reportConversation/schema'
import { problemDetailsMessage, refusalDetail, type ProblemDetails } from '@/api/base/errors'
import { useCurrentUserId } from '@/composables/useCurrentUserId'
import { useCurrentUserRoles } from '@/composables/useCurrentUserRoles'
import { isClientError } from '@/lib/queryRetry'
import type { IniaPlace } from '@/lib/iniaWorkspace'
import { openPagePreview } from '@/utils/pagePreviewEvents'

const unreached = (error: unknown) => isAxiosError(error) && !error.response

const platformMessage = (error: unknown): string | undefined =>
  refusalDetail(error) ?? (isAxiosError(error) ? problemDetailsMessage(error.response?.data as ProblemDetails | undefined) : undefined)

export function useReportConversation(executionId: MaybeRefOrGetter<string>, problem: Ref<string>) {
  const { t } = useI18n()
  const conversation = api.ReportConversation.useGetConversation(executionId)
  const sending = api.ReportConversation.useSendMessage(executionId)
  const cancelling = api.ReportConversation.useCancelMessage(executionId)
  const { userId } = useCurrentUserId()
  const { isAdmin } = useCurrentUserRoles()

  const turns = computed<ReportTurn[]>(() => conversation.data.value?.turns ?? [])
  const loadFailed = computed(() => conversation.isError.value && (!conversation.data.value || isClientError(conversation.error.value)))
  const busy = computed(() => (!loadFailed.value && hasTurnInFlight(conversation.data.value)) || sending.isPending.value)
  const loadProblem = computed(() => platformMessage(conversation.error.value) ?? t('shared.inia.thread.loadFailed'))
  const canReload = computed(() => !isClientError(conversation.error.value))

  const isMine = (turn: ReportTurn) => turn.senderId === userId.value
  const canStop = (turn: ReportTurn) => isMine(turn) || isAdmin.value
  const ownNewestFailedId = computed(() => {
    const newest = turns.value.filter(isMine).at(-1)
    return newest?.status === 'failed' ? newest.id : null
  })

  const send = async (request: SendReportMessageRequest): Promise<ReportTurn | null> => {
    problem.value = ''
    try {
      const sent = await sending.mutateAsync(request)
      return turns.value.find(turn => turn.id === sent.id) ?? sent
    } catch (error) {
      void conversation.refetch()
      problem.value = platformMessage(error) ?? t(unreached(error) ? 'shared.inia.thread.sendUnreached' : 'shared.inia.thread.sendFailed')
      return null
    }
  }

  const stop = async (turn: ReportTurn) => {
    problem.value = ''
    try {
      await cancelling.mutateAsync(turn.id)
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
    turns,
    busy,
    loadFailed,
    loadProblem,
    canReload,
    isStopping: cancelling.isPending,
    reload: () => conversation.refetch(),
    isMine,
    canStop,
    ownNewestFailedId,
    send,
    stop,
    openDocumentPage,
  }
}
