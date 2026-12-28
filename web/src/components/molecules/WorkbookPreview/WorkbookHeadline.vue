<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { WorkbookPreview } from '@/api/workflowReports/schema'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import { useWorkbookWords, type WorkbookValue } from '@/composables/useWorkbookWords'
import { cellAt, placeIn } from '@/lib/workbookGrid'
import { briefOf, rankedResultsOf, showsMove, showsSymbol, turnsAdverse, type StoryCell, type WorkbookStory } from '@/lib/workbookStory'

const { story, preview = null, resultsKnown = false } = defineProps<{
  story: WorkbookStory
  preview?: WorkbookPreview | null
  /** The workbook passed its check and was recalculated, so a result that is not named did not move. */
  resultsKnown?: boolean
}>()
const emit = defineEmits<{ show: [cell: string]; list: [pressed: EventTarget | null] }>()

interface Part {
  key: string
  name: string
  value?: WorkbookValue | null
  caution?: boolean
  /** The cells it is about, in the order the presses open them. */
  cells?: string[]
  /** It counts what the sheet does not mark, so it opens the list. */
  list?: boolean
}

const { t } = useI18n()
const { countText, lineOf, nameOf, valueOf } = useWorkbookWords()

const counted = (key: string, count: number) => t(`shared.inia.workbook.${key}`, { count: countText(count) }, count)
// The sheet shows a cell in its own format, which an older draft does not hold.
const shownIn = (cell: StoryCell): WorkbookValue => {
  const found = preview && placeIn(preview, cell.cell)
  const shown = found && cellAt(preview, found)
  return valueOf(cell, shown?.mark ? { was: shown.wasShown ?? null, now: shown.shown ?? null, wasUnknown: false } : cell)
}
const cellsOf = (cells: readonly StoryCell[]) => cells.map(({ cell }) => cell)

const result = computed(() =>
  rankedResultsOf(story, cell => showsSymbol(shownIn(cell))).find(cell => {
    const { was, now } = shownIn(cell)
    return showsMove(cell) && was !== now
  }),
)
const replaced = computed(() => story.edits.filter(edit => edit.formula?.replacedBy))
const toCheck = computed<Part[]>(() => {
  const others = briefOf(story).striking.filter(cell => cell !== result.value)
  return others.length > 0 ? [{ key: 'striking', caution: true, cells: cellsOf(others), name: counted('preview.moreStriking', others.length) }] : []
})

const parts = computed<Part[]>(() => {
  const { name, cell } = lineOf(story)
  const [first] = replaced.value
  const edit = { key: 'edit', name, value: cell && { ...shownIn(cell), ...(first && { reason: null, stored: null }) }, cells: cellsOf(cell ? [cell] : story.edits.slice(0, 1)) }
  const moved = result.value ? [{ key: 'result', name: nameOf(result.value), value: shownIn(result.value), caution: turnsAdverse(result.value), cells: [result.value.cell] }] : []
  if (!first) {
    return [edit, ...moved, ...toCheck.value]
  }
  const words = cell ? t(`shared.inia.workbook.formula.replaced.${first.formula!.replacedBy}`) : counted('preview.replaced', replaced.value.length)
  return [edit, { key: 'replaced', caution: true, cells: cellsOf(replaced.value), name: words }, ...moved]
})

const notes = computed<Part[]>(() => {
  const total = (key: 'moved' | 'unknown') => preview?.sheets.reduce((sum, sheet) => sum + (sheet[key] ?? 0), 0) ?? 0
  const [marked, unknown] = [total('moved'), total('unknown')]
  const moved = story.listed + story.unlisted
  return [
    ...(replaced.value.length > 0 ? toCheck.value : []),
    ...(resultsKnown && moved + marked + unknown === 0 && story.kept.length === 0 && !story.allNew ? [{ key: 'none', name: t('shared.inia.workbook.view.brief.none') }] : []),
    ...(preview && moved > marked ? [{ key: 'unmarked', name: counted('preview.unmarked', moved - marked), list: true }] : []),
    ...(unknown > 0 ? [{ key: 'unknown', name: counted('preview.unknown', unknown) }] : []),
    ...(story.kept.length > 0 ? [{ key: 'kept', name: counted('view.brief.kept', story.kept.length), cells: story.kept }] : []),
  ]
})

const reachable = ({ cells = [] }: Part) => (preview ? cells.filter(cell => placeIn(preview, cell)) : [])
const lines = computed(() => [parts.value, notes.value].filter(line => line.length > 0).map(line => line.map(part => ({ ...part, cells: reachable(part) }))))

const presses = new Map<string, number>()
const press = ({ key, cells, list }: Part & { cells: string[] }, event: Event) => {
  if (list) {
    emit('list', event.currentTarget)
    return
  }
  const turn = presses.get(key) ?? 0
  presses.set(key, turn + 1)
  emit('show', cells[turn % cells.length]!)
}
</script>

<template>
  <div class="headline">
    <p v-for="(line, index) in lines" :key="index" class="headline__line" :class="{ 'headline__line--notes': index > 0 }" :data-testid="index === 0 ? 'workbook-headline' : 'workbook-headline-notes'">
      <template v-for="part in line" :key="part.key">
        <button
          v-if="part.cells.length || part.list"
          type="button"
          class="headline__part headline__part--link focus-ring"
          :class="{ 'headline__part--caution': part.caution }"
          :data-testid="`workbook-headline-${part.key}`"
          @click="press(part, $event)"
        >
          <span class="headline__name" dir="auto">{{ part.name }}</span>
          <template v-if="part.value">{{ ' ' }}<ValueChange v-bind="part.value" /></template>
        </button>
        <span v-else class="headline__part" :class="{ 'headline__part--caution': part.caution }" :data-testid="`workbook-headline-${part.key}`">
          <span class="headline__name" dir="auto">{{ part.name }}</span>
          <template v-if="part.value">{{ ' ' }}<ValueChange v-bind="part.value" /></template>
        </span>
      </template>
    </p>
  </div>
</template>

<style scoped>
.headline {
  display: grid;
  gap: 4px;
  min-width: 0;
}

.headline__line {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 4px 28px;
  margin: 0;
  font-size: 15px;
}

.headline__line--notes {
  color: var(--text-secondary);
  font-size: 13px;
}

.headline__part {
  display: inline-flex;
  flex-wrap: wrap;
  gap: 0 8px;
  min-width: 0;
  border-radius: var(--radius-small);
  text-align: start;
  overflow-wrap: anywhere;
}

.headline__line:not(.headline__line--notes) .headline__name {
  font-weight: 600;
}

.headline__part--link .headline__name {
  text-decoration: underline;
  text-decoration-color: var(--text-muted);
  text-decoration-style: dotted;
  text-underline-offset: 4px;
}

.headline__part--link:hover .headline__name {
  text-decoration-color: currentcolor;
  text-decoration-style: solid;
}

.headline__part--caution,
.headline__part--caution :deep(.value-change__now) {
  color: var(--accent-warning);
}
</style>
