<script lang="ts">
 import {onMount} from 'svelte'
 import {TrendingDown,CheckCircle2,Clock} from '@lucide/svelte'
 import {call} from './rpc'

 type Forecast={status:'declining'|'stable'|'insufficient'|'full',confidence:'low'|'medium'|'high',drive:string,sampleCount:number,spanDays:number,currentFreeBytes:number,totalBytes:number,bytesPerWeek:number,daysUntilFull:number|null,driverName:string|null}

 let {privacy,size,disabled=false}:{privacy:boolean,size:(n:number)=>string,disabled?:boolean}=$props()
 import {t} from './locale.svelte'
 let data=$state<Forecast>()
 let error=$state('')

 async function load(){
   if(disabled)return
   error=''
   try{data=await call<Forecast>('disk.forecast')}catch{error=t('Operation unavailable or failed')}
 }
 onMount(()=>{void load()})
</script>

{#if data}
 <article class={['forecast', { compact: data.status==='insufficient', warn: data.status==='declining'&&data.confidence!=='low' }]}>
  {#if data.status==='insufficient'}
   <Clock/><span>{t('Storage Forecast')} · {t('Daily snapshots: {0}/4',data.sampleCount)}</span>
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
   <Clock/><span>{t('Storage Forecast')} · {t('Daily snapshots: {0}/4',data.sampleCount)}</span>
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
 .retry-btn{margin-left:auto}
 .forecast.warn{border-color:var(--blue);background:linear-gradient(110deg,var(--panel),var(--tint))}
 .forecast :global(svg){color:var(--mint);width:22px;height:22px;flex:none}
 .forecast b{display:block;font-size:15px;color:var(--ink);margin-bottom:3px}
 .forecast div{font-size:14px;color:var(--muted)}
 .forecast strong{color:var(--ink);font-size:14px}
 .forecast.compact{font-size:13px;padding:8px 12px;color:var(--muted)}
</style>
