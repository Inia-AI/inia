export interface SystemHealthCheck {
  name: string
  status: string
  description: string | null
  error: string | null
}

/** The API's `GET api/v1/system-health` answer: the overall status and every health check, for an administrator. */
export interface SystemHealthReport {
  status: string
  checks: SystemHealthCheck[]
}
