export const PAGE_PREVIEW_EVENT = 'page-preview:open'

export interface SourcePage {
  documentId: string
  documentName: string
  page: number
}

export interface IniaPageSource {
  fact: HTMLElement
  page: SourcePage
}

export interface PagePreviewEventDetail {
  pageId: string
  title: string
  opener: HTMLElement
  fallback?: HTMLElement
  inia?: IniaPageSource
}

export const openPagePreview = (detail: PagePreviewEventDetail) =>
  window.dispatchEvent(new CustomEvent<PagePreviewEventDetail>(PAGE_PREVIEW_EVENT, { detail }))

export const isPagePreviewOpen = (): boolean => document.querySelector('[data-page-preview]') !== null
