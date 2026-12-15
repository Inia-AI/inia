import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import router, { NO_ORGANIZATION, NOT_INCLUDED, UNKNOWN_ADDRESS } from './index'
import nginxConfig from '../../../docker/nginx.conf?raw'
import { queryClient } from '../queryClient'
import API from '@/api'
import { CAPABILITIES } from '@/constants/capabilities'
import { signOut } from '@/lib/signOut'
import { extensionPoints } from '@/modules/extensionPoints'
import { answerService, type Sent } from '@/test/helpers/answerService'
import { ACTIVE_ORGANIZATION, answerCapabilities, EVERY_CAPABILITY, resetCapabilities, without } from '@/test/helpers/capabilities'
import { clearAuthToken, setAuthToken } from '@/test/helpers/jwt'
import { ADMIN_AND_OPERATOR_ROLES, ADMIN_ROLES, EDITOR_ROLES, OPERATOR_ROLES } from '@/constants/roles'

describe('router', () => {
  beforeEach(async () => {
    await router.push('/login')
  })

  afterEach(() => clearAuthToken())

  it('lets a signed-out visitor reach only the sign-in, password-reset and cookies pages and the health check', () => {
    const publicPaths = router
      .getRoutes()
      .filter(route => route.meta.isPublic)
      .map(route => route.path)
      .sort()

    expect(publicPaths).toEqual(['/2fa-verify', '/cookies', '/forgot-password', '/login', '/reset-password'])
  })

  it('serves no page at an address the web image\'s nginx answers itself, so a direct visit opens the page', () => {
    const answeredByNginx = [...nginxConfig.matchAll(/^\s*location\s+=\s+(\S+)\s*\{/gm)].map(match => match[1])

    expect(answeredByNginx).toContain('/health')
    for (const address of answeredByNginx) {
      expect(router.resolve(address!).name).toBe(UNKNOWN_ADDRESS)
    }
  })

  it('shows the not-found page at an address no page serves, so a bookmark to a removed page does not open an empty screen', () => {
    const unserved = ['/no-such-page', '/retired-area/reports/r1']

    for (const path of unserved) {
      const resolved = router.resolve(path)
      expect(resolved.name).toBe(UNKNOWN_ADDRESS)
      expect(resolved.matched.map(route => route.redirect)).toEqual([undefined])
      expect(resolved.fullPath).toBe(path)
    }
  })

  it('leaves the retired regression and Prompt Library addresses gone', () => {
    const gone = [
      '/workflow-regression',
      '/workflow-regression/batches/b1',
      '/workflow-regression/r1',
      '/regression-baselines',
      '/prompt-library',
    ]

    for (const path of gone) {
      expect(router.resolve(path).name).toBe(UNKNOWN_ADDRESS)
    }
  })

  it('gates the authoring and operations pages on the roles their menu items show to', () => {
    const gated: [string, readonly string[]][] = [
      ['/document-category-management', EDITOR_ROLES],
      ['/counterparty-types', EDITOR_ROLES],
      ['/token-usage', ADMIN_AND_OPERATOR_ROLES],
      ['/model-pricing', OPERATOR_ROLES],
      ['/system-health', ADMIN_ROLES],
    ]

    for (const [path, roles] of gated) {
      expect(router.resolve(path).meta.allowedRoles).toEqual(roles)
    }
  })

  it('sends a signed-in user whose account names no organization to the page that says so, since every other page would only fail', async () => {
    setAuthToken({ role: 'User' })

    await router.push('/documents')

    expect(router.currentRoute.value.name).toBe(NO_ORGANIZATION)
    expect(router.currentRoute.value.meta.layout).toBe('blank')
  })

  it('takes a user who belongs to an organization away from that page', async () => {
    setAuthToken({ role: 'User', organization_id: 'IniaAI' })

    await router.push('/no-organization')

    expect(router.currentRoute.value.path).toBe('/')
  })
})

describe('an address the organization does not include', () => {
  beforeEach(async () => {
    await router.push('/login')
    setAuthToken({ role: 'User', organization_id: ACTIVE_ORGANIZATION })
  })

  afterEach(() => {
    clearAuthToken()
    resetCapabilities()
    queryClient.clear()
  })

  it('explains that the account does not include it and keeps the address, rather than opening a page that would only fail', async () => {
    answerCapabilities(without(CAPABILITIES.RUN_LOGS))

    await router.push('/workflow-reports/r1/logs?tab=all')

    expect(router.currentRoute.value.name).toBe(NOT_INCLUDED)
    expect(router.currentRoute.value.fullPath).toBe('/workflow-reports/r1/logs?tab=all')
  })

  it('opens the page as before where no organization can lack a capability, and reads no list', async () => {
    const sent = answerService(API.Users.service.instance, () => ({ status: 200, data: { value: [] } }))

    await router.push('/workflows/create')

    expect(router.currentRoute.value.name).toBe('CreateWorkflow')
    expect(sent).toEqual([])
  })

  it('gates each page on the capability the API checks behind it', () => {
    const gated: [string, string][] = [
      ['/workflows/create', CAPABILITIES.RUN],
      ['/workflow-reports/r1/logs', CAPABILITIES.RUN_LOGS],
      ['/signatures', CAPABILITIES.SIGNATURES],
      ['/signatures/t1', CAPABILITIES.SIGNATURES],
    ]

    for (const [path, capability] of gated) {
      expect(router.resolve(path).meta.capability).toBe(capability)
    }
  })
})

describe('a sign-out and a sign-in as another account in the same tab', () => {
  const ACCOUNTS = {
    funded: { sub: 'funded-user', organization_id: 'org-funded', capabilities: EVERY_CAPABILITY },
    empty: { sub: 'empty-user', organization_id: 'org-empty', capabilities: without(CAPABILITIES.RUN, CAPABILITIES.UPLOAD) },
  }
  let signedIn: keyof typeof ACCOUNTS = 'funded'
  let tenantReads: Sent[] = []

  const signInAs = (account: keyof typeof ACCOUNTS) => {
    signedIn = account
    const { sub, organization_id } = ACCOUNTS[account]
    setAuthToken({ role: 'User', sub, organization_id })
  }

  beforeEach(async () => {
    await router.push('/login')
    extensionPoints.capabilitiesVary.push(() => true)
    answerService(API.Authentication.service.instance, () => ({ status: 200 }))
    tenantReads = answerService(API.Users.service.instance, () => {
      const { organization_id, capabilities } = ACCOUNTS[signedIn]
      return { status: 200, data: { value: [{ id: organization_id, name: signedIn, capabilities }] } }
    })
  })

  afterEach(() => {
    clearAuthToken()
    resetCapabilities()
    queryClient.clear()
  })

  it('reads the capabilities of the account signed in now, so an account that cannot start reports is not offered the create page', async () => {
    signInAs('funded')
    await router.push('/workflows/create')
    expect(router.currentRoute.value.name).toBe('CreateWorkflow')

    signOut()
    await router.push({ name: 'Login' })
    signInAs('empty')
    await router.push('/workflows/create')

    expect(router.currentRoute.value.name).toBe(NOT_INCLUDED)
    expect(tenantReads, 'the second account’s list is read, not the first account’s kept').toHaveLength(2)
  })
})
