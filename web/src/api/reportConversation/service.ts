import { BaseService } from '../base'
import type { ServiceParams } from '../schema'
import type { ReportConversation, ReportConversationSummary, ReportTurn, SendReportMessageRequest } from './schema'

export default class Service extends BaseService {
  constructor(params?: ServiceParams) {
    super(params)
  }

  async listConversations(executionId: string) {
    const { data } = await this.instance.get<ReportConversationSummary[]>(this.getApiPath(`workflow-reports/${executionId}/conversations`))
    return data
  }

  async startConversation(executionId: string) {
    const { data } = await this.instance.post<ReportConversationSummary>(this.getApiPath(`workflow-reports/${executionId}/conversations`))
    return data
  }

  async getConversation(executionId: string, conversationId: string) {
    const { data } = await this.instance.get<ReportConversation>(
      this.getApiPath(`workflow-reports/${executionId}/conversations/${conversationId}`),
    )
    return data
  }

  async sendMessage(executionId: string, conversationId: string, request: SendReportMessageRequest) {
    const { data } = await this.instance.post<ReportTurn>(
      this.getApiPath(`workflow-reports/${executionId}/conversations/${conversationId}/messages`),
      request,
    )
    return data
  }

  async cancelMessage(executionId: string, conversationId: string, messageId: string) {
    await this.instance.post(this.getApiPath(`workflow-reports/${executionId}/conversations/${conversationId}/messages/${messageId}/cancel`))
  }

  async acceptSet(executionId: string, setId: string, version: string, confirmed: boolean) {
    await this.instance.post(this.getApiPath(`workflow-reports/${executionId}/proposal-sets/${setId}/accept`), { version, confirmed })
  }

  async discardSet(executionId: string, setId: string) {
    await this.instance.post(this.getApiPath(`workflow-reports/${executionId}/proposal-sets/${setId}/discard`))
  }

  async restoreSet(executionId: string, setId: string) {
    await this.instance.post(this.getApiPath(`workflow-reports/${executionId}/proposal-sets/${setId}/restore`))
  }
}
