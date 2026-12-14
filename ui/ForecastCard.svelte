<script lang="ts">
 import {onMount} from 'svelte'
 import {TrendingDown,CheckCircle2,Clock} from '@lucide/svelte'
 import {call} from './rpc'

 type Forecast={status:'declining'|'stable'|'insufficient'|'full',confidence:'low'|'medium'|'high',drive:string,sampleCount:number,spanDays:number,currentFreeBytes:number,totalBytes:number,bytesPerWeek:number,daysUntilFull:number|null,driverName:string|null}

 let {ru,privacy,size,disabled=false}:{ru:boolean,privacy:boolean,size:(n:number)=>string,disabled?:boolean}=$props()
 const t=(en:string,r:string)=>ru?r:en
 let data=$state<Forecast>()

 async function load(){
   if(disabled)return
   try{data=await call<Forecast>('disk.forecast')}catch{}
 }
 onMount(()=>{void load()})
</script>

{#if data}
 <article class="forecast" class:warn={data.status==='declining'}>
  {#if data.status==='full'}
   <strong>{t('Disk full','Диск заполнен')} · {data.drive}</strong>
  {:else if data.status==='declining'}
   <TrendingDown/>
   <div>
    <b>{t('Storage Forecast','Прогноз диска')} · {data.drive}</b>
    <div>
     {ru
       ?`При темпе -${size(Math.abs(data.bytesPerWeek))}/нед диск ${data.drive} заполнится примерно через ${data.daysUntilFull} дн.`
       :`At -${size(Math.abs(data.bytesPerWeek))}/wk, drive ${data.drive} will fill in about ${data.daysUntilFull} days`}
     · {t('Confidence','Достоверность')} {ru?({low:'низкая',medium:'средняя',high:'высокая'})[data.confidence]:data.confidence}
     {#if data.driverName&&!privacy}
      {' · '}{t('Main driver','Главный драйвер')}: <strong>{data.driverName}</strong>
     {/if}
    </div>
   </div>
  {:else if data.status==='stable'}
   <CheckCircle2/>
   <div>
    <b>{t('Storage Forecast','Прогноз диска')} · {data.drive}</b>
    <div>{ru
      ?`Свободное место на ${data.drive} стабильно (${data.sampleCount} замеров за ${data.spanDays} дн.) — тенденции к заполнению нет.`
      :`Free space on ${data.drive} is stable (${data.sampleCount} samples over ${data.spanDays} days) — no downward trend.`}</div>
   </div>
  {:else}
   <Clock/>
   <div>
    <b>{t('Storage Forecast','Прогноз диска')} · {data.drive}</b>
    <div>{ru
      ?`Недостаточно данных для линейного тренда: собрано ${data.sampleCount} из 3 ежедневных замеров.`
      :`Need at least 3 daily snapshots to calculate a disk trend (${data.sampleCount}/3 collected).`}</div>
   </div>
  {/if}
 </article>
{/if}

<style>
 .forecast{display:flex;align-items:center;gap:14px;margin:14px 0;padding:16px 20px}
 .forecast.warn{border-color:var(--blue);background:linear-gradient(110deg,var(--panel),var(--tint))}
 .forecast :global(svg){color:var(--mint);width:22px;height:22px;flex:none}
 .forecast b{display:block;font-size:15px;color:var(--ink);margin-bottom:3px}
 .forecast div{font-size:14px;color:var(--muted)}
 .forecast strong{color:var(--ink);font-size:14px}
</style>
