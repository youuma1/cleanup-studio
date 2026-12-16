<script lang="ts">
 import {onMount} from 'svelte'
 import {Undo2} from '@lucide/svelte'
 import {call} from './rpc'
 let {ru,privacy,badge,busy=$bindable()}:{ru:boolean,privacy:boolean,badge:()=>Promise<void>,busy:string}=$props()
 type Entry={id:string,name:string,utc:string,kind:'startup'|'vault'|'tweak',enabled?:boolean,conflict?:boolean}
 let loaded=$state(false)
 let rows=$state<Entry[]>([]),filter=$state(''),status=$state('')
 import {t} from './locale.svelte'
 const labels=$derived({startup:t('Startup'),vault:t('Quarantine'),tweak:t('Registry')})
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
<div class="heading"><h2>{t('Undo Center')}</h2>
<select bind:value={filter} aria-label={t('Type')}><option value="">{t('All actions')}</option>
 {#each Object.entries(labels) as [key,label]}<option value={key}>{label}</option>{/each}</select></div>
{#if status}<p role="status">{status}</p>{/if}
{#each rows.filter(x=>!filter||filter===x.kind) as x (x.id)}
 <article><div><small>{labels[x.kind]} · {new Date(x.utc).toLocaleString(document.documentElement.lang)}{#if x.conflict} · {t('Modified externally')}{/if}</small>
 <b>{privacy&&x.kind!=='tweak'?'••••':x.name}</b>
 {#if x.kind==='startup'} · {x.enabled?t('Enabled'):t('Disabled')}{/if}</div>
 <button disabled={!!busy} onclick={()=>refresh(x.id)}><Undo2/>{t('Undo')}</button></article>
{:else}{#if !busy&&(!status||loaded)}<article role="status"><strong>{t('No reversible actions')}</strong><p>{t('Quarantine')} · {t('Startup')} · {t('Registry')}</p></article>{/if}{/each}
<style>
 article{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:8px;overflow-wrap:anywhere;padding:16px}
 button{flex:none;color:var(--mint);background:var(--tint)}
</style>
