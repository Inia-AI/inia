<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useWorkbookWords } from '@/composables/useWorkbookWords'
import type { NewColumn } from '@/lib/workbookStory'

const { column, marksTyped = false } = defineProps<{
  column: NewColumn
  /** Some of the cells hold formulas, so a typed-in one carries a mark. */
  marksTyped?: boolean
}>()

const { t } = useI18n()
const { nameOfColumn } = useWorkbookWords()
</script>

<template>
  <div v-if="column.rows.length" class="new-column focus-ring" role="region" tabindex="0" :aria-label="t('shared.inia.workbook.view.brief.tableLabel', { sheet: column.sheet })" data-testid="workbook-new-column">
    <table class="new-column__table">
      <thead>
        <tr>
          <th scope="col" class="new-column__row"><span class="sr-only">{{ t('shared.inia.workbook.view.brief.row') }}</span></th>
          <th v-for="(before, index) in column.before" :key="before.column" scope="col" :class="{ 'new-column__earlier': index < column.before.length - 1 }"><bdi>{{ nameOfColumn(before) }}</bdi></th>
          <th scope="col" class="new-column__new"><bdi>{{ nameOfColumn(column) }}</bdi></th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="{ cell, before } in column.rows" :key="cell.cell" data-testid="workbook-new-cell">
          <th scope="row" class="new-column__row"><bdi>{{ cell.label ?? cell.address }}</bdi></th>
          <td v-for="(value, index) in before" :key="column.before[index]!.column" class="new-column__before" :class="{ 'new-column__earlier': index < before.length - 1 }"><bdi>{{ value }}</bdi></td>
          <td class="new-column__new new-column__value"><bdi>{{ cell.now }}</bdi><span v-if="marksTyped && cell.written === 'typed'" class="new-column__mark"><span aria-hidden="true">*</span><span class="sr-only"> {{ t('shared.inia.workbook.view.brief.typed') }}</span></span></td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.new-column {
  overflow-x: auto;
  border: 1px solid var(--stroke);
  border-radius: var(--radius-button);
}

.new-column__table {
  width: 100%;
  border-collapse: separate;
  border-spacing: 0;
  font-size: 14px;
  font-variant-numeric: tabular-nums;
  line-height: 1.35;
}

.new-column__table th,
.new-column__table td {
  padding: 7px 12px;
  text-align: end;
  vertical-align: top;
  white-space: nowrap;
}

.new-column__table thead th {
  background: var(--bg-0);
  color: var(--text-secondary);
  font-size: 12.5px;
  font-weight: 600;
}

.new-column__table tbody th,
.new-column__table tbody td {
  border-top: 1px solid var(--stroke);
}

.new-column__table .new-column__row {
  position: sticky;
  inset-inline-start: 0;
  min-width: 14ch;
  max-width: 26ch;
  text-align: start;
  white-space: normal;
}

.new-column__table tbody .new-column__row {
  background: var(--bg-1);
  color: var(--text-primary);
  font-weight: 500;
}

.new-column__before {
  color: var(--text-secondary);
}

.new-column__table .new-column__new {
  background: var(--accent-info-light);
  color: var(--text-primary);
}

.new-column__value {
  font-weight: 700;
}

.new-column__mark {
  position: absolute;
}

/* On a phone the new column stays in view beside the one it follows. */
@media (max-width: 640px) {
  .new-column__earlier {
    display: none;
  }

  .new-column__table th,
  .new-column__table td {
    padding-inline: 8px;
  }

  .new-column__table .new-column__row {
    min-width: 11ch;
  }

  .new-column__table .new-column__new {
    white-space: normal;
  }
}
</style>
