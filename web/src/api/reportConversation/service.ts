import { BaseService } from '../base'
import type { ServiceParams } from '../schema'
import type { ReportConversation, ReportTurn, SendReportMessageRequest } from './schema'

export default class Service extends BaseService {
  constructor(params?: ServiceParams) {
    super(params)
  }

  async getConversation(executionId: string) {
    const { data } = await this.instance.get<ReportConversation>(
      this.getApiPath(`workflow-reports/${executionId}/conversation`),
    )
    return data
  }

  async sendMessage(executionId: string, request: SendReportMessageRequest) {
    const { data } = await this.instance.post<ReportTurn>(
      this.getApiPath(`workflow-reports/${executionId}/conversation/messages`),
      request,
    )
    return data
  }

  async cancelMessage(executionId: string, messageId: string) {
    await this.instance.post(this.getApiPath(`workflow-reports/${executionId}/conversation/messages/${messageId}/cancel`))
  }
}
