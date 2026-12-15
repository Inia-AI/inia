import { useI18n } from 'vue-i18n'
import { markChanges, type ChangeView } from '@/lib/proposalChanges'

export function useChangeMarks() {
  const { t } = useI18n()
  return (beforeHtml: string, afterHtml: string, view: ChangeView = 'changes') =>
    markChanges(beforeHtml, afterHtml, { removed: t('shared.inia.changes.removed'), added: t('shared.inia.changes.added') }, view)
}
