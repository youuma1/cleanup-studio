<script lang="ts">
 import {onMount} from 'svelte'
 import {History,RefreshCw,Undo2} from '@lucide/svelte'
 import {call} from './rpc'
 import {searchMatcher} from './command-search'
 let {ru,privacy,badge,busy=$bindable()}:{ru:boolean,privacy:boolean,badge:()=>Promise<void>,busy:string}=$props()
 type Entry={id:string,name:string,utc:string,kind:'startup'|'vault'|'tweak',enabled?:boolean,conflict?:boolean}
 let loaded=$state(false)
 let rows=$state<Entry[]>([]),filter=$state(''),query=$state(''),status=$state(''),refreshError=$state(false)
 import {t} from './locale.svelte'
 const labels=$derived({startup:t('Startup'),vault:t('Quarantine'),tweak:t('Registry')})
 $effect(()=>{if(privacy)query=''})
 let visible=$derived.by(()=>{
  const term=privacy?'':query
  const matches=searchMatcher(term)
  return rows.filter(x=>(!filter||filter===x.kind)&&matches(x.name))
 })
 async function refresh(id?:string){
   if(busy)return
   busy='undo';status='';refreshError=false;loaded=false
   try{
     if(id){
       const {planId}=await call<{planId:string}>('hub.prepare',{action:'rollback',ids:[id]})
       const outcome=await call<{status:string}>('hub.execute',{planId})
       if(outcome?.status==='missing')status=t('Entry was already removed or restored externally. List refreshed.')
       else if(outcome?.status==='conflict')status=t('Value or target was modified externally — rollback skipped to protect your changes.')
       else status=t('Rollback completed.')
       rows=[]
       await badge().catch(()=>{})
     }
     try{
       rows=await call<Entry[]>('hub.list',{tab:'undo',unknown:false});loaded=true
     }catch{
       rows=[]
       if(status)refreshError=true
       else status=t('Check the current state and refresh with F5.')
     }
   }catch{status=t('Check the current state and refresh with F5.')}finally{busy=''}
 }
 onMount(()=>{void refresh()})
</script>
<div class="heading"><h1><History/>{t('Undo Center')}{#if rows.length}<span class="count">{visible.length}</span>{/if}</h1>
<div class="controls">
 {#if !privacy}<input type="search" aria-label={t('Search')} placeholder={t('Search')} bind:value={query}/>{/if}
 <button type="button" class="refresh" disabled={!!busy} onclick={()=>refresh()}><RefreshCw/>{t('Refresh')}</button>
</div></div>
<div class="bar"><div class="segmented" role="group" aria-label={t('Type')}>
 <button type="button" class={{ active: filter==='' }} aria-pressed={filter===''} onclick={()=>filter=''}>{t('All actions')}</button>
 {#each Object.entries(labels) as [key,label]}<button type="button" class={{ active: filter===key }} aria-pressed={filter===key} onclick={()=>filter=key}>{label}</button>{/each}
</div></div>
{#if status}<p role="status" aria-live="polite">{status}</p>{/if}
{#if refreshError}<p role="alert">{t('Operation unavailable. Check access and scan again.')}</p>{/if}
{#each visible as x (x.id)}
 <article><div><small>{labels[x.kind]} · {new Date(x.utc).toLocaleString(document.documentElement.lang)}{#if x.conflict} · {t('Modified externally')}{/if}</small>
 <b>{privacy&&x.kind!=='tweak'?'••••':x.name}</b>
 {#if x.kind==='startup'} · {x.enabled?t('Enabled'):t('Disabled')}{/if}</div>
 <button disabled={!!busy} onclick={()=>refresh(x.id)}><Undo2/>{t('Undo')}</button></article>
{:else}{#if !busy&&(!status||loaded)}
 {#if rows.length>0&&(query.trim()||filter)}
  <article class="empty-state" role="status"><History/><strong>{t('No matches')}</strong><button type="button" onclick={()=>{query='';filter=''}}>{t('Reset')}</button></article>
 {:else}
  <article class="empty-state" role="status"><History/><strong>{t('No reversible actions')}</strong><p>{t('Quarantine')} · {t('Startup')} · {t('Registry')}</p></article>
 {/if}
{/if}{/each}
<style>
 .heading h1{display:inline-flex;align-items:center;gap:10px}
 .count{font-size:13px;font-weight:600;padding:2px 9px;border-radius:999px;background:var(--tint);color:var(--mint);line-height:1.4;font-variant-numeric:tabular-nums}
 .controls{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-left:auto}
 .controls input[type=search]{padding:7px 12px;border:1px solid var(--hairline);border-radius:10px;color:inherit;background:var(--surface-recessed);min-width:140px}
 .controls .refresh{background:color-mix(in srgb,var(--hover) 72%,transparent);color:var(--ink)}
 .bar{margin:0 0 12px}
 article{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:10px;overflow-wrap:anywhere;padding:16px 20px}
 article.empty-state{padding:36px 24px;flex-direction:column;text-align:center;gap:8px}
 article.empty-state :global(svg){width:34px;height:34px;color:var(--mint);opacity:.85}
 article button{flex:none;color:var(--mint);background:var(--tint)}
</style>
