<script lang="ts">
 import {ShieldCheck} from '@lucide/svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'
 import Share from './Share.svelte'

 type AuditRow={kind:string,bytes:number,status:string,reversible:boolean}
 type TrustSummary={audit:AuditRow[]}
 const transfers=new Set(['ai','cleanup','sweeper','dev','leftovers','games','copies','disk','file'])

 let {size,disabled=false,refreshKey=0}:{size:(n:number)=>string,disabled?:boolean,refreshKey?:number}=$props()
 let stats=$state<{bytes:number,ops:number}>()

 let generation=0
 $effect(()=>{
  void refreshKey
  const request=++generation
  if(disabled){stats=undefined;return}
  call<TrustSummary>('trust.status').then(res=>{
   if(request!==generation)return
   let bytes=0,ops=0
   for(const row of (res?.audit??[]).slice(0,100)){
    if(!row?.reversible||!transfers.has(row.kind)||row.bytes<=0)continue
    if(row.status!=='ok'&&row.status!=='partial'&&row.status!=='completed')continue
    bytes+=row.bytes
    ops++
   }
   stats=ops>0?{bytes,ops}:undefined
  }).catch(()=>{if(request===generation)stats=undefined})
  return ()=>{generation++}
 })
</script>

{#if stats}
 <article class="impact">
  <div class="impact-main">
   <ShieldCheck/>
   <div>
    <b>{t('Moved to Quarantine: ')}{size(stats.bytes)}</b>
    <small>{t('Transfers in the 100 most recent audit entries')} · {stats.ops.toLocaleString(document.documentElement.lang)}</small>
    <small>{t('Space change unknown')}</small>
   </div>
  </div>
  <div class="impact-share">
   <Share mode="quarantine" bytes={stats.bytes} caption={t('Transfers in the 100 most recent audit entries')}/>
  </div>
 </article>
{/if}

<style>
 .impact{display:flex;align-items:center;justify-content:space-between;gap:12px 16px;flex-wrap:wrap;margin:12px 0;padding:15px 20px}
 .impact-main{display:flex;align-items:center;gap:12px;min-width:0;flex:1 1 240px}
 .impact-main :global(svg){color:var(--mint);width:22px;height:22px;flex:none}
 .impact-main b{display:block;font-size:15.5px;color:var(--ink)}
 .impact-main small{display:block;margin-top:2px;font-size:13px;color:var(--muted)}
 .impact-share{flex:none;max-width:100%}
</style>
