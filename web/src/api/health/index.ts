import { useQuery, type UseQueryReturnType } from '@tanstack/vue-query'
import Service from './service'
import type { ServiceParams } from '../schema'
import type { SystemHealthReport } from './schema'

export default class Health {
  service: Service
  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  useSystemHealth(): UseQueryReturnType<SystemHealthReport, Error> {
    return useQuery({
      queryKey: ['system-health'],
      queryFn: () => this.service.getSystemHealth(),
      retryDelay: 1000,
    })
  }
}
