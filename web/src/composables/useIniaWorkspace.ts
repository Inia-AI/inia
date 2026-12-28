import { computed, nextTick, ref, shallowRef, toRaw, type Ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useEventListener } from '@vueuse/core'
import api from '@/api'
import { hideFactTooltip } from '@/composables/useFactTooltip'
import {
  figureOf,
  INIA_ASK_EVENT,
  INIA_QUERY,
  INIA_QUERY_OPEN,
  isIniaShortcut,
  isLayerOpen,
  paragraphElementId,
  paragraphIdOf,
  PARAGRAPH_ID_PREFIX,
  type IniaAskEventDetail,
  type IniaDraft,
  type IniaPlace,
} from '@/lib/iniaWorkspace'
import type { CitedPage, SourcePage } from '@/utils/pagePreviewEvents'

interface Focusable {
  focus: () => void
}

interface IniaPanelHandle {
  focusBox: () => void
}

export function useIniaWorkspace(canOpen: Readonly<Ref<boolean>>, reportBody: Readonly<Ref<HTMLElement | null>>) {
  const route = useRoute()
  const router = useRouter()

  const isOpen = computed(() => canOpen.value && route.query[INIA_QUERY] === INIA_QUERY_OPEN)
  const place = ref<IniaPlace | null>(null)
  const draft: IniaDraft = { text: ref(''), problem: ref(''), place }
  const panel = ref<IniaPanelHandle | null>(null)
  const button = ref<Focusable | null>(null)

  let readerScrollTop: number | null = null

  const mainArea = () => reportBody.value?.closest('main') ?? null

  const paragraphInView = (): HTMLElement | null => {
    const top = mainArea()?.getBoundingClientRect().top ?? 0
    const paragraphs = reportBody.value?.querySelectorAll<HTMLElement>(`[id^="${PARAGRAPH_ID_PREFIX}"]`) ?? []
    return Array.from(paragraphs).find(paragraph => paragraph.getBoundingClientRect().bottom > top) ?? null
  }

  const setAddress = (open: boolean) => {
    const query = { ...route.query }
    delete query[INIA_QUERY]
    return router.replace({ query: open ? { ...query, [INIA_QUERY]: INIA_QUERY_OPEN } : query })
  }

  const open = async (at: IniaPlace | null = null) => {
    if (!canOpen.value) {
      return
    }
    place.value = at
    let keepInView: HTMLElement | null = null
    if (!isOpen.value) {
      readerScrollTop = mainArea()?.scrollTop ?? null
      keepInView = paragraphInView()
      await setAddress(true)
    }
    await nextTick()
    const placed = at?.paragraphId ? document.getElementById(paragraphElementId(at.paragraphId)) : null
    if (placed) {
      placed.scrollIntoView({ block: 'center' })
    } else {
      keepInView?.scrollIntoView({ block: 'start' })
    }
    panel.value?.focusBox()
  }

  const close = async ({ returnFocus = true } = {}) => {
    place.value = null
    await setAddress(false)
    await nextTick()
    const main = mainArea()
    if (main && readerScrollTop !== null) {
      main.scrollTop = readerScrollTop
    }
    readerScrollTop = null
    if (returnFocus) {
      button.value?.focus()
    }
  }

  const selectedPlace = (): IniaPlace | null => {
    const selection = window.getSelection()
    const quote = selection?.toString().trim() ?? ''
    const anchor = selection?.anchorNode
    if (!quote || !anchor || !reportBody.value?.contains(anchor)) {
      return null
    }
    const paragraphId = paragraphIdOf(anchor)
    return paragraphId ? { quote, paragraphId } : null
  }

  useEventListener(
    window,
    'keydown',
    (event: KeyboardEvent) => {
      if (!canOpen.value || isLayerOpen()) {
        return
      }
      if (isIniaShortcut(event)) {
        event.preventDefault()
        const selected = selectedPlace()
        void open(selected ?? (isOpen.value ? place.value : null))
        return
      }
      if (event.key === 'Escape' && isOpen.value) {
        void close()
      }
    },
    { capture: true },
  )

  // The run's page number can name another page of the file, so a page the platform cannot name is left out.
  const pageOfFile = async ({ runPage, ...page }: CitedPage): Promise<SourcePage | undefined> => {
    const pages = await api.Documents.service.getDocumentPages(page.documentId, { $filter: `pageNumber eq ${runPage}`, $top: 1 })
    const filePage = pages?.value[0]?.filePageNumber
    return filePage ? { ...page, page: filePage } : undefined
  }

  const placeAwaitingPage = shallowRef<IniaPlace | null>(null)
  const isPlaceOf = (at: IniaPlace) => toRaw(place.value) === at
  const isFindingPage = computed(() => !!placeAwaitingPage.value && isPlaceOf(placeAwaitingPage.value))

  useEventListener(window, INIA_ASK_EVENT, async (event: Event) => {
    const { fact, page } = (event as CustomEvent<IniaAskEventDetail>).detail
    if (!canOpen.value || !reportBody.value?.contains(fact)) {
      return
    }
    event.preventDefault()
    hideFactTooltip()
    const at: IniaPlace = { quote: figureOf(fact), paragraphId: paragraphIdOf(fact) }
    if (!page.runPage) {
      void open({ ...at, page })
      return
    }
    placeAwaitingPage.value = at
    void open(at)
    const filePage = await pageOfFile(page)
    if (isPlaceOf(at)) {
      place.value = { ...at, page: filePage }
    }
  })

  return { isOpen, place, isFindingPage, draft, panel, button, open, close }
}
