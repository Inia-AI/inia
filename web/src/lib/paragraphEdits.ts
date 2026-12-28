import type { InjectionKey } from 'vue'

export interface ParagraphEdit {
  text: string
  /** The text the report holds as far as this editor knows: what it opened on, then what it last saved. */
  inReport: string
  base: string | undefined
  openedBy: 'edit' | 'editHeading'
  refusal: string
  saving: boolean
  partlySaved: boolean
}

export type ParagraphEdits = Map<string, ParagraphEdit>

export const PARAGRAPH_EDITS_KEY = Symbol('paragraphEdits') as InjectionKey<ParagraphEdits>

// The base of a paragraph right after its text was saved, or undefined when the report could not be read or a colleague wrote first.
export type BaseAfterSave = (paragraphId: string, savedText: string) => Promise<string | undefined>

export const BASE_AFTER_SAVE_KEY = Symbol('baseAfterSave') as InjectionKey<BaseAfterSave>

export const isEditChanged = (edit: ParagraphEdit) => edit.text !== edit.inReport

export const paragraphEditKey = (paragraphId: string, field: string) => `${paragraphId}:${field}`

const FIELDS = ['subtitle', 'content']

export const isParagraphChanged = (edits: ParagraphEdits, paragraphId: string) =>
  FIELDS.some(field => {
    const edit = edits.get(paragraphEditKey(paragraphId, field))
    return !!edit && isEditChanged(edit)
  })

export const isParagraphEdited = (edits: ParagraphEdits, paragraphId: string) => FIELDS.some(field => edits.has(paragraphEditKey(paragraphId, field)))
