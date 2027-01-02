<script lang="ts">
 import {onMount} from 'svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'
 type StartupDriftBadge={status:string,added:number,removed:number,changed:number}
 let {disabled,open}:{disabled:boolean,open:(compare:boolean)=>void}=$props()
 let badge=$state<StartupDriftBadge>(),failed=$state(false)
 async function load(){
   failed=false
   try{badge=await call<StartupDriftBadge>('boot.drift')}
   catch{failed=true}
 }
 onMount(()=>{void load()})
</script>
<div class="drift" data-startup-drift>
 <b>{t('Clean start')}</b>
 {#if badge?.status==='ready'}
  <span>{badge.added||badge.removed||badge.changed
    ?t('New')+' '+badge.added+' · '+t('Removed')+' '+badge.removed+' · '+t('Changed')+' '+badge.changed
    :t('Matches the baseline')}</span>
  <button {disabled} onclick={()=>open(true)}>{t('Compare')}</button>
 {:else if badge?.status==='missing'}
  <span>{t('Baseline not pinned')}</span>
  <button {disabled} onclick={()=>open(false)}>{t('Startup snapshots')}</button>
 {:else if failed}
  <span>{t('Unavailable')}</span>
  <button {disabled} onclick={load}>{t('Check again')}</button>
 {:else}
  <span role="status">{t('Checking…')}</span>
 {/if}
</div>
<style>
 .drift{display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:10px 12px;border-radius:12px;background:var(--panel)}
 .drift span{flex:1;min-width:9ch}
</style>
