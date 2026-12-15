import { beforeEach, describe, expect, it, vi } from 'vitest'
import Service from './service'
import report from './fixtures/systemHealth.json'

describe('Health service', () => {
  let service: Service
  let getSpy: ReturnType<typeof vi.fn>

  beforeEach(() => {
    service = new Service()
    getSpy = vi.fn()
    ;(service as unknown as { instance: { get: typeof getSpy } }).instance = { get: getSpy }
  })

  it('reads the deployment health report at the signed-in path, which names no readiness the load balancers block', async () => {
    getSpy.mockResolvedValue({ data: report })

    expect(await service.getSystemHealth()).toEqual(report)
    expect(getSpy).toHaveBeenCalledWith('api/v1/system-health')
    expect(getSpy.mock.calls[0]![0]).not.toMatch(/readiness/i)
  })

  it('passes a refusal on to the screen with its status', async () => {
    const refusal = Object.assign(new Error('Forbidden'), { response: { status: 403 } })
    getSpy.mockRejectedValue(refusal)

    await expect(service.getSystemHealth()).rejects.toBe(refusal)
  })
})
