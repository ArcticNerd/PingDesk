import { defineConfig } from 'vite'

export default defineConfig({
  publicDir: false,
  server: { host: '127.0.0.1', cors: false },
  build: {
    assetsInlineLimit: () => true,
    cssCodeSplit: false,
    modulePreload: false,
    license: { fileName: 'licenses.json' },
    rolldownOptions: {
      output: { codeSplitting: false },
      onLog(level, log, handler) {
        // Every component runs on the client. There is no server component boundary.
        if (log.code === 'MODULE_LEVEL_DIRECTIVE' && log.message.includes('"use client"')) return
        handler(level, log)
      }
    }
  }
})
