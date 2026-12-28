<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { WorkbookPreviewSheet, WorkbookPreviewStyle } from '@/api/workflowReports/schema'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import { columnLetters, HEADER_HEIGHT, inkOn, layoutOf, NUMBER_WIDTH, oldValueOf, placeKey, type GridCell, type GridGap, type GridPlace, type GridRow, type GridSkip } from '@/lib/workbookGrid'

const { sheet, styles, typed, kept, headingRow = null, describedBy, stored = false } = defineProps<{
  sheet: WorkbookPreviewSheet
  styles: readonly WorkbookPreviewStyle[]
  /** The cells to mark as typed in, by their place. */
  typed: ReadonlySet<string>
  /** The cells whose result is not known until Excel recalculates them, by their place. */
  kept: ReadonlySet<string>
  /** The row of the column headings, which stays in view while the sheet scrolls. */
  headingRow?: number | null
  /** The element that says more of the selected cell, such as its formula. */
  describedBy?: string
  /** The results are the ones the file stores, because the workbook was not recalculated. */
  stored?: boolean
}>()
const emit = defineEmits<{ list: [pressed: EventTarget | null] }>()
const selected = defineModel<GridPlace | null>('selected', { required: true })

// Enough to show that the sheet goes on under the cell.
const ROOM_BELOW = 40

const { t } = useI18n()
const { countText, readOut } = useWorkbookWords()
const box = useTemplateRef<HTMLElement>('box')

const room = ref(0)
const layout = computed(() => layoutOf(sheet, styles, { room: room.value, headingRow }))
const shownRows = computed(() => layout.value.rows.flatMap(row => (row.kind === 'line' ? [row] : [])))
const isCell = (cell: GridCell | GridSkip): cell is GridCell => 'data' in cell
const cellsIn = (row: GridRow | undefined) => row?.cells.filter(isCell) ?? []
const stuckColumns = computed(() => new Map(layout.value.columns.flatMap(column => (column.kind === 'line' && column.stuckAt !== null ? [[column.index, column.stuckAt] as const] : []))))
const isSelected = (cell: GridPlace) => selected.value?.row === cell.row && selected.value.column === cell.column

const labelOf = (cell: GridCell) => {
  const { data } = cell
  const notKnown = kept.has(placeKey(cell)) ? t('shared.inia.workbook.preview.kept') : null
  if (!data?.mark) {
    return notKnown ? `${data?.shown ?? ''}, ${notKnown}` : undefined
  }
  return [readOut(data, stored), typed.has(placeKey(cell)) && t('shared.inia.workbook.preview.typed'), notKnown].filter(Boolean).join(', ')
}

// A text that runs on lies over the cells after it, so those that stick to the side as well must not cover it.
const stickOf = (row: GridRow, cell: GridCell) => {
  const across = stuckColumns.value.get(cell.column)
  if (across === undefined && row.stuckAt === null) {
    return {}
  }
  return {
    position: 'sticky' as const,
    zIndex: (across === undefined ? 0 : 2) + (row.stuckAt === null ? 0 : 4) + (cell.reach === null ? 0 : 1),
    ...(across === undefined ? {} : { insetInlineStart: `${across}px` }),
    ...(row.stuckAt === null ? {} : { top: `${row.stuckAt}px` }),
  }
}

const lookOf = ({ look, data, reach }: GridCell) => ({
  fontWeight: look.bold ? 700 : undefined,
  textAlign: reach === null ? (look.align ?? (data?.isNumber ? 'right' : undefined)) : undefined,
  paddingInlineStart: look.indent ? `${6 + look.indent * 9}px` : undefined,
  ...(look.fill && !data?.mark ? { '--sheet-fill': look.fill, color: inkOn(look.fill) } : {}),
})

const leftOut = (gap: GridGap) => gap.moved + gap.edited
const gapText = (gap: GridGap, across: boolean) => {
  const [first, last] = across ? [columnLetters(gap.first), columnLetters(gap.last)] : [String(gap.first), String(gap.last)]
  const text = t(`shared.inia.workbook.preview.${across ? 'columnGap' : 'rowGap'}.${gap.hidden ? 'hidden' : 'left'}`, { first, last }, gap.last - gap.first + 1)
  const changed = leftOut(gap)
  return changed > 0 ? `${text}, ${t('shared.inia.workbook.preview.gapChanged', { count: countText(changed) }, changed)}` : text
}
const shortGapText = ({ first, last }: GridGap) => t('shared.inia.workbook.preview.columnGap.short', { first: columnLetters(first), last: columnLetters(last) }, last - first + 1)

const elementOf = (place: GridPlace) => box.value?.querySelector<HTMLElement>(`[data-place="${place.row}:${place.column}"]`)

// The sheet scrolls to the edge of a column, so that no figure beside the labels is cut in half.
const columnStartFrom = (wanted: number, last: number) => {
  let start = NUMBER_WIDTH
  for (const column of layout.value.columns) {
    if (start >= wanted) {
      break
    }
    start += column.size
  }
  return Math.min(start, last)
}

const reveal = (place: GridPlace, centre: boolean) => {
  const element = elementOf(place)
  const view = box.value
  if (!element || !view) {
    return
  }
  const stuckAcross = NUMBER_WIDTH + layout.value.columns.reduce((total, column) => total + (column.kind === 'line' && column.stuckAt !== null && column.index !== place.column ? column.size : 0), 0)
  const stuckDown = HEADER_HEIGHT + layout.value.rows.reduce((total, row) => total + (row.kind === 'line' && row.stuckAt !== null ? row.size : 0), 0)
  const { offsetTop: top, offsetLeft: left, offsetHeight: height, offsetWidth: width } = element
  if (centre && top + height < view.clientHeight - ROOM_BELOW) {
    view.scrollTop = 0
  } else if (centre || top < view.scrollTop + stuckDown || top + height > view.scrollTop + view.clientHeight) {
    const above = centre ? Math.max(stuckDown, (view.clientHeight - height) / 2) : top < view.scrollTop + stuckDown ? stuckDown : view.clientHeight - height - 4
    view.scrollTop = Math.max(0, top - above)
  }
  if (sheet.rightToLeft) {
    element.scrollIntoView?.({ block: 'nearest', inline: 'nearest' })
  } else if (left < view.scrollLeft + stuckAcross || left + width > view.scrollLeft + view.clientWidth) {
    const ahead = left < view.scrollLeft + stuckAcross ? stuckAcross : Math.max(stuckAcross, view.clientWidth - width - 60)
    view.scrollLeft = Math.max(0, columnStartFrom(left - ahead + stuckAcross, left) - stuckAcross)
  }
}

const show = async (wanted: GridPlace, focus = false) => {
  const place = cellsIn(shownRows.value.find(row => row.index === wanted.row)).find(cell => cell.column <= wanted.column && wanted.column <= cell.lastColumn) ?? wanted
  selected.value = { row: place.row, column: place.column }
  await nextTick()
  reveal(place, true)
  if (focus) {
    elementOf(place)?.focus({ preventScroll: true })
  }
}
defineExpose({ show })

const pick = (place: GridPlace) => {
  selected.value = { row: place.row, column: place.column }
  elementOf(place)?.focus({ preventScroll: true })
}

const step = (from: GridPlace, down: number, across: number): GridPlace | null => {
  const rows = shownRows.value
  const rowAt = rows.findIndex(row => row.index === from.row)
  if (down !== 0) {
    for (let at = rowAt + down; at >= 0 && at < rows.length; at += down) {
      const cell = cellsIn(rows[at]).find(candidate => candidate.column <= from.column && from.column <= candidate.lastColumn)
      if (cell) {
        return cell
      }
    }
    return null
  }
  const cells = cellsIn(rows[rowAt])
  return cells[cells.findIndex(cell => cell.column === from.column) + across] ?? null
}

const onKeydown = async (event: KeyboardEvent) => {
  const from = selected.value
  if (!from || event.altKey) {
    return
  }
  const leap = event.ctrlKey || event.metaKey
  const rows = shownRows.value
  const cellsOf = (row: number) => cellsIn(rows.find(candidate => candidate.index === row))
  const ahead = sheet.rightToLeft ? -1 : 1
  const target = {
    ArrowUp: () => (leap ? cellsOf(rows[0]!.index).find(cell => cell.column === from.column) : step(from, -1, 0)),
    ArrowDown: () => (leap ? cellsOf(rows.at(-1)!.index).find(cell => cell.column === from.column) : step(from, 1, 0)),
    ArrowLeft: () => step(from, 0, -ahead),
    ArrowRight: () => step(from, 0, ahead),
    Home: () => (leap ? cellsIn(rows[0])[0] : cellsOf(from.row)[0]),
    End: () => (leap ? cellsIn(rows.at(-1)).at(-1) : cellsOf(from.row).at(-1)),
  }[event.key]
  if (!target) {
    return
  }
  event.preventDefault()
  const place = target()
  if (place) {
    selected.value = { row: place.row, column: place.column }
    await nextTick()
    reveal(place, false)
    elementOf(place)?.focus({ preventScroll: true })
  }
}

const watcher = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(([entry]) => (room.value = Math.floor(entry!.contentRect.width)))
onMounted(async () => {
  if (box.value) {
    room.value = box.value.clientWidth
    watcher?.observe(box.value)
  }
  await nextTick()
  if (selected.value) {
    reveal(selected.value, true)
  }
})
onBeforeUnmount(() => watcher?.disconnect())
watch(() => sheet.name, async () => {
  await nextTick()
  if (selected.value) {
    reveal(selected.value, true)
  }
})
</script>

<template>
  <div ref="box" class="sheet" :dir="sheet.rightToLeft ? 'rtl' : 'ltr'" data-testid="workbook-sheet">
    <table
      role="grid"
      aria-readonly="true"
      aria-rowcount="-1"
      aria-colcount="-1"
      class="sheet__table"
      :style="{ width: `${layout.width}px` }"
      :aria-label="t('shared.inia.workbook.preview.grid', { sheet: sheet.name })"
    >
      <colgroup>
        <col :style="{ width: `${NUMBER_WIDTH}px` }" />
        <col v-for="column in layout.columns" :key="column.kind === 'line' ? column.index : `gap-${column.first}`" :style="{ width: `${column.size}px` }" />
      </colgroup>
      <thead>
        <tr>
          <td class="sheet__corner"></td>
          <template v-for="column in layout.columns" :key="column.kind === 'line' ? column.index : `gap-${column.first}`">
            <th
              v-if="column.kind === 'line'"
              scope="col"
              class="sheet__letter"
              :aria-colindex="column.index"
              :class="{ 'sheet__letter--on': selected?.column === column.index, 'sheet__stuck': column.stuckAt !== null }"
              :style="column.stuckAt === null ? undefined : { insetInlineStart: `${column.stuckAt}px` }"
              :title="column.hidden ? t('shared.inia.workbook.preview.hiddenColumn') : undefined"
            >
              {{ column.letters }}<span v-if="column.hidden" class="sr-only">{{ `, ${t('shared.inia.workbook.preview.hiddenColumn')}` }}</span>
            </th>
            <th v-else scope="col" class="sheet__letter sheet__letter--gap" :title="gapText(column, true)">
              <button v-if="leftOut(column) > 0" type="button" class="sheet__left-out focus-ring" data-testid="workbook-sheet-left-out" @click="emit('list', $event.currentTarget)">
                {{ shortGapText(column) }}<span class="sr-only">{{ `. ${gapText(column, true)}. ${t('shared.inia.workbook.preview.seeList')}` }}</span>
              </button>
              <template v-else>
                <span v-if="!column.quiet" aria-hidden="true">{{ shortGapText(column) }}</span>
                <span class="sr-only">{{ gapText(column, true) }}</span>
              </template>
            </th>
          </template>
        </tr>
      </thead>
      <tbody>
        <template v-for="row in layout.rows" :key="row.kind === 'line' ? row.index : `gap-${row.first}`">
          <tr v-if="row.kind === 'line'" :aria-rowindex="row.index" :style="{ height: `${row.size}px` }">
            <th
              scope="row"
              class="sheet__number"
              :class="{ 'sheet__number--on': selected?.row === row.index, 'sheet__number--frozen': row.stuckAt !== null }"
              :style="row.stuckAt === null ? undefined : { top: `${row.stuckAt}px` }"
              :title="row.hidden ? t('shared.inia.workbook.preview.hiddenRow') : undefined"
            >
              {{ row.index }}<span v-if="row.hidden" class="sr-only">{{ `, ${t('shared.inia.workbook.preview.hiddenRow')}` }}</span>
            </th>
            <template v-for="cell in row.cells" :key="isCell(cell) ? cell.column : `gap-${cell.skip}`">
              <td v-if="!isCell(cell)" class="sheet__skip"></td>
              <td
                v-else
                role="gridcell"
                class="sheet__cell"
                :class="[
                  cell.data?.mark && `sheet__cell--${cell.data.mark}`,
                  {
                    'sheet__cell--on': isSelected(cell),
                    'sheet__cell--wrap': cell.look.wrap,
                    'sheet__cell--above': cell.look.lineAbove,
                    'sheet__cell--below': cell.look.lineBelow,
                    'sheet__cell--long': cell.reach !== null,
                  },
                ]"
                :style="[lookOf(cell), stickOf(row, cell)]"
                :colspan="cell.columnSpan > 1 ? cell.columnSpan : undefined"
                :rowspan="cell.rowSpan > 1 ? cell.rowSpan : undefined"
                :aria-colindex="cell.column"
                :tabindex="isSelected(cell) ? 0 : -1"
                :aria-selected="isSelected(cell)"
                :aria-label="labelOf(cell)"
                :aria-describedby="isSelected(cell) ? describedBy : undefined"
                :data-place="placeKey(cell)"
                :data-mark="cell.data?.mark || undefined"
                @click="pick(cell)"
                @keydown="onKeydown"
              >
                <del v-if="oldValueOf(cell.data)" class="sheet__old" dir="auto">{{ oldValueOf(cell.data) }}</del>
                <span class="sheet__text" dir="auto" :style="cell.reach === null ? undefined : { width: `${cell.reach - 12}px` }"><span v-if="typed.has(placeKey(cell))" class="sheet__note" aria-hidden="true">*</span><span v-if="kept.has(placeKey(cell))" class="sheet__note" aria-hidden="true">?</span>{{ cell.data?.shown }}</span>
              </td>
            </template>
          </tr>
          <tr v-else class="sheet__gap" :class="{ 'sheet__gap--quiet': row.quiet }" data-testid="workbook-sheet-gap">
            <td :colspan="layout.columns.length + 1" :title="row.quiet ? gapText(row, false) : undefined">
              <span class="sheet__gap-text" :class="{ 'sr-only': row.quiet }">
                {{ gapText(row, false) }}
                <button v-if="leftOut(row) > 0" type="button" class="sheet__left-out focus-ring" data-testid="workbook-sheet-left-out" @click="emit('list', $event.currentTarget)">{{ t('shared.inia.workbook.preview.seeList') }}</button>
              </span>
            </td>
          </tr>
        </template>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.sheet {
  --line: var(--stroke);
  position: relative;
  overflow: auto;
  height: 100%;
  background: var(--bg-1);
  color: var(--text-primary);
  font-size: 13px;
  line-height: 1.3;
  scrollbar-width: thin;
}

.sheet__table {
  table-layout: fixed;
  border-spacing: 0;
  border-collapse: separate;
}

.sheet__corner,
.sheet__letter,
.sheet__number {
  position: sticky;
  z-index: 8;
  background: var(--bg-0);
  color: var(--text-secondary);
  font-size: 11px;
  font-weight: 500;
  text-align: center;
  user-select: none;
}

.sheet__corner,
.sheet__letter {
  top: 0;
  height: 24px;
  border-block-end: 1px solid var(--stroke-hover);
  border-inline-end: 1px solid var(--line);
}

.sheet__corner {
  z-index: 10;
  inset-inline-start: 0;
}

.sheet__letter.sheet__stuck {
  z-index: 9;
}

.sheet__letter--gap {
  overflow: hidden;
  color: var(--text-muted);
  font-style: italic;
  white-space: nowrap;
}

.sheet__number {
  inset-inline-start: 0;
  border-block-end: 1px solid var(--line);
  border-inline-end: 1px solid var(--stroke-hover);
}

.sheet__number--frozen {
  z-index: 9;
}

.sheet__letter--on,
.sheet__number--on {
  background: var(--bg-3);
  color: var(--text-primary);
  font-weight: 700;
}

.sheet__cell {
  position: relative;
  overflow: hidden;
  padding: 0 6px;
  border-block-end: 1px solid var(--line);
  border-inline-end: 1px solid var(--line);
  background: var(--sheet-fill, var(--bg-1));
  cursor: cell;
  font-variant-numeric: tabular-nums;
  outline: none;
  vertical-align: middle;
}

.sheet__cell--above {
  border-block-start: 1px solid currentcolor;
}

.sheet__cell--below {
  border-block-end-color: currentcolor;
}

.sheet__cell--long {
  overflow: visible;
}

.sheet__text {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.sheet__cell--long .sheet__text {
  position: relative;
  z-index: 1;
}

.sheet__cell--wrap .sheet__text {
  display: -webkit-box;
  overflow-wrap: anywhere;
  white-space: normal;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 3;
}

.sheet__cell--edited {
  background: color-mix(in srgb, var(--accent-info) 22%, var(--bg-1));
  box-shadow: inset 0 0 0 1px var(--accent-info-border);
  color: var(--text-primary);
}

.sheet__cell--edited .sheet__text {
  font-weight: 700;
}

.sheet__cell--moved {
  background: color-mix(in srgb, var(--accent-info) 9%, var(--bg-1));
}

.sheet__note {
  margin-inline-end: 2px;
  color: var(--text-primary);
  font-weight: 700;
}

.sheet__old {
  display: block;
  overflow: hidden;
  color: var(--text-secondary);
  font-size: 11px;
  font-weight: 400;
  text-decoration-color: color-mix(in srgb, currentcolor 45%, transparent);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.sheet__cell--edited .sheet__old {
  color: var(--text-primary);
}

.sheet__cell--on {
  z-index: 1;
  outline: 2px solid var(--accent-info-border);
  outline-offset: -1px;
}

.sheet__cell--on:focus-visible {
  outline-width: 3px;
}

.sheet__skip,
.sheet__letter--gap {
  background: repeating-linear-gradient(135deg, var(--bg-0) 0 5px, var(--bg-1) 5px 10px);
}

.sheet__skip {
  border-inline-end: 1px solid var(--line);
}

.sheet__gap--quiet td {
  height: 7px;
  padding: 0;
  line-height: 0;
}

.sheet__gap:not(.sheet__gap--quiet) td {
  height: 25px;
}

.sheet__gap td {
  border-block-end: 1px solid var(--line);
  background: repeating-linear-gradient(135deg, var(--bg-0) 0 5px, var(--bg-1) 5px 10px);
}

.sheet__gap-text {
  position: sticky;
  padding: 1px 8px;
  border-radius: var(--radius-small);
  background: var(--bg-1);
  color: var(--text-secondary);
  font-size: 12px;
  inset-inline-start: 52px;
}

.sheet__left-out {
  border-radius: var(--radius-small);
  color: var(--accent-info);
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 3px;
}

.sheet__gap .sheet__left-out {
  min-height: 24px;
  margin-inline-start: 6px;
}
</style>
