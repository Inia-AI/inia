import { describe, expect, it } from 'vitest'
import { collapseRepeats } from './collapseRepeats'

const same = (first: string, next: string) => first === next

describe('collapseRepeats', () => {
  it('folds adjacent repeats into the first, with its position and count', () => {
    expect(collapseRepeats(['a', 'a', 'a', 'b'], same)).toEqual([
      { item: 'a', index: 0, repeat: 3 },
      { item: 'b', index: 3, repeat: 1 },
    ])
  })

  it('keeps a repeat after a different item as its own entry', () => {
    expect(collapseRepeats(['a', 'b', 'a'], same).map(entry => entry.repeat)).toEqual([1, 1, 1])
  })

  it('compares each item with the first of its run', () => {
    const near = (first: number, next: number) => Math.abs(first - next) <= 1
    expect(collapseRepeats([1, 2, 3], near)).toEqual([
      { item: 1, index: 0, repeat: 2 },
      { item: 3, index: 2, repeat: 1 },
    ])
  })

  it('survives an empty list', () => {
    expect(collapseRepeats([], same)).toEqual([])
  })
})
