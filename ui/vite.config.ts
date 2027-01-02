import {defineConfig} from 'vite'
import {svelte} from '@sveltejs/vite-plugin-svelte'
const moduleSizes={
 name:'report-desktop-modules',
 generateBundle(_:unknown,bundle:Record<string,{type:string,modules?:Record<string,{renderedLength:number}>}>){
  if((globalThis as {process?:{env:Record<string,string>}}).process?.env.CLEANUP_BUNDLE_REPORT!=='1')return
  const main=bundle['main.js']
  if(main?.type!=='chunk')return
  console.log(Object.entries(main.modules??{}).sort((a,b)=>b[1].renderedLength-a[1].renderedLength).slice(0,14)
    .map(([id,m])=>m.renderedLength+' '+id.split('/').slice(-2).join('/')).join('\n'))
 }
}
export default defineConfig({plugins:[svelte(),moduleSizes],build:{chunkSizeWarningLimit:580,modulePreload:false,outDir:'bundle',emptyOutDir:false,rolldownOptions:{output:{entryFileNames:'main.js',assetFileNames:'[name][extname]'}}}})

