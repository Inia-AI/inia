<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useId, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useResizeObserver } from '@vueuse/core'
import { ChevronDown, ChevronLeft, ChevronRight, ChevronUp } from '@lucide/vue'
import type { WorkbookPreview, WorkbookPreviewCell, WorkbookPreviewSheet } from '@/api/workflowReports/schema'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import WorkbookSheet from '@/components/molecules/WorkbookPreview/WorkbookSheet.vue'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import { addressOf, cellAt, editsOf, firstPlaceOf, headingRowOf, placeIn, placeKey, type GridPlace } from '@/lib/workbookGrid'
import type { WorkbookStory } from '@/lib/workbookStory'

const { preview, story, stored = false } = defineProps<{
  preview: WorkbookPreview
  story: WorkbookStory
  /** The results are the ones the file stores, because the workbook was not recalculated. */
  stored?: boolean
}>()
const emit = defineEmits<{ list: [pressed: EventTarget | null] }>()

const MANY_SHEETS = 8

const { t } = useI18n()
const { countText, readOut, shownNow, showsBefore } = useWorkbookWords()
const id = useId()
const grid = useTemplateRef<{ show: (place: GridPlace, focus?: boolean) => Promise<void> }>('grid')

const changed = (sheet: WorkbookPreviewSheet) => sheet.edited + sheet.moved
const openable = (sheet: WorkbookPreviewSheet) => sheet.rows.length > 0
const unopened = (sheet: WorkbookPreviewSheet) => !openable(sheet) && changed(sheet) > 0

const edits = computed(() => editsOf(preview))
const allEdits = computed(() => preview.sheets.reduce((total, sheet) => total + sheet.edited, 0))
const keptPlaces = computed(() => story.kept.flatMap(cell => placeIn(preview, cell) ?? []))
const startPlace = (sheet: WorkbookPreviewSheet) =>
  (changed(sheet) === 0 ? keptPlaces.value.find(found => found.sheet === sheet.name)?.place : undefined) ?? firstPlaceOf(sheet)

const sheetName = ref(edits.value[0]?.sheet ?? preview.sheets.find(openable)?.name ?? '')
const sheet = computed(() => preview.sheets.find(candidate => candidate.name === sheetName.value) ?? preview.sheets[0]!)
const places = ref(new Map(preview.sheets.map(candidate => [candidate.name, startPlace(candidate)])))
const selected = computed<GridPlace>({
  get: () => places.value.get(sheet.value.name) ?? firstPlaceOf(sheet.value),
  set: place => places.value.set(sheet.value.name, place),
})

const cell = computed(() => cellAt(preview, { sheet: sheet.value.name, place: selected.value }))
const formula = computed(() => {
  const { formula: now = null, wasFormula: was = null } = cell.value ?? {}
  const text = (value: string | null) => value && `=${value.replace(/^=/, '')}`
  return { was: was === now ? null : text(was), now: text(now) }
})
// Where every changed cell was empty, "empty" before each value would say nothing.
const showsOld = computed(() => !!cell.value?.mark && showsBefore(cell.value) && !(cell.value.mark === 'edited' && story.allNew))
const listed = computed(() => new Map([...story.edits, ...story.sheets.flatMap(({ cells }) => cells)].map(found => [`${found.sheet.toLowerCase()}!${found.address}`, found])))
// A cell that shows the same value as before says what moved, and its formulas say it where they differ.
const same = computed(() => {
  const { mark, wasShown, shown } = cell.value ?? {}
  if (!mark || shown == null || wasShown !== shown || formula.value.was) {
    return null
  }
  const values = listed.value.get(`${sheet.value.name.toLowerCase()}!${addressOf(selected.value)}`)?.stored ?? null
  return { values, note: t(`shared.inia.workbook.preview.${mark === 'moved' ? 'hiddenMove' : 'hiddenEdit'}`) }
})

const keptHere = computed(() => {
  const kept = keptPlaces.value.filter(found => found.sheet === sheet.value.name).map(found => placeKey(found.place))
  const notStored = sheet.value.rows.flatMap(row => row.cells.filter(candidate => candidate.mark && candidate.formula && candidate.shown == null).map(({ column }) => placeKey({ row: row.index, column })))
  return new Set([...kept, ...notStored])
})
const headingRow = computed(() =>
  headingRowOf(
    sheet.value,
    [...story.edits, ...story.keyResults].flatMap(({ cell: name, heading }) => {
      const found = heading ? placeIn(preview, name) : null
      return found?.sheet === sheet.value.name ? [{ place: found.place, heading: heading! }] : []
    }),
  ),
)

// A typed-in number says so where a formula stood and where the cell was empty, but not as the heading of a new column.
const typed = computed(() => {
  const isTyped = ({ mark, isNumber, formula: now, wasFormula: was, wasShown, shown }: WorkbookPreviewCell) =>
    mark === 'edited' && isNumber && !now && (was || (wasShown == null && shown !== story.newColumn?.heading))
  return new Set(sheet.value.rows.flatMap(row => row.cells.filter(isTyped).map(({ column }) => placeKey({ row: row.index, column }))))
})

const value = useTemplateRef<HTMLElement>('value')
const cut = ref(false)
const whole = ref(false)
const measure = () => {
  if (value.value && !whole.value) {
    cut.value = value.value.scrollWidth > value.value.clientWidth
  }
}
useResizeObserver(value, measure)
watch(cell, async () => {
  whole.value = false
  await nextTick()
  measure()
})

const go = async (name: string, place: GridPlace, focus = false) => {
  sheetName.value = name
  await nextTick()
  await grid.value?.show(place, focus)
}
const goTo = (reference: string) => {
  const found = placeIn(preview, reference)
  if (found) {
    void go(found.sheet, found.place, true)
  }
}
defineExpose({ goTo })

const at = computed(() => edits.value.findIndex(edit => edit.sheet === sheet.value.name && placeKey(edit.place) === placeKey(selected.value)))
const announced = ref('')
const stepEdit = async (by: number) => {
  const all = edits.value
  const next = all[(at.value === -1 ? (by > 0 ? 0 : all.length - 1) : at.value + by + all.length) % all.length]!
  await go(next.sheet, next.place)
  announced.value = [next.sheet, addressOf(next.place), cell.value && readOut(cell.value, stored)].filter(Boolean).join(', ')
}
const stepText = computed(() => {
  if (at.value === -1) {
    return t('shared.inia.workbook.preview.changes', { count: countText(allEdits.value) })
  }
  return t(`shared.inia.workbook.preview.${allEdits.value > edits.value.length ? 'changeShown' : 'change'}`, { at: at.value + 1, count: edits.value.length })
})

const folds = computed(() => preview.sheets.length > MANY_SHEETS)
const isQuiet = (candidate: WorkbookPreviewSheet) => !openable(candidate) && changed(candidate) === 0
const tabbed = computed(() => preview.sheets.filter(candidate => !unopened(candidate) && !(folds.value && isQuiet(candidate))))
const folded = computed(() => (folds.value ? preview.sheets.filter(isQuiet) : []))
const tabLabel = (candidate: WorkbookPreviewSheet) =>
  [
    candidate.name,
    candidate.hidden && t('shared.inia.workbook.preview.hiddenSheet'),
    candidate.edited > 0 && t('shared.inia.workbook.preview.tabEdited', { count: countText(candidate.edited) }, candidate.edited),
    candidate.moved > 0 && t('shared.inia.workbook.preview.tabMoved', { count: countText(candidate.moved) }, candidate.moved),
    !openable(candidate) && t(`shared.inia.workbook.preview.${unopened(candidate) ? 'sheetNotShown' : 'quietSheet'}`),
  ]
    .filter(Boolean)
    .join(', ')

const tabs = useTemplateRef<HTMLElement>('tabs')
const chosenTab = () => tabs.value?.querySelector<HTMLElement>('[aria-selected="true"]')
const revealTab = async () => {
  await nextTick()
  const [strip, tab] = [tabs.value, chosenTab()]
  if (strip && tab && (tab.offsetLeft < strip.scrollLeft || tab.offsetLeft + tab.offsetWidth > strip.scrollLeft + strip.clientWidth)) {
    strip.scrollLeft = tab.offsetLeft - (strip.clientWidth - tab.offsetWidth) / 2
  }
}
onMounted(revealTab)
watch(sheetName, revealTab)
const onTabKey = async (event: KeyboardEvent) => {
  const names = preview.sheets.filter(openable).map(candidate => candidate.name)
  const here = names.indexOf(sheet.value.name)
  const next = { ArrowRight: here + 1, ArrowLeft: here - 1, Home: 0, End: names.length - 1 }[event.key]
  if (next === undefined) {
    return
  }
  event.preventDefault()
  sheetName.value = names[(next + names.length) % names.length]!
  await nextTick()
  chosenTab()?.focus({ preventScroll: true })
}
</script>

<template>
  <div class="preview" data-testid="workbook-preview">
    <div class="preview__bar">
      <span class="preview__address" data-testid="workbook-preview-address">{{ addressOf(selected) }}</span>
      <div class="preview__line">
        <p ref="value" class="preview__value" :class="{ 'preview__value--whole': whole }" data-testid="workbook-preview-cell">
          <template v-if="showsOld"><bdi>{{ cell?.wasShown ?? t('shared.inia.workbook.value.emptyShort') }}</bdi><span class="preview__to" aria-hidden="true">→</span><span class="sr-only">{{ ` ${t('shared.inia.workbook.value.to')} ` }}</span></template>
          <bdi :class="{ preview__now: cell?.mark }">{{ cell?.mark ? shownNow(cell) : cell?.shown }}</bdi>
          <span :id="`${id}-more`">
            <span v-if="formula.now || formula.was" class="preview__part preview__part--formula" dir="ltr"><del v-if="formula.was">{{ formula.was }}</del> {{ formula.now }}</span>
            <span v-if="typed.has(placeKey(selected))" class="preview__part">{{ t('shared.inia.workbook.preview.typed') }}</span>
            <span v-if="same" class="preview__part"><ValueChange v-if="same.values" v-bind="same.values" /><template v-else>{{ same.note }}</template></span>
            <span v-if="keptHere.has(placeKey(selected))" class="preview__part">{{ t('shared.inia.workbook.preview.kept') }}</span>
          </span>
        </p>
      </div>
      <button v-if="cut || whole" type="button" class="preview__step focus-ring" :aria-expanded="whole" :aria-label="t(`shared.inia.workbook.value.${whole ? 'readLess' : 'readAll'}`)" data-testid="workbook-preview-whole" @click="whole = !whole">
        <component :is="whole ? ChevronUp : ChevronDown" aria-hidden="true" />
      </button>
      <span v-if="edits.length > 1" class="preview__steps">
        <button type="button" class="preview__step focus-ring" :aria-label="t('shared.inia.workbook.preview.previousChange')" data-testid="workbook-preview-previous" @click="stepEdit(-1)"><ChevronLeft aria-hidden="true" /></button>
        <span class="preview__at" data-testid="workbook-preview-at">{{ stepText }}</span>
        <button type="button" class="preview__step focus-ring" :aria-label="t('shared.inia.workbook.preview.nextChange')" data-testid="workbook-preview-next" @click="stepEdit(1)"><ChevronRight aria-hidden="true" /></button>
        <span class="sr-only" role="status">{{ announced }}</span>
      </span>
    </div>

    <div :id="`${id}-sheet`" class="preview__grid" role="tabpanel" :aria-label="sheet.name">
      <WorkbookSheet ref="grid" v-model:selected="selected" :sheet="sheet" :styles="preview.styles" :typed="typed" :kept="keptHere" :heading-row="headingRow" :described-by="`${id}-more`" :stored="stored" @list="pressed => emit('list', pressed)" />
    </div>

    <div class="preview__foot">
      <div ref="tabs" class="preview__tabs">
        <div role="tablist" class="preview__tablist" :aria-label="t('shared.inia.workbook.preview.sheets')">
          <button
            v-for="candidate in tabbed"
            :key="candidate.name"
            type="button"
            role="tab"
            class="preview__tab focus-ring focus-ring--inset"
            :class="{ 'preview__tab--quiet': !openable(candidate) }"
            :aria-selected="candidate.name === sheet.name"
            :aria-controls="`${id}-sheet`"
            :aria-disabled="!openable(candidate) || undefined"
            :tabindex="candidate.name === sheet.name ? 0 : -1"
            :aria-label="tabLabel(candidate)"
            :title="tabLabel(candidate)"
            data-testid="workbook-preview-tab"
            @click="openable(candidate) && (sheetName = candidate.name)"
            @keydown="onTabKey"
          >
            <bdi>{{ candidate.name }}</bdi>
            <span v-if="candidate.hidden" class="preview__hidden">{{ t('shared.inia.workbook.preview.hidden') }}</span>
            <span v-if="candidate.edited" class="preview__count">{{ countText(candidate.edited) }}</span>
            <span v-else-if="candidate.moved" class="preview__moved" aria-hidden="true" data-testid="workbook-preview-moved"></span>
          </button>
        </div>
        <button v-for="candidate in preview.sheets.filter(unopened)" :key="candidate.name" type="button" class="preview__tab preview__tab--unopened focus-ring focus-ring--inset" :aria-label="tabLabel(candidate)" :title="tabLabel(candidate)" data-testid="workbook-preview-unopened" @click="emit('list', $event.currentTarget)">
          <bdi>{{ candidate.name }}</bdi>
          <span v-if="candidate.edited" class="preview__count">{{ countText(candidate.edited) }}</span>
          <span v-else class="preview__moved" aria-hidden="true"></span>
        </button>
        <span v-if="folded.length" class="preview__folded" :title="folded.map(candidate => candidate.name).join(', ')" data-testid="workbook-preview-folded">{{ t('shared.inia.workbook.preview.quietSheets', { count: folded.length }, folded.length) }}</span>
      </div>
      <p class="preview__key" data-testid="workbook-preview-key">
        <span v-if="sheet.edited"><span class="preview__swatch preview__swatch--edited" aria-hidden="true"></span>{{ t('shared.inia.workbook.preview.keyEdited') }}</span>
        <span v-if="sheet.moved"><span class="preview__swatch preview__swatch--moved" aria-hidden="true"></span>{{ t(`shared.inia.workbook.preview.${stored ? 'keyStored' : 'keyMoved'}`) }}</span>
        <span v-if="typed.size"><span aria-hidden="true">* </span>{{ t('shared.inia.workbook.preview.typed') }}</span>
        <span v-if="keptHere.size"><span aria-hidden="true">? </span>{{ t('shared.inia.workbook.preview.kept') }}</span>
      </p>
    </div>
  </div>
</template>

<style scoped>
.preview {
  display: grid;
  grid-template: auto minmax(0, 1fr) auto / minmax(0, 1fr);
  overflow: hidden;
  min-width: 0;
  height: max(260px, min(56dvh, 520px));
  border: 1px solid var(--stroke-hover);
  border-radius: var(--radius-small);
  background: var(--bg-0);
}

.preview__bar {
  display: flex;
  align-items: center;
  gap: 10px;
  min-height: 34px;
  padding: 4px 6px 4px 0;
  border-bottom: 1px solid var(--stroke-hover);
  background: var(--bg-1);
  font-size: 13px;
}

.preview__address {
  flex: none;
  min-width: 56px;
  padding: 2px 8px;
  border-inline-end: 1px solid var(--stroke-hover);
  color: var(--text-secondary);
  font-weight: 600;
  text-align: center;
}

.preview__line {
  flex: 1;
  min-width: 0;
}

.preview__value {
  overflow: hidden;
  margin: 0;
  color: var(--text-secondary);
  font-variant-numeric: tabular-nums;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.preview__value--whole {
  overflow-y: auto;
  max-height: 132px;
  overflow-wrap: anywhere;
  white-space: normal;
}

.preview__to {
  margin-inline: 0.45em;
}

.preview__now {
  color: var(--text-primary);
  font-weight: 700;
}

.preview__part {
  margin-inline-start: 12px;
  padding-inline-start: 12px;
  border-inline-start: 1px solid var(--stroke-hover);
}

.preview__part--formula {
  font-family: var(--font-mono, ui-monospace, monospace);
  font-size: 12px;
}

.preview__steps {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 2px;
}

.preview__step {
  display: grid;
  place-items: center;
  width: 26px;
  height: 26px;
  border-radius: var(--radius-small);
  color: var(--text-secondary);
}

.preview__step:hover {
  background: var(--bg-2);
  color: var(--text-primary);
}

.preview__step svg {
  width: 16px;
  height: 16px;
}

.preview__at {
  color: var(--text-secondary);
  font-variant-numeric: tabular-nums;
}

.preview__grid {
  min-width: 0;
  min-height: 0;
}

.preview__foot {
  display: flex;
  align-items: stretch;
  gap: 12px;
  min-width: 0;
  border-top: 1px solid var(--stroke-hover);
}

.preview__tabs {
  position: relative;
  display: flex;
  flex: 1;
  overflow-x: auto;
  min-width: 0;
  padding-inline-start: 8px;
  scrollbar-width: none;
}

.preview__tablist {
  display: flex;
}

.preview__tab {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 6px;
  height: 32px;
  padding: 0 12px;
  border-inline-end: 1px solid var(--stroke);
  color: var(--text-secondary);
  font-size: 13px;
  white-space: nowrap;
}

.preview__tab[aria-selected='true'] {
  background: var(--bg-1);
  box-shadow: inset 0 -2px 0 var(--accent-info-border);
  color: var(--text-primary);
  font-weight: 600;
}

.preview__tab--quiet {
  color: var(--text-muted);
  cursor: default;
}

.preview__hidden,
.preview__folded {
  color: var(--text-secondary);
  font-size: 12px;
  font-weight: 400;
}

.preview__hidden {
  font-style: italic;
}

.preview__folded {
  flex: none;
  align-self: center;
  padding-inline: 12px;
  white-space: nowrap;
}

.preview__tab--unopened bdi {
  text-decoration: underline;
  text-decoration-color: var(--text-muted);
  text-decoration-style: dotted;
  text-underline-offset: 4px;
}

.preview__moved {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--accent-info-border);
}

.preview__count {
  padding: 0 6px;
  border: 1px solid var(--accent-info-border);
  border-radius: 9px;
  background: color-mix(in srgb, var(--accent-info) 22%, var(--bg-1));
  color: var(--accent-info);
  font-size: 11px;
  font-weight: 600;
  line-height: 16px;
}

.preview__key {
  display: flex;
  flex: none;
  flex-wrap: wrap;
  align-items: center;
  gap: 2px 14px;
  margin: 0;
  padding-inline-end: 10px;
  color: var(--text-secondary);
  font-size: 12px;
}

.preview__swatch {
  display: inline-block;
  width: 13px;
  height: 13px;
  margin-inline-end: 5px;
  vertical-align: -2px;
  border: 1px solid var(--stroke-hover);
  background: var(--bg-1);
}

.preview__swatch--edited {
  border: 1.5px solid var(--accent-info-border);
  background: color-mix(in srgb, var(--accent-info) 22%, var(--bg-1));
}

.preview__swatch--moved {
  background: color-mix(in srgb, var(--accent-info) 9%, var(--bg-1));
}

@media (max-width: 640px) {
  .preview {
    flex: 1 0 260px;
    height: auto;
  }

  .preview__foot {
    flex-direction: column;
    gap: 0;
  }

  .preview__key {
    padding: 5px 10px;
    border-top: 1px solid var(--stroke);
  }
}

@media (max-width: 400px) {
  .preview__bar {
    flex-wrap: wrap;
    gap: 0 10px;
  }

  .preview__line {
    flex-basis: 140px;
  }

  .preview__steps {
    margin-inline-start: auto;
  }
}
</style>
