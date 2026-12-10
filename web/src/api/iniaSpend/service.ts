import { BaseService } from '../base'
import type { ServiceParams } from '../schema'
import { IniaSpendSchema, type IniaSpend, type SetMonthlyCapRequest } from './schema'

export default class Service extends BaseService {
  constructor(params?: ServiceParams) {
    super(params)
  }

  async getIniaSpend(): Promise<IniaSpend> {
    const { data } = await this.instance.get(this.getApiPath('token-usage/inia-spend'))
    return IniaSpendSchema.parse(data)
  }

  async setMonthlyCap(request: SetMonthlyCapRequest): Promise<IniaSpend> {
    const { data } = await this.instance.put(this.getApiPath('token-usage/inia-spend/monthly-cap'), request)
    return IniaSpendSchema.parse(data)
  }
}
