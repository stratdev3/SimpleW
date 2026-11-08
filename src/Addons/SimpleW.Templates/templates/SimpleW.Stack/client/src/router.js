import { createRouter, createWebHistory } from 'vue-router'

const router = createRouter({
    history: createWebHistory(import.meta.env.BASE_URL),
    routes: [
        {
            path: '/',
            alias: [ '/home', '/home/index' ],
            component: () => import('@/layouts/Default.vue'),
            children: [
                { path: '', name: 'home-index', component: () => import('@/pages/index.vue') },
            ],
        },
        {
            path: '/:pathMatch(.*)*',
            component: () => import('@/layouts/404.vue'),
        },
    ],
});

export default router;
