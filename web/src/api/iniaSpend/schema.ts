import { z } from 'zod'

export const IniaSpendSchema = z.object({
  monthSpentUsd: z.number(),
  monthlyCapUsd: z.number().nullable(),
  dailyCapUsd: z.number(),
  monthlyCapSetBy: z.string().nullable(),
  monthlyCapSetAt: z.string().nullable(),
})

export type IniaSpend = z.infer<typeof IniaSpendSchema>

export interface SetMonthlyCapRequest {
  monthlyCapUsd: number | null
}
