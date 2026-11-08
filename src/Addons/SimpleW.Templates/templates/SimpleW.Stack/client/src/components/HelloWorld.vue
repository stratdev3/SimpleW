<template>
    <v-container class="page-helloworld fill-height d-flex flex-column" max-width="1440">

        <div v-if="loading" role="status">Loading...</div>
        <div v-else-if="error" role="alert">{{ error }}</div>
        <div v-else class="text-display-medium font-weight-bold">{{ message }}</div>
        <div class="text-body-medium font-weight-light mb-n1">Welcome</div>

        <div class="counter-group mt-6 w-100 d-flex align-start" role="group" aria-label="Counter">
            <v-text-field
                class="counter-input"
                :model-value="counter"
                label="Counter"
                readonly
                variant="outlined"
                hide-details="auto"
                :loading="counterLoading"
                :error-messages="counterError"
            />
            <v-btn
                class="rounded-s-0 flex-shrink-0"
                color="primary"
                height="56"
                variant="flat"
                :loading="counterLoading"
                :disabled="counterLoading"
                @click="refreshCounter"
            >
                Refresh
            </v-btn>
        </div>

    </v-container>
</template>

<script setup>
import { onMounted, ref } from 'vue'
import { config } from '@/config.js'

defineOptions({ name: 'HelloWorld' })

const message = ref('')
const loading = ref(true)
const error = ref('')
const counter = ref(null)
const counterLoading = ref(false)
const counterError = ref('')

onMounted(async () => {
    try {
        const response = await fetch(`${config.api}/test/helloworld`)

        if (!response.ok) {
            throw new Error(`HTTP ${response.status}`)
        }

        const data = await response.json()
        message.value = data.message
    } catch {
        error.value = 'Unable to load the welcome message.'
    } finally {
        loading.value = false
    }
})

async function refreshCounter() {
    if (counterLoading.value) return

    counterLoading.value = true
    counterError.value = ''

    try {
        const response = await fetch(`${config.api}/test/counter`, { cache: 'no-store' })

        if (!response.ok) {
            throw new Error(`HTTP ${response.status}`)
        }

        const data = await response.json()
        counter.value = data.counter
    } catch {
        counterError.value = 'Unable to load the counter.'
    } finally {
        counterLoading.value = false
    }
}

onMounted(refreshCounter)
</script>

<style scoped>
.counter-group {
    max-width: 400px;
}

.counter-input {
    flex: 1;
    min-width: 0;
}

.counter-input :deep(.v-field) {
    border-start-end-radius: 0;
    border-end-end-radius: 0;
}
</style>
