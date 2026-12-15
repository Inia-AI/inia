<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { Button } from '@/components/ui/button'
import IniaIcon from '@/components/atoms/IniaIcon/IniaIcon.vue'

interface Props {
  jobId?: string | null
  subject?: string
}

const props = withDefaults(defineProps<Props>(), {
  jobId: null,
})

const { t: $t } = useI18n()
const router = useRouter()

const baseLabel = computed(() =>
  props.subject ? $t('shared.openDocuments.openFor', { subject: props.subject }) : $t('shared.openDocuments.title'),
)

const accessibleLabel = computed(() => `${baseLabel.value} ${$t('common.opensInNewTab')}`)

const canRender = computed(
  () => typeof props.jobId === 'string' && props.jobId.length > 0,
)

const onClick = (event: MouseEvent) => {
  event.stopPropagation()
  if (!canRender.value) return
  const { href } = router.resolve({
    name: 'Documents',
    query: { jobId: props.jobId as string },
  })
  window.open(href, '_blank', 'noopener,noreferrer')
}
</script>

<template>
  <Button
    v-if="canRender"
    variant="outline"
    size="sm"
    :title="accessibleLabel"
    :aria-label="accessibleLabel"
    class="open-documents-btn"
    @click="onClick"
  >
    <IniaIcon name="file-lines" classes="w-4 h-4" />
  </Button>
</template>

<style scoped>
.open-documents-btn {
  transition: color 150ms ease, background-color 150ms ease;
  padding-left: 0.5rem;
  padding-right: 0.5rem;
  width: 2rem;
  flex-shrink: 0;
}
</style>
