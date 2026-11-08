<template>
    <v-app class="layout-default">

        <!-- NAV -->
        <AppNavigation :app-name="config.app.name" />

        <!-- CONTENT -->
        <v-main id="main-content" tabindex="-1">
            <v-container class="container-content" fluid max-width="1440">
                <!-- ROUTER SECONDARY COMPONENTS -->
                <router-view />
            </v-container>
        </v-main>

        <!-- FOOTER -->
        <AppFooter />

    </v-app>
</template>

<script setup>
import AppFooter from '@/components/layout/AppFooter.vue'
import AppNavigation from '@/components/layout/AppNavigation.vue'
import { config } from '@/config.js'
</script>

<style scoped>
#main-content {
    display: flex;
    flex-direction: column;
    min-width: 0;
    scroll-margin-top: 88px;
}
.container-content {
    flex: 1 0 auto;
    padding: clamp(16px, 3vw, 40px);
}
</style>
