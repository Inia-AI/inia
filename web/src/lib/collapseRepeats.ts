export type CollapsedRepeat<T> = {
  item: T
  index: number
  repeat: number
}

/**
 * Folds each run of adjacent items that say the same thing into its first
 * item, which then carries how many times it happened and where it stood in
 * the input. Only adjacent items fold: a repeat after different work stays
 * its own entry.
 */
export const collapseRepeats = <T>(
  items: readonly T[],
  same: (first: T, next: T) => boolean,
): CollapsedRepeat<T>[] => {
  const collapsed: CollapsedRepeat<T>[] = []
  for (const [index, item] of items.entries()) {
    const previous = collapsed[collapsed.length - 1]
    if (previous !== undefined && same(previous.item, item)) {
      previous.repeat += 1
      continue
    }
    collapsed.push({ item, index, repeat: 1 })
  }
  return collapsed
}
