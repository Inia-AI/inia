/**
 * Names each item by the first of the descriptions, tried in order, that no other item shares,
 * so a control repeated per row can be told apart from the same control on a row of the same name.
 * An item that every description leaves shared takes the last one. The names come in the items' order.
 */
export const distinctNames = <T>(items: readonly T[], describers: readonly ((item: T) => string)[]): string[] => {
  const levels = describers.map(describe => {
    const names = items.map(describe)
    const counts = new Map<string, number>()
    names.forEach(name => counts.set(name, (counts.get(name) ?? 0) + 1))
    return names.map(name => ({ name, unique: counts.get(name) === 1 }))
  })
  return items.map((_, index) => (levels.find(level => level[index]!.unique) ?? levels[levels.length - 1]!)[index]!.name)
}
