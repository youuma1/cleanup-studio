<script lang="ts">
 import {onMount} from 'svelte'
 import {ShieldCheck,ShieldAlert,Lock,RefreshCw,ExternalLink,FileOutput,Activity} from '@lucide/svelte'
 import {call} from './rpc'

 type AuditRow={id:string,utc:string,kind:string,count:number,bytes:number,status:string,reversible:boolean,detail:string}
 type TrustStatus={
   invariants:{fileGuardAcl:boolean,aclMask:string,webViewZeroNetwork:boolean,webViewNonAdmin:boolean,zeroTelemetry:boolean,mode:string,origin:string,csp:string},
   version:string,
   repoSlug:string,
   audit:AuditRow[]
 }
 type UpdateInfo={currentVersion:string,latestVersion:string,updateAvailable:boolean,changelog:string,releaseUrl:string,publishedAt:string}

 let {ru,privacy,size,busy=$bindable()}:{ru:boolean,privacy:boolean,size:(n:number)=>string,busy:string}=$props()
 const t=(en:string,r:string)=>ru?r:en

 let status=$state<TrustStatus>()
 let update=$state<UpdateInfo>()
 let updateError=$state('')
 let exportMsg=$state('')
 let checking=$state(false)

 const neverTouches=$derived(ru?[
   'Личные документы, фотографии, видео, рабочий стол (Documents, Pictures, Desktop)',
   'Исходный код, Git-репозитории, датасеты (datasets--*), конфиги, .env, SSH-ключи, пароли и cookies браузеров',
   'Системные каталоги Windows (C:\\Windows, Program Files, System Volume Information)',
   'Точки перенаправления (junction, symlink), облачные заглушки OneDrive, жёсткие ссылки и файлы с ADS',
   'Разделяемые blobs Ollama, используемые другой установленной моделью',
   'Любые файлы и папки из вашего списка исключений',
   'Ноль фоновой телеметрии и ноль автоматических сетевых запросов при запуске'
 ]:[
   'Personal documents, photos, videos, and Desktop (Documents, Pictures, Desktop)',
   'Source code, Git repositories, datasets (datasets--*), configs, .env, SSH keys, browser passwords & cookies',
   'Windows system directories (C:\\Windows, Program Files, System Volume Information)',
   'Junctions, symlinks, OneDrive cloud placeholders, hardlinks, and alternate data streams (ADS)',
   'Shared Ollama blobs still referenced by another installed model',
   'Anything matching your Exclusions list',
   'Zero background telemetry and zero automatic network calls at startup'
 ])

 async function load(){
   try{status=await call<TrustStatus>('trust.status')}catch{}
 }

 async function checkUpdates(){
   if(busy||checking)return
   checking=true;updateError='';update=undefined
   try{
     update=await call<UpdateInfo>('updates.check')
     await load()
   }catch{
     updateError=t('Could not reach GitHub Releases API (timeout or offline).','Не удалось связаться с GitHub Releases API (таймаут или нет сети).')
   }finally{checking=false}
 }

 async function openRelease(){
   try{await call('updates.open')}catch{updateError=t('Invalid release URL.','Некорректная ссылка на релиз.')}
 }

 async function exportAudit(json:boolean){
   if(busy)return
   exportMsg=''
   try{
     if(await call<boolean>('trust.export',{json,privacy}))exportMsg=t('Audit log exported.','Журнал аудита экспортирован.')
   }catch{
     exportMsg=t('Export failed.','Ошибка экспорта.')
   }
 }

 onMount(()=>{void load()})
</script>

{#if status}
 <article class="card">
  <strong><ShieldCheck/>{t('Live Security Invariants','Живой статус инвариантов безопасности')}</strong>
  <div class="grid">
   <div class="pill" class:bad={!status.invariants.fileGuardAcl}>
    {#if status.invariants.fileGuardAcl}<ShieldCheck/>{:else}<ShieldAlert/>{/if}
    <div><b>FileGuard ACL</b><small>{status.invariants.fileGuardAcl?t('Active','Активен'):t('Warning','Внимание')} · {status.invariants.aclMask}</small></div>
   </div>
   <div class="pill">
    <Lock/>
    <div><b>WebView2 Zero-Network</b><small>{status.invariants.csp}</small></div>
   </div>
   <div class="pill" class:bad={!status.invariants.webViewNonAdmin}>
    <ShieldCheck/>
    <div><b>WebView2 Non-Admin</b><small>{status.invariants.webViewNonAdmin?t('Standard user','Обычный пользователь'):t('Elevated','Повышенные права')}</small></div>
   </div>
   <div class="pill">
    <ShieldCheck/>
    <div><b>Zero Telemetry</b><small>{t('0 background calls','0 фоновых запросов')}</small></div>
   </div>
   <div class="pill">
    <Activity/>
    <div><b>{t('Storage Mode','Режим хранения')}</b><small>{status.invariants.mode}</small></div>
   </div>
  </div>
 </article>

 <article class="card">
  <div class="row-between">
   <strong><RefreshCw/>{t('Opt-in GitHub Release Check','Проверка релизов GitHub (по запросу)')}</strong>
   <small>v{status.version} · {status.repoSlug}</small>
  </div>
  <p>{t('Zero network requests at startup. Checking GitHub Releases runs strictly on manual click, never downloads or executes installers automatically, and validates release links strictly against https://github.com/.','Ноль сетевых запросов при запуске. Проверка релизов GitHub выполняется только по ручному клику, ничего не скачивает и не запускает автоматически, а ссылка строго проверяется на https://github.com/.')}</p>
  <div class="bar">
   <button class="primary" disabled={checking||!!busy} onclick={checkUpdates}><RefreshCw/>{checking?t('Checking…','Проверка…'):t('Check for updates','Проверить обновления')}</button>
   {#if update?.releaseUrl}
    <button onclick={openRelease}><ExternalLink/>{t('Open GitHub Release','Открыть релиз на GitHub')}</button>
   {/if}
  </div>
  {#if updateError}<p role="alert">{updateError}</p>{/if}
  {#if update}
   <div class="release-box">
    <b>{update.updateAvailable
      ?t(`Update available: v${update.currentVersion} → v${update.latestVersion}`,`Доступно обновление: v${update.currentVersion} → v${update.latestVersion}`)
      :t(`You are up to date (v${update.currentVersion})`,`Установлена актуальная версия (v${update.currentVersion})`)}</b>
    {#if update.changelog}<pre>{update.changelog}</pre>{/if}
   </div>
  {/if}
 </article>

 <article class="card">
  <strong><Lock/>{t('What Cleanup Studio never touches','Чего приложение никогда не касается')}</strong>
  <ul>
   {#each neverTouches as item}<li>{item}</li>{/each}
  </ul>
 </article>

 <article class="card">
  <div class="row-between">
   <strong><FileOutput/>{t('Local Audit Log','Локальный аудит-лог операций')}</strong>
   <div class="bar">
    <button disabled={!!busy} onclick={()=>exportAudit(true)}>JSON ↗</button>
    <button disabled={!!busy} onclick={()=>exportAudit(false)}>TXT ↗</button>
   </div>
  </div>
  {#if exportMsg}<p role="status">{exportMsg}</p>{/if}
  <div class="audit-list">
   {#each status.audit as row (row.id)}
    <div class="audit-row">
     <small>{new Date(row.utc).toLocaleString(ru?'ru-RU':'en-GB')}</small>
     <span class="tag">{row.kind}</span>
     <span>{row.status}</span>
     <span>{row.reversible?t('Reversible','Обратимо'):t('Direct','Прямое')}</span>
     <b>{row.bytes>0?size(row.bytes):row.count+' ×'}</b>
     <small class="detail">{privacy&&row.detail?'[private]':row.detail}</small>
    </div>
   {:else}
    <p>{t('No recorded operations yet.','Операций пока не записано.')}</p>
   {/each}
  </div>
 </article>
{/if}

<style>
 .card{margin-bottom:16px}
 .row-between,.bar{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap}
 .bar{justify-content:flex-start;margin-top:8px}
 .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:10px;margin-top:12px}
 .pill{display:flex;align-items:center;gap:10px;padding:12px;border:1px solid var(--line);border-radius:12px;background:var(--bg)}
 .pill.bad{border-color:var(--blue)}
 .pill :global(svg){color:var(--mint);flex:none}
 .pill b{display:block;font-size:14px}
 .pill small{display:block;margin:0;font-size:12px}
 ul{margin:10px 0 0;padding-left:20px;color:var(--muted);line-height:1.6}
 .release-box{margin-top:12px;padding:12px;border:1px solid var(--line);border-radius:12px;background:var(--bg)}
 .release-box pre{white-space:pre-wrap;overflow-wrap:anywhere;max-height:200px;overflow:auto;color:var(--muted);font-size:13px;margin:8px 0 0}
 .audit-list{max-height:260px;overflow:auto;margin-top:10px}
 .audit-row{display:grid;grid-template-columns:155px 90px 75px 95px 95px 1fr;gap:8px;align-items:center;padding:8px 0;border-bottom:1px solid var(--line);font-size:13px}
 .audit-row small{margin:0}
 .detail{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
 .tag{font-size:11px;padding:2px 6px;border-radius:6px;background:var(--tint);color:var(--mint);text-align:center;font-weight:600}
 @media(max-width:900px){.audit-row{grid-template-columns:1fr 1fr;gap:4px}}
</style>
