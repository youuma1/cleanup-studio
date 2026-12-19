import {defineConfig} from 'vite'
import {svelte} from '@sveltejs/vite-plugin-svelte'
import {fileURLToPath} from 'node:url'
import {createHash} from 'node:crypto'

const local = name => fileURLToPath(new URL(name, import.meta.url))

// Emit one offline document. Hash the exact script after minification.
export default defineConfig({
 root: local('.'),
 base: './',
 resolve: {alias: [{find: /^\.\/rpc$/, replacement: local('rpc.ts')}]},
 plugins: [svelte(), {
   name: 'offline-demo',
   enforce: 'post',
   generateBundle(_, bundle) {
     const script = bundle['demo.js']
     const css = bundle['demo.css']
     if (!script?.code || !css?.source || Object.keys(bundle).length !== 2)
       this.error('Expected one script and one stylesheet')
     const code = script.code.replaceAll(/<\/script/gi,'<\\/script').replaceAll('\r\n','\n')
     const hash = createHash('sha256').update(code).digest('base64')
     const policy = "default-src 'none'; script-src 'sha256-"+hash+"'; style-src 'unsafe-inline'; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'"
     const html = '<!doctype html><html lang="en"><meta charset="utf-8">'+
       '<meta http-equiv="Content-Security-Policy" content="'+policy+'">'+
       '<meta name="viewport" content="width=device-width, initial-scale=1">'+
       '<title>Cleanup Studio — Windows Disk &amp; AI Model Analyzer · Interactive Browser Demo</title>'+
       '<meta name="description" content="Interactive browser demo of Cleanup Studio — Windows Disk &amp; AI Model Analyzer for Windows 10/11 (.NET 10, Svelte 5, WebView2). Portable, no admin, MIT, zero telemetry.">'+
       '<link rel="canonical" href="https://youuma1.github.io/cleanup-studio/demo/">'+
       '<meta property="og:title" content="Cleanup Studio — Windows Disk &amp; AI Model Analyzer · Demo">'+
       '<meta property="og:description" content="Try Cleanup Studio (Windows 10/11, .NET 10, Svelte 5, WebView2, portable, no admin, MIT, zero telemetry) with synthetic data in your browser.">'+
       '<link rel="icon" href="data:,">'+
       '<style>'+css.source+'</style><body><aside id="demo"><button id="menu" aria-label="Demo menu">☰</button>Interactive Browser Demo · Synthetic Data'+
       '<button id="system">System</button><output hidden></output></aside><main></main>'+
       '<script type="module">'+code+'</script></body></html>'
     delete bundle['demo.js']
     delete bundle['demo.css']
     this.emitFile({type:'asset',fileName:'index.html',source:html})
   }
 }],
 build: {outDir: local('../../docs/demo'),emptyOutDir:false,modulePreload:false,
   rolldownOptions:{input:local('entry.ts'),output:{entryFileNames:'demo.js',assetFileNames:'demo[extname]'}}}
})
