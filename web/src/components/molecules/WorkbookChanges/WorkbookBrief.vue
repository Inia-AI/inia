<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ChevronRight } from '@lucide/vue'
import type { ReportProposalWorkbook } from '@/api/reportConversation/schema'
import ValueChange from '@/components/atoms/ValueChange/ValueChange.vue'
import WorkbookNewColumn from '@/components/molecules/WorkbookChanges/WorkbookNewColumn.vue'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import { briefOf, filledWith, type StoryCell, type WorkbookStory } from '@/lib/workbookStory'

const { workbook, story, headingId } = defineProps<{
  workbook: ReportProposalWorkbook
  story: WorkbookStory
  headingId: string
}>()
const emit = defineEmits<{ detail: [pressed: EventTarget | null] }>()

const { t } = useI18n()
const { columnTitle, countText, distinctNames, valueOf } = useWorkbookWords()

const brief = computed(() => briefOf(story))
const editNames = computed(() => distinctNames(brief.value.edits))
const resultNames = computed(() => distinctNames(brief.value.results))
const single = computed(() => story.edits.length === 1)
const onlyNew = computed(() => story.allNew && !single.value)
const title = computed(() => {
  if (brief.value.column) {
    return columnTitle(brief.value.column)
  }
  return onlyNew.value ? t('shared.inia.workbook.digest.adds', { count: story.edits.length }, story.edits.length) : null
})

// The line under the name says so where a value took the place of a formula.
const editValueOf = (cell: StoryCell) => ({ ...valueOf(cell), ...(cell.formula?.replacedBy && { reason: null, stored: null }) })

const total = computed(() => story.listed + story.unlisted)
const known = computed(() => workbook.checked && workbook.passed)
const nothingMoved = computed(() => known.value && workbook.recalculated && total.value === 0 && story.kept.length === 0 && !story.allNew)
const moreStriking = computed(() => brief.value.striking.filter(cell => !brief.value.results.includes(cell)).length)

const moreEdits = computed(() => {
  const { moreEdits: count, moreReplaced: replaced } = brief.value
  if (count === 0) {
    return null
  }
  return replaced > 0 ? t('shared.inia.workbook.view.brief.moreReplaced', { count, replaced }) : t('shared.inia.workbook.view.brief.moreEdits', { count }, count)
})

const filled = computed(() => (known.value ? filledWith(story) : null))
const marksTyped = computed(() => filled.value === 'some')
const typedNote = computed(() => {
  const key = filled.value && { some: 'typedSome', typed: 'typedAll', formulas: 'typedNone' }[filled.value]
  return key ? t(`shared.inia.workbook.view.brief.${key}`) : null
})

const more = computed(() => {
  if (story.unlisted > 0) {
    return t('shared.inia.workbook.view.brief.seeMoreResults', { count: countText(total.value) })
  }
  if (total.value > brief.value.results.length) {
    return t('shared.inia.workbook.view.brief.seeAllResults', { count: countText(total.value) }, total.value)
  }
  return brief.value.moreEdits > 0 ? t('shared.inia.workbook.view.brief.seeAllEdits', { count: story.edits.length }) : t('shared.inia.workbook.view.brief.seeDetails')
})
</script>

<template>
  <div class="brief" data-testid="workbook-brief">
    <section :aria-labelledby="`${headingId}-edits`">
      <h3 :id="`${headingId}-edits`" class="brief__title" :class="{ 'sr-only': !title }" data-testid="workbook-brief-title">{{ title ?? t('shared.inia.workbook.view.brief.edits') }}</h3>
      <p v-if="story.edits.length === 0" class="brief__note" data-testid="workbook-edits-none">{{ t('shared.inia.workbook.digest.none') }}</p>
      <WorkbookNewColumn v-if="brief.column" :column="brief.column" :marks-typed="marksTyped" />
      <ul v-else class="brief__lines" :class="{ 'brief__lines--single': single }">
        <li v-for="(cell, index) in brief.edits" :key="cell.cell" class="brief__line" data-testid="workbook-brief-edit">
          <span class="brief__name" dir="auto">{{ editNames[index] }}<span v-if="cell.formula?.replacedBy" class="brief__caution" data-testid="workbook-brief-replaced">{{ t(`shared.inia.workbook.formula.replaced.${cell.formula.replacedBy}`) }}</span></span>
          <span class="brief__value">
            <ValueChange v-bind="editValueOf(cell)" :only-new="onlyNew" />
            <span v-if="marksTyped && onlyNew && cell.written === 'typed'" class="brief__mark"><span aria-hidden="true">*</span><span class="sr-only">{{ t('shared.inia.workbook.view.brief.typed') }}</span></span>
          </span>
        </li>
      </ul>
      <p v-if="moreEdits" class="brief__note" data-testid="workbook-brief-more-edits">{{ moreEdits }}</p>
      <p v-if="typedNote" class="brief__note" data-testid="workbook-brief-typed"><span v-if="marksTyped" aria-hidden="true">* </span>{{ typedNote }}</p>
    </section>

    <section v-if="brief.results.length || story.kept.length" :aria-labelledby="`${headingId}-results`">
      <h3 :id="`${headingId}-results`" class="brief__label" data-testid="workbook-brief-label">{{ t(`shared.inia.workbook.view.brief.${known && !workbook.recalculated ? 'resultsStored' : 'results'}`) }}</h3>
      <ul v-if="brief.results.length" class="brief__lines">
        <li v-for="(cell, index) in brief.results" :key="cell.cell" class="brief__line" data-testid="workbook-brief-result">
          <span class="brief__name" dir="auto">{{ resultNames[index] }}</span>
          <span class="brief__value"><ValueChange v-bind="valueOf(cell)" /></span>
        </li>
      </ul>
      <p v-if="moreStriking" class="brief__note" data-testid="workbook-brief-more-striking">{{ t('shared.inia.workbook.view.brief.moreStriking', { count: moreStriking }, moreStriking) }}</p>
      <p v-if="story.kept.length" class="brief__note" data-testid="workbook-brief-kept">{{ t('shared.inia.workbook.view.brief.kept', { count: story.kept.length }, story.kept.length) }}</p>
    </section>
    <p v-else-if="nothingMoved" class="brief__note" data-testid="workbook-brief-none">{{ t('shared.inia.workbook.view.brief.none') }}</p>

    <button type="button" class="brief__more focus-ring" data-testid="workbook-see-detail" @click="emit('detail', $event.currentTarget)">
      {{ more }}
      <ChevronRight class="brief__chevron" aria-hidden="true" />
    </button>
  </div>
</template>

<style scoped>
.brief {
  display: grid;
  gap: 20px;
  min-width: 0;
}

.brief > section {
  display: grid;
  gap: 8px;
  min-width: 0;
}

.brief__title,
.brief__label,
.brief__note {
  margin: 0;
}

.brief__title {
  font-size: 16px;
  font-weight: 700;
}

.brief__label,
.brief__note {
  color: var(--text-secondary);
  font-size: 13px;
  font-weight: 400;
}

.brief__lines {
  display: grid;
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.brief__line {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  justify-content: space-between;
  gap: 2px 20px;
  min-width: 0;
  font-size: 15px;
}

.brief__lines--single .brief__line {
  font-size: 18px;
}

.brief__name {
  display: grid;
  min-width: 0;
  overflow-wrap: anywhere;
}

.brief__lines--single .brief__name {
  font-weight: 600;
}

.brief__caution {
  color: var(--accent-warning);
  font-size: 13px;
  font-weight: 500;
}

.brief__value {
  max-width: 100%;
  margin-inline-start: auto;
  text-align: end;
}

.brief__more {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  justify-self: start;
  border-radius: var(--radius-small);
  color: var(--accent-info);
  font-size: 14px;
  font-weight: 600;
}

.brief__more:hover {
  text-decoration: underline;
  text-underline-offset: 3px;
}

.brief__chevron {
  width: 15px;
  height: 15px;
}

.brief__chevron:dir(rtl) {
  transform: scaleX(-1);
}
</style>
