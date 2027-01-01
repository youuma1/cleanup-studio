<script lang="ts">
 import {onMount,tick} from 'svelte'
 import {History,RefreshCw,Undo2} from '@lucide/svelte'
 import {call} from './rpc'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'
 let {privacy,badge,busy=$bindable(),onNavigate,target}:{privacy:boolean,badge:()=>Promise<void>,busy:string,target?:string,onNavigate?:(next:string)=>void}=$props()
 type Entry={id:string,name:string,utc:string,kind:string,enabled:boolean|null,conflict:boolean,undoKey:string|null}
 let loaded=$state(false)
 let rows=$state.raw<Entry[]>([]),filter=$state(''),query=$state(''),status=$state(''),refreshError=$state(false)
 import {t} from './locale.svelte'
 const labels:Record<string,string>=$derived({reg:t('Registry backups'),reloc:t('Relocated models'),history:t('History'),startup:t('Startup'),vault:t('Quarantine'),tweak:t('Registry')})
 $effect(()=>{if(privacy)query=''})
 let visible=$derived.by(()=>{
  const term=privacy?'':query
  const matches=searchMatcher(term)
  return rows.filter(x=>(!filter||filter===x.kind)&&matches(x.name))
 })
 const pageSize=100
 let offset=$state(0)
 $effect(()=>{void visible;offset=0})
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
       if(target&&!id){
         filter=query=''
         const index=rows.findIndex(row=>row.undoKey===target)
         if(index<0)status=t('Entry was already removed or restored externally. List refreshed.')
         else {
           await tick()
           offset=Math.floor(index/pageSize)*pageSize
           await tick()
           const row=linkedRow
           row?.scrollIntoView({block:'center'})
           row?.focus({preventScroll:true})
         }
       }
     }catch{
       rows=[]
       if(status)refreshError=true
       else status=t('Check the current state and refresh with F5.')
     }
   }catch{status=t('Check the current state and refresh with F5.')}finally{busy=''}
 }
 let linkedRow:HTMLDivElement|undefined
 onMount(()=>{void refresh()})
</script>
<div class="heading"><h1><History/>{t('Undo Center')}</h1>
{#if onNavigate}
 <button type="button" disabled={!!busy} onclick={()=>onNavigate('vault')}>{t('Quarantine')}</button>
{/if}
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
{#if visible.length}
<div class="timeline">
{#if visible.length>pageSize}
 <div class="bar">
  <button disabled={offset===0||!!busy} onclick={()=>offset-=pageSize}>{t('Previous page')}</button>
  <span aria-live="polite">{offset+1}–{Math.min(offset+pageSize,visible.length)} / {visible.length}</span>
  <button disabled={offset+pageSize>=visible.length||!!busy} onclick={()=>offset+=pageSize}>{t('Next page')}</button>
 </div>
{/if}
{#each visible.slice(offset,offset+pageSize) as x (x.id)}
 {const tone=$derived(x.kind==='vault'?'var(--c-emerald)':x.kind==='tweak'?'var(--c-violet)':'var(--c-sky)')}
 <div class={['tl-item',{linked:!!target&&x.undoKey===target}]} tabindex="-1"
   data-linked-undo={target&&x.undoKey===target?true:undefined} {@attach node=>{if(target&&x.undoKey===target)linkedRow=node}}>
  <span class="tl-dot" style:--tone={tone} aria-hidden="true"></span>
  <article><div><small><span class="pill-badge" style:--tone={tone}>{labels[x.kind]}</span> · {new Date(x.utc).toLocaleString(document.documentElement.lang)}{#if x.kind==='startup'} · {x.enabled?t('Enabled'):t('Disabled')}{/if}{#if x.conflict} · {t('Modified externally')}{/if}</small>
  <b>{privacy&&x.kind!=='tweak'?'••••':x.name}</b></div>
  {#if x.kind==='history'}<small>{t('Read only')}</small>{:else}<button disabled={!!busy} onclick={()=>refresh(x.id)}><Undo2/>{t('Undo')}</button>{/if}</article>
 </div>
{/each}
</div>
{:else}{#if !busy&&(!status||loaded)}
 {#if rows.length>0&&(query.trim()||filter)}
  <article class="empty-state" role="status"><Illustration kind="search"/><strong>{t('No matches')}</strong><button type="button" onclick={()=>{query='';filter=''}}>{t('Reset')}</button></article>
 {:else}
  <article class="empty-state" role="status"><Illustration kind="undo"/><strong>{t('No reversible actions')}</strong><p>{t('Quarantine')} · {t('Startup')} · {t('Registry')}</p></article>
 {/if}
{/if}{/if}
<style>
 .segmented{flex-wrap:wrap;max-width:100%}
 .heading h1{display:inline-flex;align-items:center;gap:10px}
 .controls{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-left:auto}
 .controls input[type=search]{padding:7px 12px;border:1px solid var(--hairline);border-radius:10px;color:inherit;background:var(--surface-recessed);min-width:140px}
 .controls .refresh{background:color-mix(in srgb,var(--hover) 72%,transparent);color:var(--ink)}
 .bar{margin:0 0 12px}
 .timeline{position:relative;display:flex;flex-direction:column;gap:10px;padding-left:22px}
 .timeline::before{content:'';position:absolute;left:7px;top:14px;bottom:14px;width:2px;background:var(--hairline);border-radius:99px}
 .tl-item{position:relative}
 .tl-item.linked{outline:2px solid var(--ink);border-radius:12px}
 .tl-dot{position:absolute;left:-20px;top:24px;width:12px;height:12px;border-radius:50%;background:var(--tone,var(--mint));box-shadow:0 0 0 4px color-mix(in srgb,var(--tone,var(--mint)) 20%,var(--bg))}
 article{display:flex;align-items:center;justify-content:space-between;gap:12px;overflow-wrap:anywhere;padding:16px 20px}
 .tl-item article b{display:block;margin-top:6px;font-size:15px}
 article.empty-state{padding:36px 24px;flex-direction:column;text-align:center;gap:8px}
 article.empty-state :global(svg){width:34px;height:34px;color:var(--mint);opacity:.85}
 article button{flex:none;color:var(--mint);background:var(--tint)}
</style>
