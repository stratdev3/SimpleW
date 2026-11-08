// router
import router from '@/router.js'

// plugins
import vuetify from './vuetify'

export function registerPlugins(app) {
    app.use(vuetify);
    app.use(router);
}
