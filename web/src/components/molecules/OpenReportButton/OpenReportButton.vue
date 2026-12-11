<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { Button } from '@/components/ui/button'
import { IniaIcon } from '@/components/atoms'
import { reportRoute } from '@/lib/routes'

interface Props {
  executionId?: string | null
  variant?: 'icon' | 'button'
  subject?: string
}

const props = withDefaults(defineProps<Props>(), {
  executionId: null,
  variant: 'icon',
  subject: undefined,
})

const router = useRouter()
const { t } = useI18n()

const baseLabel = computed(() =>
  props.subject
    ? t('shared.openReport.openFor', { subject: props.subject })
    : t('shared.openReport.title'),
)

const accessibleLabel = computed(() => `${baseLabel.value} ${t('shared.openReport.opensInNewTab')}`)

function onClick() {
  if (!props.executionId) return
  const { href } = router.resolve(reportRoute(props.executionId))
  window.open(href, '_blank', 'noopener,noreferrer')
}
</script>

<template>
  <Button
    v-if="executionId"
    type="button"
    variant="outline"
    size="sm"
    :class="variant === 'icon' ? 'px-2 w-8 shrink-0' : ''"
    :aria-label="variant === 'icon' ? accessibleLabel : baseLabel"
    :title="accessibleLabel"
    @click.stop="onClick"
  >
    <IniaIcon name="eye" :classes="variant === 'button' ? 'w-4 h-4 mr-2' : 'w-4 h-4'" />
    <template v-if="variant === 'button'">
      <span>{{ $t('shared.openReport.label') }}</span>
      <span class="sr-only"> {{ $t('shared.openReport.opensInNewTab') }}</span>
    </template>
  </Button>
</template>
