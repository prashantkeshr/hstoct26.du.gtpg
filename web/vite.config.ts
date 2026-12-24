import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { copyFileSync } from 'node:fs'

// GitHub Pages serves 404.html for addresses like /auth, so make it a copy of the app
const appFallback = {
  name: 'spa-fallback',
  apply: 'build' as const,
  closeBundle: () => copyFileSync('dist/index.html', 'dist/404.html'),
}

export default defineConfig({
  plugins: [react(), appFallback],
  base: process.env.VITE_BASE_PATH ?? '/',
  build: {
    outDir: 'dist',
    sourcemap: false,
  },
  server: {
    proxy: {
      '/api': {
        target: 'http://127.0.0.1:8765',
        changeOrigin: true,
      },
      '/ws': {
        target: 'ws://127.0.0.1:8765',
        ws: true,
        changeOrigin: true,
      },
    },
  },
})
