<template>
    <v-footer app class="app-footer" color="transparent" :height="48">
        <v-container class="footer-content text-center" fluid max-width="1440">
            <small>{{ config.app.name }}</small>
        </v-container>
    </v-footer>
</template>


<script setup>
import { config } from '@/config.js'
</script>
