import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { ref } from 'vue'
import type { ReportParagraphVersion } from '@/api/workflowReports/schema'

const { history } = vi.hoisted(() => ({
  history: {
    versions: [] as ReportParagraphVersion[],
    restore: vi.fn(),
  },
}))

vi.mock('vue-i18n', () => ({
  useI18n: () => ({ t: (key: string, params?: Record<string, unknown>) => (params ? `${key}:${JSON.stringify(params)}` : key) }),
}))

vi.mock('@/api', () => ({
  default: {
    WorkflowReports: {
      useGetParagraphVersions: () => ({ data: ref(history.versions), isLoading: ref(false), isError: ref(false) }),
      useRestoreParagraphVersion: () => ({ mutateAsync: history.restore, isPending: ref(false) }),
    },
  },
}))

vi.mock('@/components/ui/dialog', async () => {
  const { defineComponent } = await import('vue')
  const passthrough = (name: string) => defineComponent({ name, template: '<div><slot /></div>' })
  return {
    Dialog: defineComponent({ name: 'DialogStub', props: ['open'], template: '<div v-if="open"><slot /></div>' }),
    DialogContent: defineComponent({
      name: 'DialogContentStub',
      emits: ['closeAutoFocus', 'openAutoFocus'],
      template: '<div><slot /><button type="button" data-testid="close" @click="$emit(\'closeAutoFocus\', { preventDefault: () => {} })">Close</button></div>',
    }),
    DialogDescription: defineComponent({ name: 'DialogDescription', template: '<p><slot /></p>' }),
    DialogHeader: passthrough('DialogHeader'),
    DialogTitle: defineComponent({ name: 'DialogTitle', template: '<h2><slot /></h2>' }),
  }
})

import ParagraphHistoryDialog from './ParagraphHistoryDialog.vue'

const version = (number: number, overrides: Partial<ReportParagraphVersion> = {}): ReportParagraphVersion => ({
  number,
  kind: 'hand',
  by: 'Ada Lovelace',
  at: '2026-12-10T10:00:00Z',
  content: `Net capital was ${number}m.`,
  request: null,
  restoredVersion: null,
  current: false,
  ...overrides,
})

let wrapper: VueWrapper | undefined

const mountDialog = async () => {
  wrapper = mount(ParagraphHistoryDialog, {
    props: { open: true, executionId: 'exec-1', paragraphId: 'p1', place: 'Capital Adequacy · Net capital', baseSha256: 'base-1' },
    attachTo: document.body,
  })
  await flushPromises()
  return wrapper
}

describe('ParagraphHistoryDialog', () => {
  beforeEach(() => {
    history.restore.mockReset().mockResolvedValue(undefined)
    history.versions = [
      version(3, { kind: 'accept', request: 'Use the audited figure.', current: true }),
      version(2),
      version(1, { kind: 'original', by: null }),
    ]
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = undefined
  })

  it('is titled for its paragraph and lists versions newest first, Current on the newest and Restore on the rest', async () => {
    const dialog = await mountDialog()

    expect(dialog.get('h2').text()).toBe('shared.components.paragraphHistory.title:{"place":"Capital Adequacy · Net capital"}')
    expect(dialog.get('[data-testid="paragraph-history-description"]').text()).toBe('shared.components.paragraphHistory.description')
    const rows = dialog.findAll('li')
    expect(rows.map(row => row.attributes('data-testid'))).toEqual(['paragraph-version-3', 'paragraph-version-2', 'paragraph-version-1'])
    expect(rows[0]!.find('[data-testid="paragraph-version-current"]').exists()).toBe(true)
    expect(rows[0]!.find('button').exists()).toBe(false)
    expect(rows[0]!.get('h3').text()).toContain('Use the audited figure.')
    expect(rows[0]!.get('.paragraph-history__text').html()).toContain('<del')
    expect(dialog.find('[data-testid="paragraph-version-restore-2"]').exists()).toBe(true)
    expect(dialog.find('[data-testid="paragraph-version-restore-1"]').exists()).toBe(true)
  })

  it('asks before it restores, opening on Cancel, and Cancel calls nothing', async () => {
    const dialog = await mountDialog()

    const restore = dialog.get('[data-testid="paragraph-version-restore-1"]')
    expect(restore.attributes('aria-label')).toBe('shared.components.paragraphHistory.restoreFor:{"number":1}')
    await restore.trigger('click')
    await flushPromises()

    expect(restore.attributes('aria-expanded')).toBe('true')
    expect(document.activeElement).toBe(dialog.get('[data-testid="paragraph-version-cancel"]').element)
    await dialog.get('[data-testid="paragraph-version-cancel"]').trigger('click')
    await flushPromises()

    expect(dialog.find('[data-testid="paragraph-version-confirm"]').exists()).toBe(false)
    expect(document.activeElement).toBe(restore.element)
    expect(history.restore).not.toHaveBeenCalled()
  })

  it('restores the version with the base the analyst saw and announces it', async () => {
    const dialog = await mountDialog()

    await dialog.get('[data-testid="paragraph-version-restore-1"]').trigger('click')
    await dialog.get('[data-testid="paragraph-version-confirm-restore"]').trigger('click')
    await flushPromises()

    expect(history.restore).toHaveBeenCalledWith({ id: 'exec-1', paragraphId: 'p1', number: 1, baseSha256: 'base-1' })
    expect(dialog.get('[role="status"]').text()).toBe('shared.components.paragraphHistory.restored:{"number":1}')
    expect(document.activeElement).toBe(dialog.get('[data-version-heading]').element)
  })

  it('shows the refusal when a restore fails and keeps the question open', async () => {
    history.restore.mockRejectedValue({ response: { data: { detail: 'This paragraph changed after you opened its history, so nothing was restored.' } } })
    const dialog = await mountDialog()

    await dialog.get('[data-testid="paragraph-version-restore-2"]').trigger('click')
    await dialog.get('[data-testid="paragraph-version-confirm-restore"]').trigger('click')
    await flushPromises()

    expect(dialog.get('[role="alert"]').text()).not.toBe('')
    expect(dialog.find('[data-testid="paragraph-version-confirm"]').exists()).toBe(true)
  })

  it('tells its opener when it closes, so focus returns to History', async () => {
    const dialog = await mountDialog()

    await dialog.get('[data-testid="close"]').trigger('click')

    expect(dialog.emitted('closed')).toHaveLength(1)
  })

  it('shows the sentence a restore keeps under its version, and none under the others', async () => {
    const notice = 'Liquidity · Funding still states $415m, which this restore replaced: check it, and edit it by hand if it should change too.'
    history.versions = [version(3, { kind: 'restore', restoredVersion: 1, figureNotice: notice, current: true }), version(2), version(1, { kind: 'original', by: null })]
    const dialog = await mountDialog()

    const notices = dialog.findAll('[data-testid="paragraph-version-figure-notice"]')
    expect(notices.map(found => found.text())).toEqual([notice])
    expect(dialog.get('[data-testid="paragraph-version-3"]').find('[data-testid="paragraph-version-figure-notice"]').exists()).toBe(true)
  })
})
