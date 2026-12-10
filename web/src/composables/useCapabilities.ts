import { computed, type ComputedRef } from 'vue'
import API from '@/api'
import { CAPABILITIES, DELETE_OWN_DOCUMENTS, INIA } from '@/constants/capabilities'
import { ROLES } from '@/constants/roles'
import { hasAnyRole } from '@/lib/utils'
import { CAPABILITIES_STALE_MS, capabilitiesOf, capabilitiesVary, holds } from '@/lib/capabilities'
import { extensionPoints } from '@/modules/extensionPoints'

// Until the list arrives nothing gated shows, so a feature the organization lacks never flashes on screen.
const NONE_YET: ReadonlySet<string> = new Set()

export function useCapabilities(): (capability: string) => boolean {
  return readCapabilities(false)
}

export function useListedCapabilities(): (capability: string) => boolean {
  return readCapabilities(true)
}

export function useCanAskAi(): ComputedRef<boolean> {
  const has = useListedCapabilities()
  return computed(() => has(CAPABILITIES.EXPLORE) || has(CAPABILITIES.REFINE))
}

export function useHasInia(): ComputedRef<boolean> {
  const has = useListedCapabilities()
  return computed(() => has(INIA))
}

function readCapabilities(evenWhereTheyDoNotVary: boolean): (capability: string) => boolean {
  if (!evenWhereTheyDoNotVary && extensionPoints.capabilitiesVary.length === 0) {
    return capability => holds(null, capability)
  }
  const reads = computed(() => evenWhereTheyDoNotVary || capabilitiesVary())
  const { data: tenants, isPending } = API.Users.useGetTenants(reads, CAPABILITIES_STALE_MS)
  const capabilities = computed(() => {
    if (!reads.value) {
      return null
    }
    return isPending.value ? NONE_YET : capabilitiesOf(tenants.value)
  })
  return capability => holds(capabilities.value, capability)
}

export function useCanSeeTeam(): ComputedRef<boolean> {
  const has = useCapabilities()
  return computed(() => has(CAPABILITIES.TEAM_VIEW))
}

export function useCanUploadDocuments(): ComputedRef<boolean> {
  const has = useCapabilities()
  return computed(() => has(CAPABILITIES.UPLOAD) && has(CAPABILITIES.STANDALONE_PROCESSING))
}

export function useCanDeleteOwnDocuments(): ComputedRef<boolean> {
  const has = useCapabilities()
  return computed(() => has(DELETE_OWN_DOCUMENTS))
}

export function useCanReviewSignatures(): ComputedRef<boolean> {
  const has = useCapabilities()
  return computed(() => hasAnyRole([ROLES.SUPER_ADMIN, ROLES.SIGNATURE_CONTRIBUTOR]) && has(CAPABILITIES.SIGNATURES))
}
