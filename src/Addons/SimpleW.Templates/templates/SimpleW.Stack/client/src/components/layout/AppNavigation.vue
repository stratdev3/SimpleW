<template>

    <!-- MAIN TOP NAV BAR -->
    <v-app-bar color="primary" scrollBehavior="elevate" height="48" class="app-navigation">

        <v-toolbar-title class="app-navigation-title me-4">
            <router-link class="app-navigation-brand" to="/">
                {{ appName }}
            </router-link>
        </v-toolbar-title>

        <v-toolbar-items class="app-navigation-main" role="navigation">
            <v-btn
                variant="text"
                class="app-navigation-button"
                icon="mdi-home"
                to="/"
            >
            </v-btn>
        </v-toolbar-items>

        <v-spacer />

    </v-app-bar>

</template>

<script setup>
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'

defineOptions({ name: 'AppNavigation' })

const props = defineProps({
    appName: { type: String, default: '' },
})

</script>

<style scoped>
.app-navigation-title {
    flex: 0 1 auto;
}
</style>
