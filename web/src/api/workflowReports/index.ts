import { computed, MaybeRefOrGetter, Ref, toValue } from 'vue'
import {
  useMutation,
  UseMutationReturnType,
  useQuery,
  useQueryClient,
} from '@tanstack/vue-query'
import Service from './service'
import type {
  CreateReportFeedbackRequest,
  ReportExportFormat,
  ReportFeedbackItem,
  UpdateReportFeedbackStatusRequest,
  UpdateReportParagraphRequest,
} from './schema'
import type { ServiceParams, ODataQueryParams } from '../schema'

export const WORKFLOW_REPORT_QUERY_KEYS = {
  reports: 'workflow-reports',
  sections: 'workflow-report-sections',
  dataOutputs: 'workflow-report-data-outputs',
  feedback: 'workflow-report-feedback',
  paragraphVersions: 'workflow-report-paragraph-versions',
  workbookVersions: 'workflow-report-workbook-versions',
  workbookPreview: 'workflow-report-workbook-preview',
  conversation: 'workflow-report-conversation',
} as const

export default class {
  service: Service
  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  useGetWorkflowReports(
    params: Ref<ODataQueryParams> | null = null,
    configs = {},
  ) {
    return useQuery({
      queryKey: computed(() => [
        WORKFLOW_REPORT_QUERY_KEYS.reports,
        JSON.stringify(params?.value),
      ]),
      queryFn: async () => {
        return this.service.getWorkflowReports(params?.value)
      },
      placeholderData: prev => prev,
      ...configs,
    })
  }

  useGetWorkflowReportById(id: string, configs = {}) {
    return useQuery({
      queryKey: [WORKFLOW_REPORT_QUERY_KEYS.reports, id],
      queryFn: async () => {
        return this.service.getWorkflowReport(id)
      },
      ...configs,
    })
  }

  useGetWorkflowReportSections(id: string) {
    return useQuery({
      queryKey: [WORKFLOW_REPORT_QUERY_KEYS.sections, id],
      queryFn: async () => {
        return this.service.getWorkflowReportSections(id)
      },
    })
  }

  useGetWorkflowReportData(id: string) {
    return useQuery({
      queryKey: [WORKFLOW_REPORT_QUERY_KEYS.dataOutputs, id],
      queryFn: async () => {
        return this.service.getWorkflowReportData(id)
      },
    })
  }

  useUpdateReportParagraph(): UseMutationReturnType<any, Error, any, unknown> {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({
        id,
        paragraphId,
        params,
      }: {
        id: string
        paragraphId: string
        params: UpdateReportParagraphRequest
      }) => this.service.updateReportParagraph(id, paragraphId, params),
      onSettled: (_data, _error, { id }) => {
        queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.sections] })
        queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.conversation, id] })
      },
    })
  }

  useGetParagraphVersions(id: string, paragraphId: MaybeRefOrGetter<string>, enabled: MaybeRefOrGetter<boolean>) {
    return useQuery({
      queryKey: computed(() => [WORKFLOW_REPORT_QUERY_KEYS.paragraphVersions, id, toValue(paragraphId)]),
      queryFn: () => this.service.getParagraphVersions(id, toValue(paragraphId)),
      enabled: computed(() => toValue(enabled) && !!toValue(paragraphId)),
    })
  }

  useRestoreParagraphVersion() {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({ id, paragraphId, number, baseSha256 }: { id: string; paragraphId: string; number: number; baseSha256?: string }) =>
        this.service.restoreParagraphVersion(id, paragraphId, number, baseSha256),
      onSettled: (_data, _error, { id, paragraphId }) =>
        Promise.all([
          queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.paragraphVersions, id, paragraphId] }),
          queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.sections] }),
          queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.conversation, id] }),
        ]),
    })
  }

  useGetWorkbookVersions(id: string, fileId: MaybeRefOrGetter<string | null>, enabled: MaybeRefOrGetter<boolean> = true) {
    return useQuery({
      queryKey: computed(() => [WORKFLOW_REPORT_QUERY_KEYS.workbookVersions, id, toValue(fileId)]),
      queryFn: () => this.service.getWorkbookVersions(id, toValue(fileId)!),
      enabled: computed(() => toValue(enabled) && !!toValue(fileId)),
      retry: false,
    })
  }

  /** Two stored files never change, so a preview read once stays good while the page is open. */
  useGetWorkbookPreview(id: string, fileId: MaybeRefOrGetter<string>, changedFileId: MaybeRefOrGetter<string | null>, enabled: MaybeRefOrGetter<boolean> = true) {
    return useQuery({
      queryKey: computed(() => [WORKFLOW_REPORT_QUERY_KEYS.workbookPreview, id, toValue(fileId), toValue(changedFileId)]),
      queryFn: () => this.service.getWorkbookPreview(id, toValue(fileId), toValue(changedFileId)!),
      enabled: computed(() => toValue(enabled) && !!toValue(changedFileId)),
      staleTime: Infinity,
      retry: false,
    })
  }

  useRestoreWorkbookVersion() {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({ id, fileId, number, currentVersion }: { id: string; fileId: string; number: number; currentVersion: number }) =>
        this.service.restoreWorkbookVersion(id, fileId, number, currentVersion),
      onSettled: (_data, _error, { id }) =>
        Promise.all(
          [
            WORKFLOW_REPORT_QUERY_KEYS.workbookVersions,
            WORKFLOW_REPORT_QUERY_KEYS.reports,
            WORKFLOW_REPORT_QUERY_KEYS.sections,
            WORKFLOW_REPORT_QUERY_KEYS.conversation,
          ].map(key => queryClient.invalidateQueries({ queryKey: [key, id] })),
        ),
    })
  }

  useDeleteWorkflowReport() {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: (id: string) => this.service.deleteWorkflowReport(id),
      onSuccess: () => {
        queryClient.invalidateQueries()
      },
    })
  }

  useDeleteReportParagraph(): UseMutationReturnType<any, Error, any, unknown> {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({ id, paragraphId, baseSha256 }: { id: string; paragraphId: string; baseSha256?: string }) =>
        this.service.deleteReportParagraph(id, paragraphId, baseSha256),
      onSettled: (_data, _error, { id }) => {
        queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.sections] })
        queryClient.invalidateQueries({ queryKey: [WORKFLOW_REPORT_QUERY_KEYS.conversation, id] })
      },
    })
  }

  useGetReportFeedback(id: string) {
    return useQuery({
      queryKey: [WORKFLOW_REPORT_QUERY_KEYS.feedback, id],
      queryFn: async () => {
        return this.service.getReportFeedback(id)
      },
    })
  }

  useCreateReportFeedback(): UseMutationReturnType<
    ReportFeedbackItem,
    Error,
    { id: string; params: CreateReportFeedbackRequest },
    unknown
  > {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({ id, params }: { id: string; params: CreateReportFeedbackRequest }) =>
        this.service.createReportFeedback(id, params),
      onSuccess: (_item, { id }) => {
        queryClient.invalidateQueries({
          queryKey: [WORKFLOW_REPORT_QUERY_KEYS.feedback, id],
        })
      },
    })
  }

  useUpdateReportFeedbackStatus(): UseMutationReturnType<
    ReportFeedbackItem,
    Error,
    { id: string; feedbackId: string; params: UpdateReportFeedbackStatusRequest },
    unknown
  > {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({
        id,
        feedbackId,
        params,
      }: {
        id: string
        feedbackId: string
        params: UpdateReportFeedbackStatusRequest
      }) => this.service.updateReportFeedbackStatus(id, feedbackId, params),
      onSuccess: (_item, { id }) => {
        queryClient.invalidateQueries({
          queryKey: [WORKFLOW_REPORT_QUERY_KEYS.feedback, id],
        })
      },
    })
  }

  useDeleteReportFeedback(): UseMutationReturnType<
    void,
    Error,
    { id: string; feedbackId: string },
    unknown
  > {
    const queryClient = useQueryClient()

    return useMutation({
      mutationFn: ({ id, feedbackId }: { id: string; feedbackId: string }) =>
        this.service.deleteReportFeedback(id, feedbackId),
      onSuccess: (_result, { id, feedbackId }) => {
        queryClient.setQueryData<ReportFeedbackItem[]>(
          [WORKFLOW_REPORT_QUERY_KEYS.feedback, id],
          items => items?.filter(item => item.id !== feedbackId),
        )
        queryClient.invalidateQueries({
          queryKey: [WORKFLOW_REPORT_QUERY_KEYS.feedback, id],
        })
      },
    })
  }

  useExportWorkflowReport(id: string) {
    return useMutation({
      mutationFn: (format: ReportExportFormat) => this.service.exportWorkflowReport(id, format),
    })
  }
}
