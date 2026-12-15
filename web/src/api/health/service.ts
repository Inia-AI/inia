import { BaseService } from '../base'
import type { ServiceParams } from '../schema'
import type { SystemHealthReport } from './schema'

export default class Service extends BaseService {
  constructor(params?: ServiceParams) {
    super(params)
  }

  async getSystemHealth(): Promise<SystemHealthReport> {
    const { data } = await this.instance.get<SystemHealthReport>(this.getApiPath('system-health'))
    return data
  }
}
