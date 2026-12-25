<script lang="ts">
 import {onMount} from 'svelte'
 import {History,RefreshCw,Undo2} from '@lucide/svelte'
 import {call} from './rpc'
 let {ru,privacy,badge,busy=$bindable()}:{ru:boolean,privacy:boolean,badge:()=>Promise<void>,busy:string}=$props()
 type Entry={id:string,name:string,utc:string,kind:'startup'|'vault'|'tweak',enabled?:boolean,conflict?:boolean}
 let loaded=$state(false)
 let rows=$state<Entry[]>([]),filter=$state(''),query=$state(''),status=$state('')
 import {t} from './locale.svelte'
 const labels=$derived({startup:t('Startup'),vault:t('Quarantine'),tweak:t('Registry')})
 $effect(()=>{if(privacy)query=''})
 let visible=$derived.by(()=>{
  const term=privacy?'':query.trim().toLowerCase()
  return rows.filter(x=>(!filter||filter===x.kind)&&(!term||x.name.toLowerCase().includes(term)))
 })
 async function refresh(id?:string){
   busy='undo';status='';loaded=false
   try{
     if(id){
       const {planId}=await call<{planId:string}>('hub.prepare',{action:'rollback',ids:[id]})
       const outcome=await call<{status:string}>('hub.execute',{planId})
       if(outcome?.status==='missing')status=t('Entry was already removed or restored externally. List refreshed.')
       else if(outcome?.status==='conflict')status=t('Value or target was modified externally — rollback skipped to protect your changes.')
       else status=t('Rollback completed.')
       await badge()
     }
     rows=await call<Entry[]>('hub.list',{tab:'undo',unknown:false});loaded=true
   }catch{status=t('Check the current state and refresh with F5.')}finally{busy=''}
 }
 onMount(()=>{void refresh()})
</script>
<div class="heading"><h1><History/>{t('Undo Center')} {#if rows.length}<small>({visible.length})</small>{/if}</h1>
<div class="controls">
 {#if !privacy}<input type="search" aria-label={t('Search')} placeholder={t('Search')} bind:value={query}/>{/if}
 <select bind:value={filter} aria-label={t('Type')}><option value="">{t('All actions')}</option>
  {#each Object.entries(labels) as [key,label]}<option value={key}>{label}</option>{/each}</select>
 <button type="button" class="refresh" disabled={!!busy} onclick={()=>refresh()}><RefreshCw/>{t('Refresh')}</button>
</div></div>
{#if status}<p role="status" aria-live="polite">{status}</p>{/if}
{#each visible as x (x.id)}
 <article><div><small>{labels[x.kind]} · {new Date(x.utc).toLocaleString(document.documentElement.lang)}{#if x.conflict} · {t('Modified externally')}{/if}</small>
 <b>{privacy&&x.kind!=='tweak'?'••••':x.name}</b>
 {#if x.kind==='startup'} · {x.enabled?t('Enabled'):t('Disabled')}{/if}</div>
 <button disabled={!!busy} onclick={()=>refresh(x.id)}><Undo2/>{t('Undo')}</button></article>
{:else}{#if !busy&&(!status||loaded)}<article class="empty-state" role="status"><strong>{t('No reversible actions')}</strong><p>{t('Quarantine')} · {t('Startup')} · {t('Registry')}</p></article>{/if}{/each}
<style>
 .controls{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-left:auto}
 .controls input[type=search]{padding:7px 12px;border:1px solid var(--hairline);border-radius:10px;color:inherit;background:var(--surface-recessed);min-width:140px}
 .controls select{margin:0}
 .controls .refresh{background:color-mix(in srgb,var(--hover) 72%,transparent);color:var(--ink)}
 article{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:10px;overflow-wrap:anywhere;padding:16px 20px}
 article.empty-state{padding:28px 24px;flex-direction:column;text-align:center;gap:6px}
 article button{flex:none;color:var(--mint);background:var(--tint)}
</style>
