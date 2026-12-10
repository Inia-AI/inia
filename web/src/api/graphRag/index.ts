import { useMutation, type UseMutationReturnType } from '@tanstack/vue-query'
import Service from './service'
import type { GraphQueryRequest, GraphQueryResponse } from './schema'
import type { ServiceParams } from '../schema'

export default class {
  service: Service
  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  /**
   * Mutation hook for querying provenance
   * @returns Mutation hook that accepts { runId, request }
   */
  useQueryProvenance(): UseMutationReturnType<
    GraphQueryResponse,
    Error,
    { runId: string; request: GraphQueryRequest },
    unknown
  > {
    return useMutation({
      mutationFn: ({ runId, request }: { runId: string; request: GraphQueryRequest }) =>
        this.service.queryProvenance(runId, request),
    })
  }
}
