import type { DirectiveBinding, ObjectDirective } from 'vue'

import { renderIniaAnswer, type IniaAnswerSource } from '@/lib/iniaAnswer'
import { renderAnswer, renderContent, sanitizeHtml, sanitizeModelHtml } from '@/lib/renderContent'

type SafeHtmlModifier = 'model' | 'markdown' | 'answer'
type SafeHtmlValue = string | IniaAnswerSource | null | undefined
type SafeHtmlBinding = DirectiveBinding<SafeHtmlValue, SafeHtmlModifier>

const toSafeHtml = ({ value, modifiers }: SafeHtmlBinding): string => {
  if (!value) {
    return ''
  }
  if (typeof value !== 'string') {
    return modifiers.answer ? renderIniaAnswer(value) : ''
  }
  if (modifiers.answer) {
    return renderAnswer(value)
  }
  if (modifiers.markdown) {
    return renderContent(value)
  }
  return modifiers.model ? sanitizeModelHtml(value) : sanitizeHtml(value)
}

const sameAnswer = (value: IniaAnswerSource, oldValue: SafeHtmlValue): boolean =>
  typeof oldValue === 'object' &&
  oldValue !== null &&
  value.text === oldValue.text &&
  value.scope === oldValue.scope &&
  value.message === oldValue.message &&
  (value.citations === oldValue.citations || JSON.stringify(value.citations) === JSON.stringify(oldValue.citations))

const changed = (value: SafeHtmlValue, oldValue: SafeHtmlValue): boolean =>
  value && typeof value === 'object' ? !sameAnswer(value, oldValue) : value !== oldValue

export const vSafeHtml: ObjectDirective<HTMLElement, SafeHtmlValue, SafeHtmlModifier> = {
  beforeMount: (el, binding) => {
    el.innerHTML = toSafeHtml(binding)
  },
  updated: (el, binding) => {
    if (changed(binding.value, binding.oldValue)) {
      el.innerHTML = toSafeHtml(binding)
    }
  },
}
