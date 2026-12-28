<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import WorkbookText from '@/components/molecules/WorkbookChanges/WorkbookText.vue'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import { LONG_TEXT, type StoryCell, type WorkbookStory } from '@/lib/workbookStory'

const { story, reason, headingId, open = false } = defineProps<{
  story: WorkbookStory
  reason: string
  headingId: string
  /** The changes still wait for a decision. */
  open?: boolean
}>()

const { t } = useI18n()
const { countText, nameOf, placeOf } = useWorkbookWords()

const groups = computed(() => [
  { isEdits: true, title: t('shared.inia.workbook.view.brief.edits'), count: null, cells: story.edits },
  ...story.sheets.map(({ sheet, cells }) => ({ isEdits: false, title: sheet, count: t('shared.inia.workbook.view.list.results', { count: countText(cells.length) }, cells.length), cells })),
])

const formulaOf = ({ formula }: StoryCell) => {
  if (!formula) {
    return null
  }
  const { was, now, replacedBy } = formula
  if (replacedBy) {
    return t(`shared.inia.workbook.formula.replacedFrom.${replacedBy}`, { was })
  }
  return was ? t('shared.inia.workbook.formula.changed', { was, now }) : t('shared.inia.workbook.formula.added', { now })
}
const isLong = ({ was, now }: StoryCell) => Math.max(was?.length ?? 0, now?.length ?? 0) > LONG_TEXT
const readsSame = ({ was, now, wasUnknown }: StoryCell) => was !== null && was === now && !wasUnknown
const notesOf = (cell: StoryCell) => [formulaOf(cell), cell.kept && t('shared.inia.workbook.preview.kept')].filter(note => typeof note === 'string')
</script>

<template>
  <div class="list" data-testid="workbook-list">
    <section v-for="(group, index) in groups" :key="index" :aria-labelledby="`${headingId}-group-${index}`">
      <h3 :id="`${headingId}-group-${index}`" class="list__title"><bdi>{{ group.title }}</bdi> <span v-if="group.count" class="list__count">{{ group.count }}</span></h3>
      <p v-if="group.cells.length === 0" class="list__note" data-testid="workbook-edits-none">{{ t('shared.inia.workbook.digest.none') }}</p>
      <ul class="list__cells">
        <li v-for="cell in group.cells" :key="cell.cell" class="list__cell" :class="{ 'list__cell--long': isLong(cell) }" data-testid="workbook-list-cell">
          <span class="list__name"><bdi>{{ nameOf(cell) }}</bdi><span v-if="cell.label || cell.heading" class="list__place">{{ group.isEdits ? placeOf(cell) : cell.address }}</span></span>
          <span v-if="cell.kind === 'unknown' && !cell.kept" class="list__value">{{ t('shared.inia.workbook.value.newNotKnown') }}</span>
          <span v-else class="list__value">
            <template v-if="!cell.wasUnknown && !readsSame(cell)"><WorkbookText :text="cell.was ?? t('shared.inia.workbook.value.emptyShort')" /><span class="list__to" aria-hidden="true">→</span><span class="sr-only">{{ ` ${t('shared.inia.workbook.value.to')} ` }}</span></template>
            <WorkbookText class="list__now" :text="cell.now ?? t('shared.inia.workbook.value.emptyShort')" />
          </span>
          <ValueChange v-if="readsSame(cell) && !cell.formula && cell.stored" class="list__note" v-bind="cell.stored" />
          <span v-for="note in notesOf(cell)" :key="note" class="list__note" dir="auto">{{ note }}</span>
        </li>
      </ul>
      <p v-if="group.isEdits && reason" class="list__note" dir="auto" data-testid="workbook-reason"><span class="sr-only">{{ t('shared.inia.changes.reason') }}</span> {{ reason }}</p>
      <p v-if="group.isEdits && open" class="list__note" data-testid="workbook-data-download">{{ t('shared.inia.workbook.view.dataDownload') }}</p>
    </section>
    <p v-if="story.unlisted" class="list__note" data-testid="workbook-list-more">{{ t('shared.inia.workbook.view.list.more', { count: countText(story.unlisted) }, story.unlisted) }}</p>
  </div>
</template>

<style scoped>
.list {
  display: grid;
  gap: 22px;
  min-width: 0;
}

.list > section {
  display: grid;
  gap: 8px;
  min-width: 0;
}

.list__title,
.list__note {
  margin: 0;
}

.list__title {
  font-size: 15px;
  font-weight: 700;
}

.list__count,
.list__note,
.list__place {
  color: var(--text-secondary);
  font-size: 13px;
  font-weight: 400;
}

.list__cells {
  margin: 0;
  padding: 0;
  list-style: none;
}

.list__cell {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, auto);
  gap: 2px 20px;
  padding: 7px 0;
  border-top: 1px solid var(--stroke);
}

.list__place {
  margin-inline-start: 8px;
}

.list__value {
  max-width: 34ch;
  color: var(--text-secondary);
  font-variant-numeric: tabular-nums;
  text-align: end;
}

.list__to {
  margin-inline: 0.45em;
}

.list__now {
  color: var(--text-primary);
  font-weight: 700;
}

.list__cell .list__note {
  grid-column: 1 / -1;
  overflow-wrap: anywhere;
}

.list__cell--long {
  grid-template-columns: minmax(0, 1fr);
}

.list__cell--long .list__value {
  max-width: none;
  text-align: start;
}

@media (max-width: 640px) {
  .list__cell {
    grid-template-columns: minmax(0, 1fr);
  }

  .list__value {
    max-width: none;
    text-align: start;
  }
}
</style>
