// vue
import { createApp } from 'vue'

// plugins
import { registerPlugins } from '@/plugins'

// app
import App from './App.vue'

// styles
import 'unfonts.css'
import './styles/style.css'

// main
const app = createApp(App)
registerPlugins(app)
app.mount('#app')
