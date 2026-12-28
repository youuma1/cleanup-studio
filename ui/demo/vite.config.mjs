import {defineConfig} from 'vite'
import {catalog} from '../../locales/catalog.mjs'
import {svelte} from '@sveltejs/vite-plugin-svelte'
import {fileURLToPath} from 'node:url'
import {createHash} from 'node:crypto'

const local = name => fileURLToPath(new URL(name, import.meta.url))

// Emit one offline document. Hash the exact script after minification.
export default defineConfig({
 root: local('.'),
 define: {__DEMO_CATALOG__: JSON.stringify(catalog())},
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
       '<title>Cleanup Studio — Windows Disk &amp; AI Model Analyzer (v2.0.0) · Interactive Browser Demo</title>'+
       '<meta name="description" content="Interactive browser demo of Cleanup Studio v2.0.0 — Windows Disk &amp; AI Model Analyzer for Windows 10/11 (.NET 10, Svelte 5, WebView2). Portable, no admin, MIT, zero telemetry.">'+
       '<link rel="canonical" href="https://youuma1.github.io/cleanup-studio/demo/">'+
       '<meta property="og:type" content="website">'+
       '<meta property="og:url" content="https://youuma1.github.io/cleanup-studio/demo/">'+
       '<meta property="og:title" content="Cleanup Studio v2.0.0 — Windows Disk &amp; AI Model Analyzer · Demo">'+
       '<meta property="og:description" content="Try Cleanup Studio v2.0.0 (Disk X-Ray, AI Radar 3.1, Tweaks 2.0, Developer Storage Inspector 2.0) with synthetic data in your browser.">'+
       '<meta property="og:image" content="https://youuma1.github.io/cleanup-studio/assets/social-preview.png">'+
       '<meta name="twitter:card" content="summary_large_image">'+
       '<meta name="twitter:image" content="https://youuma1.github.io/cleanup-studio/assets/social-preview.png">'+
       '<link rel="icon" type="image/svg+xml" href="data:image/svg+xml,%3Csvg xmlns=\'http://www.w3.org/2000/svg\' viewBox=\'0 0 30 32\'%3E%3Cpath d=\'M2 9 15 2 28 9 15 16Z M2 16 15 23 28 16 M2 23 15 30 28 23\' fill=\'none\' stroke=\'%2363e1c4\' stroke-width=\'2.8\' stroke-linecap=\'round\' stroke-linejoin=\'round\'/%3E%3C/svg%3E">'+
       '<style>'+css.source+'</style><body><aside id="demo" aria-label="Browser demo"><button id="menu" aria-label="Demo menu">☰</button><span>Demo · sample data</span>'+
       '<button id="system">System</button><button id="share-example">Share</button><a href="https://youuma1.github.io/cleanup-studio/#download">Get for Windows</a><output hidden></output></aside><main></main>'+
       '<dialog id="share-demo" aria-labelledby="share-demo-title"><h2 id="share-demo-title">Share the demo</h2>'+
       '<input id="demo-link" class="field" aria-label="Public demo link" readonly>'+
       '<p id="demo-link-status" role="status"></p><button id="copy-demo-link" type="button">Copy link</button>'+
       '<form method="dialog"><button>Close</button></form></dialog>'+
       '<script type="module">'+code+'</script></body></html>'
     delete bundle['demo.js']
     delete bundle['demo.css']
     this.emitFile({type:'asset',fileName:'index.html',source:html})
   }
 }],
 build: {outDir: local('../../docs/demo'),emptyOutDir:false,modulePreload:false,
   rolldownOptions:{input:local('entry.ts'),output:{entryFileNames:'demo.js',assetFileNames:'demo[extname]'}}}
})
