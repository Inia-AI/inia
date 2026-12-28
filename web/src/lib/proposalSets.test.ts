import { describe, expect, it } from 'vitest'
import type { ReportProposalItem, ReportProposalSet, ReportTurn } from '@/api/reportConversation/schema'
import { draftOf, openChangesInReportOrder, paragraphChangesOf, paragraphsTouchedSince, proposalSetsOf, proposedTexts, unreadParagraphsOf } from './proposalSets'

const item = (paragraphId: string): ReportProposalItem => ({
  id: `item-${paragraphId}`,
  kind: 'paragraph',
  paragraphId,
  oldText: `<p>${paragraphId} before</p>`,
  newText: `<p>${paragraphId} after</p>`,
  explanation: 'Clearer.',
  sources: [],
})

const set = (id: string, state: ReportProposalSet['state'], items: ReportProposalItem[]): ReportProposalSet => ({ id, state, version: 'v1', summary: '', items })

const turn = (id: string, proposalSet: ReportProposalSet | null, status: ReportTurn['status'] = 'completed'): ReportTurn => ({
  id,
  number: 1,
  message: 'Change it.',
  status,
  citations: [],
  steps: [],
  proposalSet,
  createdAt: '2026-12-09T10:00:00Z',
})

describe('proposal sets of a conversation', () => {
  it('takes the request from the first turn of a set and puts its card on the last, which a message joined', () => {
    const joined = set('set-1', 'open', [item('p1'), item('p2')])
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')])), turn('t2', null), turn('t3', joined)])

    expect(entries.get('set-1')).toEqual({
      set: joined,
      request: { turnId: 't1', message: 'Change it.', place: null },
      cardTurnId: 't3',
      incomplete: false,
      working: false,
    })
  })

  it('marks a set incomplete as the platform says, not because a message that fed it stopped', () => {
    const entries = proposalSetsOf([
      turn('t1', { ...set('set-1', 'open', [item('p1')]), incomplete: true }),
      turn('t2', set('set-2', 'open', [item('p2')]), 'stoppedAtCap'),
    ])

    expect(entries.get('set-1')!.incomplete).toBe(true)
    expect(entries.get('set-2')!.incomplete).toBe(false)
    expect([...paragraphChangesOf(entries.values(), () => null).keys()]).toEqual(['p2'])
  })

  it('takes the newest open set as the draft, and none when every set is decided', () => {
    const entries = proposalSetsOf([
      turn('t1', set('set-1', 'open', [item('p1')])),
      turn('t2', set('set-2', 'discarded', [item('p2')])),
      turn('t3', set('set-3', 'open', [item('p3')])),
    ])

    expect(draftOf(entries)!.set.id).toBe('set-3')
    expect(draftOf(proposalSetsOf([turn('t1', set('set-1', 'accepted', [item('p1')]))]))).toBeNull()
  })

  it('says Inia is still working on a set while its own message still runs', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')]), 'running')])

    expect(entries.get('set-1')!.working).toBe(true)
  })

  it('says Inia is still working on a set while a later message runs', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')])), turn('t2', null, 'running')])

    expect(entries.get('set-1')!.working).toBe(true)
  })

  it('neither marks a paragraph whose text differs from an open proposal nor calls the proposal stale, since the platform still reads it open', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')]))])

    const changes = paragraphChangesOf(entries.values(), () => '<p>edited by hand</p>')

    expect(changes.has('p1')).toBe(false)
    expect(unreadParagraphsOf(entries.values(), () => '<p>edited by hand</p>')).toEqual([{ key: 'set-1:v1:p1', setId: 'set-1' }])
    expect(unreadParagraphsOf(entries.values(), () => '<p>p1 before</p>')).toEqual([])
  })

  it('marks open changes, and stale ones only where the paragraph moved', () => {
    const entries = proposalSetsOf([
      turn('t1', set('set-1', 'stale', [item('p1'), item('p2')])),
      turn('t2', set('set-2', 'open', [item('p3')])),
    ])
    const current: Record<string, string> = { p1: '<p>edited by hand</p>', p2: '<p>p2 before</p>' }

    const changes = paragraphChangesOf(entries.values(), id => current[id] ?? null)

    expect(changes.get('p1')!.state).toBe('stale')
    expect(changes.has('p2')).toBe(false)
    expect(changes.get('p3')!.state).toBe('open')
  })

  it('orders the open changes as the report does, across sections', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p3'), item('p1')]))])
    const sections = [
      { id: 's1', title: 'First', paragraphs: [{ id: 'p1' }, { id: 'p2' }] },
      { id: 's2', title: 'Second', paragraphs: [{ id: 'p3' }] },
    ]

    expect(openChangesInReportOrder(sections as never, paragraphChangesOf(entries.values(), () => null))).toEqual(['p1', 'p3'])
  })
})

describe('paragraphs an answer touched', () => {
  const entryOf = (items: ReportProposalItem[]) => proposalSetsOf([turn('t1', set('set-1', 'open', items))]).get('set-1')!

  it('names the paragraphs whose change the answer added or replaced, and no other', () => {
    const before = proposedTexts(entryOf([item('p1'), item('p2')]))
    const after = entryOf([item('p1'), { ...item('p2'), newText: '<p>p2 again</p>' }, item('p3')])

    expect([...paragraphsTouchedSince(before, after)]).toEqual(['p2', 'p3'])
  })

  it('names nothing when the draft did not change, or there is no draft', () => {
    const entry = entryOf([item('p1')])

    expect(paragraphsTouchedSince(proposedTexts(entry), entry).size).toBe(0)
    expect(paragraphsTouchedSince(proposedTexts(entry), null).size).toBe(0)
  })
})
