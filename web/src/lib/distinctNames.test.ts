import { describe, expect, it } from 'vitest'
import { distinctNames } from './distinctNames'

interface Upload {
  id: string
  name: string
  minute: string
  second: string
}

const upload = (id: string, name: string, minute: string, second = `${minute}:00`): Upload => ({ id, name, minute, second })

const describers = [
  (item: Upload) => item.name,
  (item: Upload) => `${item.name}, ${item.minute}`,
  (item: Upload) => `${item.name}, ${item.second}`,
]

describe('distinctNames', () => {
  it('keeps the plain name of an item whose name no other item shares', () => {
    const items = [upload('a', 'annual.pdf', '19:13'), upload('b', 'letter.pdf', '19:13')]

    expect(distinctNames(items, describers)).toEqual(['annual.pdf', 'letter.pdf'])
  })

  it('names items that share a name by the first description that tells them apart', () => {
    const items = [
      upload('a', 'fixture.pdf', '19:13', '19:13:05'),
      upload('b', 'fixture.pdf', '19:13', '19:13:41'),
      upload('c', 'fixture.pdf', '18:47'),
      upload('d', 'unique.pdf', '19:13'),
    ]

    const names = distinctNames(items, describers)

    expect(names).toEqual(['fixture.pdf, 19:13:05', 'fixture.pdf, 19:13:41', 'fixture.pdf, 18:47', 'unique.pdf'])
    expect(new Set(names).size).toBe(items.length)
  })

  it('falls back to the last description when nothing tells two items apart', () => {
    const items = [upload('a', 'fixture.pdf', '19:13'), upload('b', 'fixture.pdf', '19:13')]

    expect(distinctNames(items, describers)).toEqual(['fixture.pdf, 19:13:00', 'fixture.pdf, 19:13:00'])
  })
})
