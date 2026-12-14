<script lang="ts">
 import {onMount} from 'svelte'
 import {BrainCircuit,FolderPlus,RefreshCw,ShieldCheck,Trash2,AlertTriangle,Copy,X,ChevronDown,ChevronUp} from '@lucide/svelte'
 import {call} from './rpc'
 import Share from './Share.svelte'

 type Row={id:string,platform:string,kind:'model'|'incomplete'|'cache',format:string,name:string,path:string,bytes:number,uniqueBytes:number,lastUsed:string,duplicateGroup:string|null,sharedBlobs:number,isDirectory:boolean,busy:boolean}
 type ErrorDetail={platform:string,path:string,reason:string}
 type Scan={scanId:string,activeProcesses:string[],totalBytes:number,duplicateBytes:number,skipped:number,errors:number,errorDetails?:ErrorDetail[],folders:string[],rows:Row[]}
 type Outcome={declined?:boolean,bytes:number,quarantined:number,preservedSharedBlobs:number,skipped:number,seconds:number}

 let {ru,privacy,size,badge,busy=$bindable(),disabled}:{ru:boolean,privacy:boolean,size:(n:number)=>string,badge:()=>Promise<void>,busy:string,disabled:boolean}=$props()
 const t=(en:string,r:string)=>ru?r:en

 let scan=$state<Scan>()
 let selected=$state<string[]>([])
 let filter=$state<'all'|'model'|'incomplete'|'cache'|'dup'>('all')
 let message=$state('')
 let outcome=$state<Outcome>()
 let showErrors=$state(false)

 function reasonLabel(code:string){
   if(code==='access-denied')return t('Access denied','Отказано в доступе')
   if(code==='in-use')return t('File in use','Файл занят процессом')
   if(code==='not-found')return t('Path not found','Путь не найден')
   return t('Read error','Ошибка чтения')
 }

 let visible=$derived.by(()=>{
   const rows=scan?.rows??[]
   if(filter==='all')return rows
   if(filter==='dup')return rows.filter(r=>!!r.duplicateGroup)
   return rows.filter(r=>r.kind===filter)
 })
 let selectedRows=$derived((scan?.rows??[]).filter(r=>selected.includes(r.id)))
 let selectedBytes=$derived(selectedRows.reduce((s,r)=>s+r.uniqueBytes,0))

 async function run(method:'ai.scan'|'ai.folders.add'|'ai.folders.remove',params:object={}){
   if(busy||disabled)return
   busy='ai';message='';showErrors=false
   try{
     scan=await call<Scan>(method,params)
     selected=[]
   }catch(e){
     message=e===-32800?t('Cancelled','Отменено'):t('Scan unavailable. Check folder access.','Сканирование недоступно. Проверьте доступ к папкам.')
   }finally{busy=''}
 }

 async function quarantine(){
   if(busy||disabled||!scan||!selected.length)return
   busy='ai';message='';outcome=undefined
   try{
     const plan=await call<{planId:string}>('ai.prepare',{scanId:scan.scanId,ids:selected})
     const res=await call<Outcome>('ai.execute',{planId:plan.planId})
     if(res.declined){
       message=t('Cancelled','Отменено')
       return
     }
     outcome=res
     selected=[]
     await badge()
     scan=await call<Scan>('ai.scan')
   }catch(e){
     message=e===-32800?t('Cancelled','Отменено'):t('Quarantine failed. Close running AI servers and rescan.','Не удалось перенести в карантин. Закройте активные ИИ-серверы и обновите список.')
   }finally{busy=''}
 }

 onMount(()=>{void run('ai.scan')})
</script>

<div class="heading">
 <h1><BrainCircuit/>AI Radar</h1>
 <div class="actions">
  <button disabled={!!busy||disabled} onclick={()=>run('ai.folders.add')}><FolderPlus/>{t('Add folder','Добавить папку')}</button>
  <button class="primary" disabled={!!busy||disabled} onclick={()=>run('ai.scan')}><RefreshCw/>{t('Rescan','Обновить')}</button>
 </div>
</div>

<p>{t('Read-only radar for local AI models (Ollama, HuggingFace, LM Studio, GGUF/ComfyUI) and ML caches. Selected items move strictly to reversible Quarantine; shared Ollama layers are preserved.','Безопасный радар локальных ИИ-моделей (Ollama, HuggingFace, LM Studio, GGUF/ComfyUI) и ML-кэшей. Выбранное переносится строго в обратимый Карантин; общие слои Ollama сохраняются.')}</p>

{#if message}<p role="status">{message}</p>{/if}

{#if outcome&&!outcome.declined}
 <article class="result" role="status">
 <p>{t('Quarantined · space is freed after permanent deletion','В карантине · место освободится после окончательного удаления')}</p>
  <ShieldCheck/>
  <div>
   <h2>{t('Quarantined ','В карантине ')+size(outcome.bytes)}</h2>
   <div>
    {t('Items moved','Перенесено')}: {outcome.quarantined}
    {#if outcome.preservedSharedBlobs>0}{' · '}{t('Shared layers preserved','Общие слои сохранены')}: {outcome.preservedSharedBlobs}{/if}
    {#if outcome.skipped>0}{' · '}{t('Skipped','Пропущено')}: {outcome.skipped}{/if}
   </div>
  </div>
  <button class="dismiss" aria-label={t('Dismiss','Закрыть')} title={t('Dismiss','Закрыть')} onclick={()=>outcome=undefined}><X/></button>
  <div class="result-footer">
   <Share {ru} bytes={outcome.bytes} seconds={outcome.seconds} groups={[{group:6,bytes:outcome.bytes}]} mode="ai"/>
  </div>
 </article>
{/if}

{#if scan?.activeProcesses?.length}
 <article class="warn" role="alert">
  <AlertTriangle/>
  <div>
   <b>{t('Active AI processes detected','Обнаружены запущенные ИИ-процессы')}: {scan.activeProcesses.join(', ')}</b>
   <div>{t('Close running model servers before quarantining their models.','Закройте серверы моделей перед переносом их файлов в карантин.')}</div>
  </div>
 </article>
{/if}

{#if scan}
 {#if scan.folders.length}
  <div class="chips">
   <small>{t('Custom model folders','Пользовательские папки')}:</small>
   {#each scan.folders as folder,i}
    <span class="chip">{folder}<button aria-label={t('Remove','Убрать')} disabled={!!busy} onclick={()=>run('ai.folders.remove',{index:i})}><Trash2/></button></span>
   {/each}
  </div>
 {/if}

 <div class="bar">
  <b>{t('Reclaimable','Можно освободить')}: {size(scan.totalBytes)}</b>
  {#if scan.duplicateBytes>0}<em><Copy/>{t('Duplicates','Дубликаты')}: {size(scan.duplicateBytes)}</em>{/if}
  <div class="stats-right">
   <small>{t('Skipped','Пропущено')}: {scan.skipped}</small>
   {#if scan.errors>0}
    <button class="err-btn" aria-expanded={showErrors} onclick={()=>showErrors=!showErrors} title={t('Inspect read errors','Показать причины ошибок чтения')}>
     {t('Errors','Ошибки')}: {scan.errors}
     {#if showErrors}<ChevronUp/>{:else}<ChevronDown/>{/if}
    </button>
   {:else}
    <small>{t('Errors','Ошибки')}: 0</small>
   {/if}
  </div>
 </div>

 {#if showErrors&&scan.errors>0}
  <article class="err-box" role="region" aria-label={t('Read errors','Ошибки чтения')}>
   <b>{t('Unreadable paths during scan','Не удалось прочитать при сканировании')}</b>
   {#if scan.errorDetails?.length}
    <ul>
     {#each scan.errorDetails as err}
      <li>
       <span class="tag muted">{err.platform}</span>
       <span>{reasonLabel(err.reason)}</span>
       {#if err.path}<code>{privacy?'••••':err.path}</code>{/if}
      </li>
     {/each}
    </ul>
   {:else}
    <p>{t('Some system or locked cache files could not be accessed without closing background apps.','Часть системных или занятых кэш-файлов была недоступна для чтения без закрытия фоновых приложений.')}</p>
   {/if}
  </article>
 {/if}

 <div class="bar">
  {#each [['all',t('All','Все')],['model',t('Models','Модели')],['incomplete',t('Incomplete','Незавершённые')],['cache',t('ML Caches','ML-кэши')],['dup',t('Duplicates','Дубликаты')]] as [key,label]}
   <button class:active={filter===key} onclick={()=>filter=key as any}>{label}</button>
  {/each}
 </div>

 <article class="list">
  {#each visible as r (r.id)}
   <label class:busyrow={r.busy}>
    <input type="checkbox" disabled={!!busy||r.busy} bind:group={selected} value={r.id}/>
    <div class="meta">
     <div class="title">
      <span class="tag">{r.platform}</span>
      <span class="tag muted">{r.format}</span>
      {#if r.duplicateGroup}<span class="tag dup">{t('Dup','Дубль')} #{r.duplicateGroup}</span>{/if}
      {#if r.sharedBlobs>0}<span class="tag muted">{t('Shared layers','Общие слои')}: {r.sharedBlobs}</span>{/if}
      {#if r.busy}<span class="tag warn-tag">{t('In use','Занято')}</span>{/if}
      <strong>{r.name}</strong>
     </div>
     <small>{privacy?'••••':r.path} · {new Date(r.lastUsed).toLocaleDateString(ru?'ru-RU':'en-GB')}</small>
    </div>
    <b>{size(r.uniqueBytes)}{#if r.uniqueBytes!==r.bytes}<small class="sub"> / {size(r.bytes)}</small>{/if}</b>
   </label>
  {:else}
   <p class="empty">{t('No AI models or ML caches found in scanned locations. Add a custom folder if your models live elsewhere.','Локальные ИИ-модели и ML-кэши не найдены. Добавьте папку, если модели хранятся в другом каталоге.')}</p>
  {/each}
 </article>

 {#if visible.length}
  <div class="bar">
   <b>{selected.length} · {size(selectedBytes)}</b>
   <button disabled={!!busy} onclick={()=>selected=selected.length?[]:visible.filter(r=>!r.busy).map(r=>r.id)}>
    {selected.length?t('Clear','Сбросить'):t('Select all','Выбрать все')}
   </button>
   <button class="primary" disabled={!selected.length||!!busy} onclick={quarantine}>
    <ShieldCheck/>{t('Move to Quarantine','В карантин')}
   </button>
  </div>
 {/if}
{/if}

<style>
 .actions,.bar,.chips,.title,.stats-right{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .actions,.stats-right{margin-left:auto}
 .bar{margin:10px 0}
 .chips{margin:8px 0}
 .chip{display:inline-flex;align-items:center;gap:6px;padding:4px 10px;border:1px solid var(--line);border-radius:16px;font-size:13px;color:var(--ink)}
 .chip button{padding:2px}
 .warn{display:flex;align-items:center;gap:12px;border-color:var(--blue);background:var(--tint);margin:10px 0}
 .err-btn{padding:4px 9px;font-size:13px;border:1px solid var(--line);color:var(--ink)}
 .err-box{margin:8px 0 12px;padding:14px 18px}
 .err-box ul{margin:8px 0 0;padding:0;list-style:none;display:flex;flex-direction:column;gap:6px;max-height:180px;overflow:auto}
 .err-box li{display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:13px;color:var(--muted)}
 .err-box code{font-size:12px;color:var(--ink);overflow-wrap:anywhere}
 .meta{flex:1;min-width:0}
 .meta strong{font-size:15px;overflow-wrap:anywhere}
 .meta small{display:block;overflow-wrap:anywhere;margin:3px 0 0}
 .tag{font-size:11px;padding:2px 7px;border-radius:6px;background:var(--tint);color:var(--mint);font-weight:600}
 .tag.muted{background:var(--hover);color:var(--muted)}
 .tag.dup{background:var(--hover);color:var(--blue)}
 .tag.warn-tag{background:var(--hover);color:var(--ink)}
 .busyrow{opacity:.6}
 .empty{padding:18px 0}
 .sub{display:block;font-weight:400;font-size:11px}
 em{display:inline-flex;align-items:center;gap:5px;color:var(--mint);font-style:normal;font-size:14px}
</style>
