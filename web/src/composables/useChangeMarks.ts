import { useI18n } from 'vue-i18n'
import { markChanges } from '@/lib/proposalChanges'

export function useChangeMarks() {
  const { t } = useI18n()
  return (beforeHtml: string, afterHtml: string) =>
    markChanges(beforeHtml, afterHtml, { removed: t('shared.inia.changes.removed'), added: t('shared.inia.changes.added') })
}
