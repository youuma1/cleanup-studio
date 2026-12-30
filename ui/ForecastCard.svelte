<script lang="ts">
 import {onMount} from 'svelte'
 import {TrendingDown,CheckCircle2,Clock} from '@lucide/svelte'
 import {call} from './rpc'

 type Forecast={history:{day:string,free:number}[],status:'declining'|'stable'|'insufficient'|'full',confidence:'low'|'medium'|'high',drive:string,sampleCount:number,spanDays:number,currentFreeBytes:number,totalBytes:number,bytesPerWeek:number,daysUntilFull:number|null,driverName:string|null}

 let {privacy,size,disabled=false}:{privacy:boolean,size:(n:number)=>string,disabled?:boolean}=$props()
 import {t} from './locale.svelte'
 let data=$state<Forecast>()
 let error=$state('')
 let start=$state(0),end=$state(0)
 const points=$derived(data?.history??[])
 const low=$derived(Math.min(...points.map(p=>p.free)))
 const high=$derived(Math.max(...points.map(p=>p.free)))
 const delta=$derived(points.length?points[end].free-points[start].free:0)
 function stamp(day:string){
  return new Date(day+'T00:00:00').toLocaleDateString(document.documentElement.lang,{day:'numeric',month:'short'})
 }
 function x(day:string){return 6+588*(Date.parse(day)-Date.parse(points[0].day))/(86400000*data!.spanDays)}
 function y(free:number){return high===low?40:72-64*(free-low)/(high-low)}

 async function load(){
   if(disabled)return
   error=''
   try{data=await call<Forecast>('disk.forecast');end=Math.max(0,data.history.length-1)}catch{error=t('Operation unavailable or failed')}
 }
 onMount(()=>{void load()})
</script>

{#if data}
 <article class={['forecast', { compact: data.status==='insufficient', warn: data.status==='declining'&&data.confidence!=='low' }]}>
  {#if data.status==='insufficient'}
   <Clock/><span>{t('Storage Forecast')} · {t('Samples')+' · '+data.sampleCount+' · '+t('Not enough snapshot history for this time window yet.')}</span>
  {:else if data.status==='full'}
   <strong>{t('Disk full')} · {data.drive}</strong>
  {:else if data.status==='declining'}
   <TrendingDown/>
   <div>
    <b>{t('Storage Forecast')} · {data.drive}</b>
    <div>
     {t("At -{0}/wk, drive {1} will fill in about {2} days",size(Math.abs(data.bytesPerWeek)),data.drive,data.daysUntilFull)}
     · {t('Confidence')} {t(data.confidence)}
     {#if data.driverName&&!privacy}
      {' · '}{t('Main driver')}: <strong>{data.driverName}</strong>
     {/if}
    </div>
   </div>
  {:else if data.status==='stable'}
   <CheckCircle2/>
   <div>
    <b>{t('Storage Forecast')} · {data.drive}</b>
    <div>{t("Free space on {0} is stable ({1} samples over {2} days) \u2014 no downward trend.",data.drive,data.sampleCount,data.spanDays)}</div>
   </div>
  {:else}
   <Clock/><span>{t('Storage Forecast')} · {t('Samples')+' · '+data.sampleCount+' · '+t('Not enough snapshot history for this time window yet.')}</span>
  {/if}
  {#if points.length>1&&data.spanDays>0}
   <details class="timeline">
    <summary>{t('Free space')} · {stamp(points[0].day)} → {stamp(points[points.length-1].day)} · {t('Compare')}</summary>
    <div class="plot">
     <svg viewBox="0 0 600 80" preserveAspectRatio="none" aria-hidden="true">
      <rect x={x(points[start].day)} width={x(points[end].day)-x(points[start].day)} height="80" fill="currentColor" opacity=".09"/>
      <polyline points={points.map(p=>x(p.day)+','+y(p.free)).join(' ')} fill="none" stroke="currentColor" stroke-width="2" vector-effect="non-scaling-stroke"/>
      {#each points as p,i}
       <circle cx={x(p.day)} cy={y(p.free)} r={i===start||i===end?5:3} fill="currentColor"><title>{stamp(p.day)} · {size(p.free)}</title></circle>
      {/each}
     </svg>
    </div>
    <div class="interval">
     {#each ['A','B'] as id,i}
      <label>{id}
       <select value={i?end:start} onchange={e=>{if(i)end=+e.currentTarget.value;else start=+e.currentTarget.value}}>
        {#each points as p,j}<option value={j} disabled={i?j<=start:j>=end}>{stamp(p.day)} · {size(p.free)}</option>{/each}
       </select>
      </label>
     {/each}
     <strong>{t('Free space')} {delta>0?'+':delta<0?'−':''}{size(Math.abs(delta))}</strong>
    </div>
   </details>
  {/if}
 </article>
{/if}
{#if !data&&error}
 <article class="forecast">
  <div><b>{t('Storage Forecast')}</b><div role="alert">{error}</div></div>
  <button type="button" class="retry-btn" {disabled} onclick={load}>{t('Refresh')}</button>
 </article>
{/if}

<style>
 .forecast{display:flex;align-items:center;gap:14px;margin:14px 0;padding:16px 20px;flex-wrap:wrap}
 .timeline{flex:1 0 100%;min-width:0;border-top:1px solid var(--hairline);padding-top:10px}
 .timeline summary{cursor:pointer;color:var(--ink);font-size:13px}
 .forecast .plot svg{width:100%;height:80px;margin:12px 0;color:var(--blue)}
 .interval,.interval label{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .interval strong{margin-left:auto;font-variant-numeric:tabular-nums}
 .retry-btn{margin-left:auto}
 .forecast.warn{border-color:var(--blue);background:linear-gradient(110deg,var(--panel),var(--tint))}
 .forecast :global(svg){color:var(--mint);width:22px;height:22px;flex:none}
 .forecast b{display:block;font-size:15px;color:var(--ink);margin-bottom:3px}
 .forecast div{font-size:14px;color:var(--muted)}
 .forecast strong{display:inline;color:var(--ink);font-size:14px}
 .forecast.compact{font-size:13px;padding:8px 12px;color:var(--muted)}
</style>
