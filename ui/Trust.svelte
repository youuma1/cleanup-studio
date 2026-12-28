<script lang="ts">
 import {ShieldCheck,ShieldAlert,Lock,RefreshCw,ExternalLink,FileOutput,Activity} from '@lucide/svelte'
 import {call,events} from './rpc'

 type AuditRow={id:string,utc:string,kind:string,count:number,bytes:number,status:string,reversible:boolean,detail:string}
 type TrustStatus={
   runtime:{fileGuardAcl:boolean,resourceFilterInstalled:boolean,nonAdmin:boolean,mode:string}|null,
   auto:boolean,update?:UpdateInfo,
   version:string,
   repoSlug:string,
   audit:AuditRow[]
 }
 type UpdateInfo={checkedAt:string,versionOnly:boolean,bytes:number,install:boolean,command:string,currentVersion:string,latestVersion:string,updateAvailable:boolean,changelog:string,releaseUrl:string,publishedAt:string}

 let {privacy,size,busy=$bindable()}:{privacy:boolean,size:(n:number)=>string,busy:string}=$props()
 import {t} from './locale.svelte'

 let status=$state<TrustStatus>()
 let loadError=$state(false)
 let update=$state<UpdateInfo>()
 let updateError=$state('')
 let exportMsg=$state('')
 let diagMsg=$state(''),preview=$state('')
 let checking=$state(false)

 const neverTouches=$derived([t('Personal documents, photos, videos, and Desktop (Documents, Pictures, Desktop)'),t('Source code, Git repositories, datasets (datasets--*), configs, .env, SSH keys, browser passwords & cookies'),t('Windows system directories (C:\\Windows, Program Files, System Volume Information)'),t('Junctions, symlinks, OneDrive cloud placeholders, hardlinks, and alternate data streams (ADS)'),t('Shared Ollama blobs still referenced by another installed model'),t('Anything matching your Exclusions list')])

 let loadSeq=0
 async function load(){
   const seq=++loadSeq
   loadError=false
   try{
     const next=await call<TrustStatus>('trust.status')
     if(seq!==loadSeq)return
     status=next;update=next.update
   }catch{
     if(seq===loadSeq)loadError=true
   }
 }
 let copied=$state(false)
 async function copyCommand(){
   if(busy)return
   copied=false;updateError=''
   try{await call('updates.copy');copied=true}
   catch{updateError=t('Copy failed')}
 }

 let received=$state(0)
 let installing=$state(false)
 let auto=$derived(status?.auto??false)
 async function toggle(){
   if(!status||busy)return
   busy='updates'
   try{status.auto=await call<boolean>('updates.auto')}
   catch{updateError=t('Update failed. Open the release page.')}
   finally{busy=''}
 }
 async function install(){
   if(busy||!update?.install)return
   busy='updates';installing=true;received=0;updateError=''
   const progress=(e:Event)=>received=(e as CustomEvent<number>).detail
   events.addEventListener('updates.progress',progress)
   try{await call('updates.install')}
   catch(code){if(code!==-32800)updateError=t('Update failed. Open the release page.')}
   finally{events.removeEventListener('updates.progress',progress);installing=false;busy=''}
 }
 $effect(()=>{
   const result=(e:Event)=>{update=(e as CustomEvent<UpdateInfo>).detail;updateError=''}
   events.addEventListener('updates.result',result)
   return ()=>events.removeEventListener('updates.result',result)
 })

 async function checkUpdates(){
   if(busy||checking)return
   checking=true;busy='updates';updateError='';update=undefined
   try{
     update=await call<UpdateInfo>('updates.check')
   }catch{
     updateError=t('Could not verify the latest version. Try again or open GitHub.')
   }finally{checking=false;busy=''}
   await load()
 }

 async function openRelease(){
   if(busy)return
   try{await call('updates.open')}catch{updateError=t('Invalid release URL.')}
 }

 async function exportAudit(json:boolean){
   if(busy)return
   busy='trust.export';exportMsg=''
   try{
     if(await call<boolean>('trust.export',{json,privacy}))exportMsg=t('Audit log exported.')
   }catch{
     exportMsg=t('Export failed.')
   }finally{busy=''}
 }

 async function exportDiagnostics(save?:boolean){
   if(save===undefined&&preview){preview=diagMsg='';return}
   if(busy)return
   busy='trust.diagnostics';diagMsg=''
   try{
     if(save===undefined)preview=await call<string>('trust.diagnostics',{preview:true})
     else if(await call<boolean>('trust.diagnostics',{save}))diagMsg=save?t('Diagnostics saved.'):t('Copied')
   }catch{
     diagMsg=save===undefined?t('Preview unavailable'):save?t('Export failed.'):t('Copy failed')
   }finally{busy=''}
 }

 $effect(()=>{
   void privacy
   void load()
 })
</script>

{#if status}
 {#if status.runtime}
 <article class="card">
  <strong><Activity/>{t('Checked at runtime')}</strong>
  <div class="grid">
   <div class={['pill', { bad: !status.runtime.fileGuardAcl }]}>
    {#if status.runtime.fileGuardAcl}<ShieldCheck/>{:else}<ShieldAlert/>{/if}
    <div><b>FileGuard ACL</b><small>{status.runtime.fileGuardAcl?t('Active'):t('Warning')}</small></div>
   </div>
   <div class={['pill', { bad: !status.runtime.resourceFilterInstalled }]}>
    {#if status.runtime.resourceFilterInstalled}<Lock/>{:else}<ShieldAlert/>{/if}
    <div><b>{t('WebView2 request filter')}</b><small>{status.runtime.resourceFilterInstalled?t('Active'):t('Warning')}</small></div>
   </div>
   <div class={['pill', { bad: !status.runtime.nonAdmin }]}>
    {#if status.runtime.nonAdmin}<ShieldCheck/>{:else}<ShieldAlert/>{/if}
    <div><b>{t('Process privileges')}</b><small>{status.runtime.nonAdmin?t('Standard user'):t('Elevated')}</small></div>
   </div>
   <div class="pill">
    <Activity/>
    <div><b>{t('Storage Mode')}</b><small>{status.runtime.mode}</small></div>
   </div>
  </div>
 </article>
 {/if}

 <article class="card">
  <strong><Lock/>{t('Privacy')}</strong>
  <p>{t('No telemetry. Startup checks are off by default.')}</p>
 </article>

 <article class="card" data-support-diagnostics>
  <div class="row-between">
   <strong><FileOutput/>{t('Anonymized diagnostics')}</strong>
   <div class="bar">
    <button disabled={!!busy} aria-expanded={!!preview} onclick={()=>exportDiagnostics()}>{preview?t('Close'):t('Preview')}</button>
    <button disabled={!!busy} onclick={()=>exportDiagnostics(false)}>{t('Copy diagnostics')}</button>
    <button disabled={!!busy} onclick={()=>exportDiagnostics(true)}>{t('Save TXT')}</button>
   </div>
  </div>
  <p>{t('Version, OS, mode and source statuses only. No paths, usernames or apps.')}</p>
  {#if preview}<pre>{preview}</pre>{/if}
  {#if diagMsg}<p role="status">{diagMsg}</p>{/if}
 </article>

 <article class="card">
  <div class="row-between">
   <strong><RefreshCw/>{t('Opt-in GitHub Release Check')}</strong>
   <small>v{status.version} · {status.repoSlug}</small>
  </div>
  <label><input type="checkbox" class="switch" role="switch" aria-checked={auto} checked={auto} disabled={!!busy} onchange={toggle}/> {t('Check for updates at startup')} · {t('24 hours')}</label>
  <div class="bar">
   <button class="primary" disabled={checking||!!busy} onclick={checkUpdates}><RefreshCw/>{checking?t('Checking…'):t('Check for updates')}</button>
   {#if update?.releaseUrl||updateError}
    <button disabled={!!busy} onclick={openRelease}><ExternalLink/>{t('Open GitHub Release')}</button>
   {/if}
  </div>
  {#if updateError}<p role="alert">{updateError}</p>{/if}
  {#if update}
   <div class="release-box" role="status">
    <small>{t('Last checked')} · <time datetime={update.checkedAt}>{new Date(update.checkedAt).toLocaleString(document.documentElement.lang)}</time></small>
    <b>{update.updateAvailable
      ?t("Update available: v{0} \u2192 v{1}",update.currentVersion,update.latestVersion)
      :t("You are up to date (v{0})",update.currentVersion)}</b>
    {#if update.versionOnly}<p>{t('Version checked via the public release page. Automatic installation is unavailable.')}</p>{/if}
    {#if update.updateAvailable}
     {#if update.bytes}<p>{size(update.bytes)}</p>{/if}
     {#if update.command}
      <code>{update.command}</code>
      <button disabled={!!busy} onclick={copyCommand}>{copied?t('Copied'):t('Copy command')}</button>
     {:else if installing}
      <div class="bar">
       <progress aria-label={t('Install and restart')} max={update.bytes} value={received<0?undefined:received}></progress>
       <span role="status">{received<0?t('Verifying SHA-256…'):size(received)+' / '+size(update.bytes)+(update.bytes>0?' · '+Math.floor(received*100/update.bytes)+'%':'')}</span>
       <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
      </div>
     {:else if update.install}
      <button class="primary" disabled={!!busy} onclick={install}>{t('Install and restart')}</button>
     {:else}
      <p>{t('Use the release page for manual installation.')}</p>
     {/if}
    {/if}
    {#if update.changelog}<details><summary>{t('Release notes')}</summary><pre>{update.changelog}</pre></details>{/if}
   </div>
  {/if}
 </article>

 <article class="card">
  <strong><Lock/>{t('What Cleanup Studio never touches')}</strong>
  <ul>
   {#each neverTouches as item}<li>{item}</li>{/each}
  </ul>
 </article>

 <article class="card">
  <div class="row-between">
   <strong><FileOutput/>{t('Local Audit Log')}</strong>
   <div class="bar">
    <button disabled={!!busy} onclick={()=>exportAudit(true)}>JSON ↗</button>
    <button disabled={!!busy} onclick={()=>exportAudit(false)}>TXT ↗</button>
   </div>
  </div>
  {#if exportMsg}<p role="status">{exportMsg}</p>{/if}
  <div class="audit-list">
   {#each status.audit as row (row.id)}
    <div class="audit-row">
     <small>{new Date(row.utc).toLocaleString(document.documentElement.lang)}</small>
     <span class="tag">{row.kind}</span>
     <span>{row.status}</span>
     <span>{row.reversible?t('Reversible'):t('Direct')}</span>
     <b>{row.bytes>0?size(row.bytes):row.count+' ×'}</b>
     <small class="detail">{privacy&&row.detail?t('Hidden value'):row.detail}</small>
    </div>
   {:else}
    <p>{t('No recorded operations yet.')}</p>
   {/each}
  </div>
 </article>
{:else if loadError}
 <article class="card">
  <p role="alert">{t('Unavailable')}</p>
  <button disabled={!!busy} onclick={()=>load()}><RefreshCw/>{t('Recheck')}</button>
 </article>
{/if}

<style>
 .card{margin-bottom:16px}
 .row-between,.bar{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap}
 .bar{justify-content:flex-start;margin-top:8px}
 .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:10px;margin-top:12px}
 .pill{display:flex;align-items:center;gap:10px;padding:12px 14px;border:1px solid var(--hairline);border-radius:14px;background:var(--surface-recessed)}
 .pill.bad{border-color:var(--blue)}
 .pill :global(svg){color:var(--mint);flex:none}
 .pill b{display:block;font-size:14px}
 .pill small{display:block;margin:0;font-size:12px}
 ul{margin:10px 0 0;padding-left:20px;color:var(--muted);line-height:1.6}
 .release-box{margin-top:12px;padding:14px;border:1px solid var(--hairline);border-radius:14px;background:var(--surface-recessed)}
 .release-box small{display:block;margin:0 0 6px}
 .release-box summary{cursor:pointer;color:var(--mint);margin-top:10px}
 .release-box pre,[data-support-diagnostics] pre{user-select:text;white-space:pre-wrap;overflow-wrap:anywhere;max-height:200px;overflow:auto;color:var(--muted);font-size:13px;margin:8px 0 0}
 .audit-list{max-height:260px;overflow:auto;margin-top:10px}
 .audit-row{display:grid;grid-template-columns:155px 90px 75px 95px 95px 1fr;gap:8px;align-items:center;padding:8px 0;border-bottom:1px solid var(--hairline);font-size:13px}
 .audit-row small{margin:0}
 .detail{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
 .tag{font-size:11px;padding:2px 8px;border-radius:999px;background:var(--tint);color:var(--mint);text-align:center;font-weight:600}
 @media(max-width:900px){.audit-row{grid-template-columns:1fr 1fr;gap:4px}}
</style>
