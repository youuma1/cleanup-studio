<script lang="ts">
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {size,disabled,open}:{size:(n:number)=>string,disabled:boolean,open:(route:string)=>void}=$props()
 const labels={cleanup:'Cleanup',dup:'Duplicates',sweeper:'Smart Downloads',dev:'Dev Space',ai:'AI Radar',disk:'Disk Space'}
 type Row={route:keyof typeof labels,count:number,bytes:number,overlap:number,unknown:number}
 let box:HTMLDetailsElement
 let plan=$state<{total:number,rows:Row[]}>(),loading=$state(false),failed=$state(false)
 export function show(){box.open=true;box.scrollIntoView({block:'center'});box.querySelector('summary')?.focus()}
 async function load(){
  if(loading||disabled)return
  loading=true;failed=false
  try{plan=await call('sweeper.plan',{})}catch{failed=true;plan=undefined}finally{loading=false}
 }
</script>
<details bind:this={box} data-space-plan ontoggle={()=>{if(box.open)void load()}}>
 <summary>{t('Space action plan')} · {t('Read only')}</summary>
 <p>{t('Latest scans only. Shared and unverified files are excluded. Nothing has been freed.')}</p>
 <div role="status">{#if loading}{t('Scanning')}{:else if failed}{t('Unavailable')}{:else if plan}<strong>{size(plan.total)}</strong>{/if}</div>
 {#each plan?.rows??[] as r}
  <button disabled={disabled||loading} onclick={()=>open(r.route)}>
   <span>{t(labels[r.route])} · {r.route==='cleanup'?t('Safe'):r.route==='disk'?t('Read only'):t('Review')}</span>
   <span>{r.count} · {size(r.bytes)}</span>
   {#if r.overlap||r.unknown}<small>{t('Overlap')} {r.overlap} · {t('Unknown')} {r.unknown}</small>{/if}
  </button>
 {/each}
 <button disabled={disabled||loading} onclick={load}>{t('Refresh')}</button>
</details>
<style>
 details{padding:14px;background:var(--panel);border-radius:14px;margin:12px 0}
 summary{font-weight:600;cursor:pointer}
 p,small{font-size:13px;color:var(--muted)}
 button{display:flex;justify-content:space-between;flex-wrap:wrap;width:100%;margin-top:5px;gap:6px;white-space:normal}
 small{flex-basis:100%;text-align:left}
</style>
