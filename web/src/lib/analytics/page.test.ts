import { describe, expect, it } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { analyticsPage } from './page'

const router = createRouter({
  history: createMemoryHistory(),
  routes: [
    { path: '/', component: { template: '<div/>' }, meta: { title: 'page.home.title' } },
    { path: '/reset-password', component: { template: '<div/>' }, meta: { title: 'page.resetPassword.title' } },
    { path: '/workflow-reports/:id/:action', component: { template: '<div/>' }, meta: { title: 'page.report.title' } },
    { path: '/untitled', component: { template: '<div/>' } },
  ],
})
const titles: Record<string, string> = { 'page.home.title': 'Dashboard', 'page.resetPassword.title': 'Set a new password', 'page.report.title': 'Report' }
const translate = (key: string) => titles[key]

describe('analyticsPage', () => {
  it('names a page by its route pattern and title, never by the address\'s ids, query or the item it shows', async () => {
    const report = router.resolve('/workflow-reports/b2c94622/edit?tab=sources')
    const reset = router.resolve('/reset-password?email=ana%40example.com&token=secret')

    expect(analyticsPage(report, translate)).toEqual({ location: `${window.location.origin}/workflow-reports/:id/:action`, title: 'Report · Inia AI' })
    expect(analyticsPage(reset, translate)).toEqual({ location: `${window.location.origin}/reset-password`, title: 'Set a new password · Inia AI' })
  })

  it('falls back to the app\'s name for a page with no title', () => {
    expect(analyticsPage(router.resolve('/untitled'), translate).title).toBe('Inia AI')
  })
})
