<script lang="ts">
 import {Copy,FolderOpen} from '@lucide/svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {id}:{id:string}=$props()
 let status=$state('')
 async function act(method:string){
   const copy=method==='shell.copyPath'
   try{status=await call<boolean>(method,{id})?(copy?'Copied':'Done'):'Skipped'}
   catch{status=copy?'Copy failed':'Skipped'}
 }
</script>
<div class="quick">
 <button class="icon-btn" title={t('Copy path')} aria-label={t('Copy path')} onclick={()=>act('shell.copyPath')}><Copy/></button>
 <button class="icon-btn" title={t('Show in Explorer')} aria-label={t('Show in Explorer')} onclick={()=>act('shell.openApprovedLocation')}><FolderOpen/></button>
 {#if status}<span role="status">{t(status)}</span>{/if}
</div>
<style>
 .quick{display:inline-flex;align-items:center;gap:4px;flex:none}
 .icon-btn{display:inline-flex;align-items:center;justify-content:center;width:30px;height:30px;padding:6px;border:0;border-radius:8px;background:transparent;color:var(--muted)}
 .icon-btn:hover:not(:disabled){background:var(--hover);color:var(--ink)}
 .icon-btn :global(svg){width:15px;height:15px}
 span{font-size:12px;color:var(--mint);white-space:nowrap}
</style>
