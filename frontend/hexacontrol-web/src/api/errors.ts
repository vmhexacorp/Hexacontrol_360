import type { ProblemDetails } from './types'

export class ApiError extends Error {
  status: number
  problem: ProblemDetails | null
  constructor(status: number, problem: ProblemDetails | null, message: string) {
    super(message)
    this.status = status
    this.problem = problem
  }
}
