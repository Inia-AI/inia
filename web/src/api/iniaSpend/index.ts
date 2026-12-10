import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import Service from './service'
import type { ServiceParams } from '../schema'
import type { IniaSpend, SetMonthlyCapRequest } from './schema'

const INIA_SPEND_KEY = ['iniaSpend']

export default class {
  service: Service

  constructor(params?: ServiceParams) {
    this.service = new Service(params)
  }

  useGetIniaSpend() {
    return useQuery<IniaSpend>({
      queryKey: INIA_SPEND_KEY,
      queryFn: () => this.service.getIniaSpend(),
    })
  }

  useSetMonthlyCap() {
    const queryClient = useQueryClient()

    return useMutation<IniaSpend, Error, SetMonthlyCapRequest>({
      mutationFn: request => this.service.setMonthlyCap(request),
      onSuccess: spend => {
        queryClient.setQueryData(INIA_SPEND_KEY, spend)
      },
    })
  }
}

export * from './schema'
