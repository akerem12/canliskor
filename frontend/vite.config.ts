import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// The dev server proxies API and hub calls to the backend, so the browser sees a single origin:
// no CORS setup, and the same relative URLs work when the backend serves the built app.
const backend = 'http://localhost:5272'

export default defineConfig({
  plugins: [react()],
  build: {
    rolldownOptions: {
      output: {
        // React changes far less often than the site does. In a file of its own it stays in the visitor's cache when
        // the site is updated.
        codeSplitting: { groups: [{ name: 'react', test: /[\\/]node_modules[\\/](react|react-dom|scheduler)[\\/]/ }] },
      },
    },
  },
  server: {
    proxy: {
      // The backend hears the name the browser used: it only takes changes from pages of its own address.
      '/api': { target: backend, changeOrigin: false },
      '/hubs': { target: backend, ws: true, changeOrigin: false },
    },
  },
})
