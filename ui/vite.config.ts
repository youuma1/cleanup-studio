import {defineConfig} from 'vite'
import {svelte} from '@sveltejs/vite-plugin-svelte'
export default defineConfig({plugins:[svelte()],build:{modulePreload:false,outDir:'bundle',emptyOutDir:false,rolldownOptions:{output:{entryFileNames:'main.js',assetFileNames:'[name][extname]'}}}})

