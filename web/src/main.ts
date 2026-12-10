import './assets/main.css'

import { createApp } from 'vue'
import { createPinia } from 'pinia'
import { VueQueryPlugin } from '@tanstack/vue-query'
import { queryClient } from '@/plugins/queryClient'

import registerPlugins from './register'
import { registerModules } from './modules'
import { i18n, router } from './plugins'

import App from './App.vue'
import { isOidcPopupCallback } from '@/lib/oidcPopup'
import { reloadOnStaleChunk } from '@/lib/staleChunkReload'
import { measurePage, startGoogleAnalyticsIfAccepted } from '@/lib/analytics/googleAnalytics'
import { analyticsPage, isNewPage } from '@/lib/analytics/page'

reloadOnStaleChunk()

if (isOidcPopupCallback()) {
  window.name = ''
  import('@/lib/oidc')
    .then(({ completeOidcPopupCallback }) => completeOidcPopupCallback())
    .catch(() => window.close())
} else {
  const app = createApp(App)

  registerModules(router)
  router.afterEach((to, from) => {
    if (isNewPage(to, from)) {
      measurePage(analyticsPage(to, key => i18n.global.t(key)))
    }
  })
  app.use(createPinia())
  app.use(router)
  app.use(i18n)
  app.use(VueQueryPlugin, { queryClient })

  registerPlugins(app)

  app.mount('#app')
  void router.isReady().then(startGoogleAnalyticsIfAccepted)
}
