import { describe, expect, it } from 'vitest'
import type { ReportProposalItem, ReportProposalSet, ReportTurn } from '@/api/reportConversation/schema'
import { openChangesInReportOrder, paragraphChangesOf, proposalSetsOf } from './proposalSets'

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

  it('marks a set incomplete when a message that fed it stopped before it finished', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')]), 'stoppedAtCap')])

    expect(entries.get('set-1')!.incomplete).toBe(true)
    expect(paragraphChangesOf(entries.values(), () => null).size).toBe(0)
  })

  it('says Inia is still working on a set while its own message still runs', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')]), 'running')])

    expect(entries.get('set-1')!.working).toBe(true)
  })

  it('says Inia is still working on a set while a later message runs', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')])), turn('t2', null, 'running')])

    expect(entries.get('set-1')!.working).toBe(true)
  })

  it('never marks a paragraph whose text moved since the proposal, even while the set still reads open', () => {
    const entries = proposalSetsOf([turn('t1', set('set-1', 'open', [item('p1')]))])

    const changes = paragraphChangesOf(entries.values(), () => '<p>edited by hand</p>')

    expect(changes.get('p1')!.state).toBe('stale')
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
