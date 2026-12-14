<script lang="ts">
 import {onMount} from 'svelte'
 import {Download,RefreshCw,ShieldCheck,X} from '@lucide/svelte'
 import {call} from './rpc'

 type Row={id:string,name:string,ext:string,category:'installer'|'image'|'archive',bytes:number,ageDays:number,date:string}
 type Scan={scanId:string,folder:string,totalBytes:number,skipped:number,errors:number,rows:Row[]}
 type Outcome={declined?:boolean,bytes:number,quarantined:number,skipped:number,seconds:number}

 let {ru,privacy,size,badge,busy=$bindable(),disabled}:{ru:boolean,privacy:boolean,size:(n:number)=>string,badge:()=>Promise<void>,busy:string,disabled:boolean}=$props()
 const t=(en:string,r:string)=>ru?r:en

 let minDays=$state(30)
 let minMb=$state(50)
 let category=$state<'all'|'installer'|'image'|'archive'>('all')
 let scan=$state<Scan>()
 let selected=$state<string[]>([])
 let message=$state('')
 let outcome=$state<Outcome>()

 let visible=$derived((scan?.rows??[]).filter(r=>category==='all'||r.category===category))
 let selectedBytes=$derived(visible.filter(r=>selected.includes(r.id)).reduce((s,r)=>s+r.bytes,0))

 async function runScan(){
   if(busy||disabled)return
   busy='sweeper';message=''
   try{
     scan=await call<Scan>('sweeper.scan',{minDays,minMb})
     selected=[]
   }catch(e){
     message=e===-32800?t('Cancelled','Отменено'):t('Downloads scan unavailable.','Сканирование папки Загрузки недоступно.')
   }finally{busy=''}
 }

 async function quarantine(){
   if(busy||disabled||!scan||!selected.length)return
   busy='sweeper';message='';outcome=undefined
   try{
     const plan=await call<{planId:string}>('sweeper.prepare',{scanId:scan.scanId,ids:selected})
     const res=await call<Outcome>('sweeper.execute',{planId:plan.planId})
     if(res.declined){message=t('Cancelled','Отменено');return}
     outcome=res
     selected=[]
     await badge()
     scan=await call<Scan>('sweeper.scan',{minDays,minMb})
   }catch(e){
     message=e===-32800?t('Cancelled','Отменено'):t('Quarantine failed. Rescan and try again.','Не удалось перенести в карантин. Обновите список.')
   }finally{busy=''}
 }

 onMount(()=>{void runScan()})
</script>

<div class="heading">
 <h1><Download/>{t('Smart Downloads Sweeper','Умные загрузки')}</h1>
 <button class="primary" disabled={!!busy||disabled} onclick={runScan}><RefreshCw/>{t('Scan Downloads','Сканировать')}</button>
</div>

<p>{t('Finds forgotten heavy installers (.exe, .msi, .msix), disc images (.iso, .img), and archives (.zip, .7z, .rar) in Downloads. Documents, photos, and projects are never listed. Selected items move strictly to reversible Quarantine.','Находит в «Загрузках» забытые тяжёлые установщики (.exe, .msi, .msix), образы (.iso, .img) и архивы (.zip, .7z, .rar). Документы, фото и проекты никогда не попадают в список. Выбранное переносится строго в обратимый Карантин.')}</p>

{#if message}<p role="status">{message}</p>{/if}
{#if outcome&&!outcome.declined}
 <article class="result" role="status">
 <p>{t('Quarantined · space is freed after permanent deletion','В карантине · место освободится после окончательного удаления')}</p>
  <ShieldCheck/>
  <div>
   <h2>{t('Moved to Quarantine: ','Перенесено в карантин: ')+size(outcome.bytes)}</h2>
   <div>{t('Files','Файлов')}: {outcome.quarantined}{#if outcome.skipped>0}{' · '}{t('Skipped','Пропущено')}: {outcome.skipped}{/if}</div>
  </div>
  <button class="dismiss" aria-label={t('Dismiss','Закрыть')} title={t('Dismiss','Закрыть')} onclick={()=>outcome=undefined}><X/></button>
 </article>
{/if}

<div class="filters">
 <select bind:value={minDays} onchange={runScan} aria-label={t('Older than','Старше')}>
  <option value={30}>{t('Older than 30 days','Старше 30 дней')}</option>
  <option value={60}>{t('Older than 60 days','Старше 60 дней')}</option>
  <option value={90}>{t('Older than 90 days','Старше 90 дней')}</option>
 </select>
 <select bind:value={minMb} onchange={runScan} aria-label={t('Minimum size','Минимальный размер')}>
  <option value={50}>{t('≥ 50 MiB','≥ 50 МиБ')}</option>
  <option value={200}>{t('≥ 200 MiB','≥ 200 МиБ')}</option>
  <option value={500}>{t('≥ 500 MiB','≥ 500 МиБ')}</option>
 </select>
 <select bind:value={category} aria-label={t('Type','Тип')}>
  <option value="all">{t('All types','Все типы')}</option>
  <option value="installer">{t('Installers','Установщики')}</option>
  <option value="image">{t('Disc images','Образы дисков')}</option>
  <option value="archive">{t('Archives','Архивы')}</option>
 </select>
 {#if scan}<small>{privacy?'••••':scan.folder} · {size(scan.totalBytes)}</small>{/if}
</div>

{#if scan}
 <article class="list">
  {#each visible as r (r.id)}
   <label>
    <input type="checkbox" disabled={!!busy} bind:group={selected} value={r.id}/>
    <div class="meta">
     <strong>{r.name}</strong>
     <small>{r.ext} · {r.ageDays} {t('days old','дн.')} · {new Date(r.date).toLocaleDateString(ru?'ru-RU':'en-GB')}</small>
    </div>
    <b>{size(r.bytes)}</b>
   </label>
  {:else}
   <p class="empty">{t('No forgotten installers, images, or heavy archives matching the current filter.','Забытых установщиков, образов и тяжёлых архивов по текущему фильтру не найдено.')}</p>
  {/each}
 </article>
 {#if visible.length}
  <div class="bar">
   <b>{selected.length} · {size(selectedBytes)}</b>
   <button disabled={!!busy} onclick={()=>selected=selected.length?[]:visible.map(r=>r.id)}>
    {selected.length?t('Clear','Сбросить'):t('Select all','Выбрать все')}
   </button>
   <button class="primary" disabled={!selected.length||!!busy} onclick={quarantine}>
    <ShieldCheck/>{t('Move to Quarantine','В карантин')}
   </button>
  </div>
 {/if}
{/if}

<style>
 .bar{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:10px 0}
 .meta{flex:1;min-width:0}
 .meta strong{display:block;font-size:15px;overflow-wrap:anywhere}
 .meta small{margin:2px 0 0}
 .empty{padding:18px 0}
</style>
