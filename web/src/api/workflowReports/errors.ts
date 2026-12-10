import axios from 'axios'
import type { ProblemDetails } from '@/api/base/errors'

export const PARAGRAPH_CHANGED_CODE = 'ReportParagraph.Changed'

interface ParagraphChangedProblem extends ProblemDetails {
  baseSha256?: string
}

export const changedParagraphBase = (error: unknown): string | undefined => {
  if (!axios.isAxiosError(error)) return undefined
  const problem = error.response?.data as ParagraphChangedProblem | undefined
  return problem?.code === PARAGRAPH_CHANGED_CODE ? problem.baseSha256 : undefined
}
