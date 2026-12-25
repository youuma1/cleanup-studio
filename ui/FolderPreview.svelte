<script lang="ts">
 import {onMount} from 'svelte'
 import {Download,FolderOpen,Image} from '@lucide/svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {size,busy,choose}:{size:(n:number)=>string,busy:string,choose:(key:string)=>void}=$props()
 type Stats={files:number,folders:number,bytes:number,partial:boolean}
 let preview=$state<Record<string,Stats|null>>()
 const roots=$derived([{id:'downloads',name:t('Downloads'),icon:Download},{id:'documents',name:t('Documents'),icon:FolderOpen},{id:'pictures',name:t('Pictures'),icon:Image}])
 onMount(()=>{void call<Record<string,Stats|null>>('folders.preview').then(data=>preview=data).catch(()=>preview={})})
</script>
<p>{t('Top level only')}</p>
<div class="folders">
 {#each roots as root}
  {const row=$derived(preview?.[root.id])}
  <button class={{ skeleton: !preview }} disabled={!!busy} onclick={()=>choose(root.id)}>
   <strong><root.icon/>{root.name}</strong>
   {#if row}
    <b>{row.partial?'≥ ':''}{size(row.bytes)}</b>
    <small>{t('Files')} · {row.files.toLocaleString(document.documentElement.lang)}　{t('Folders')} · {row.folders}</small>
   {:else if preview}<small>{t('Unavailable')}</small>{/if}
  </button>
 {/each}
</div>
<style>
 .folders{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:12px}
 .folders button{align-items:flex-start;flex-direction:column;background:var(--panel);border:1px solid var(--hairline);box-shadow:var(--shadow);border-radius:16px;padding:18px;text-align:left}
 .folders button:hover:not(:disabled){background:var(--hover)}
 strong{font-size:15px;color:var(--ink)}b{font-size:21px;color:var(--mint)}small{margin:0;font-size:12px}
</style>
