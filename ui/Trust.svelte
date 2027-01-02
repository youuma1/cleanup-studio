<script lang="ts">
 import {ShieldCheck,ShieldAlert,Lock,RefreshCw,ExternalLink,FileOutput,Activity} from '@lucide/svelte'
 import {call,events} from './rpc'

 type AuditRow={id:string,utc:string,kind:string,section:string,count:number,bytes:number,status:string,reversible:boolean,detail:string,undoKey:string|null,undoKeys:string[]}
 type AuditCapacity={count:number,limit:number,bytes:number,maxBytes:number,percent:number,warning:boolean,paused:boolean}
 type TrustStatus={
   runtime:{fileGuardAcl:boolean,resourceFilterInstalled:boolean,nonAdmin:boolean,mode:string}|null,
   auto:boolean,update?:UpdateInfo,
   version:string,
   repoSlug:string,
   audit:AuditRow[],
   auditCapacity?:AuditCapacity
 }
 type UpdateInfo={checkedAt:string,versionOnly:boolean,bytes:number,install:boolean,command:string,currentVersion:string,latestVersion:string,updateAvailable:boolean,changelog:string,releaseUrl:string,publishedAt:string,mode?:string,scope?:string,arch?:string,flavor?:string,file?:string,needsAdmin?:boolean,hash?:string,unavailable?:string}

 let {privacy,size,onUndo=()=>{},busy=$bindable()}:{privacy:boolean,size:(n:number)=>string,onUndo?:(key?:string)=>void,busy:string}=$props()
 import {t} from './locale.svelte'

 let status=$state<TrustStatus>()
 let loadError=$state(false)
 let update=$state<UpdateInfo>()
 let updateError=$state('')
 let exportMsg=$state('')
 let includeEvents=$state(false)
 let diagMsg=$state(''),preview=$state(''),bundleFiles=$state<string[]>([]),bundleMsg=$state('')
 let checking=$state(false)
 type SelfRow={key:string,state:string,bytes:number,count:number,resettable:boolean,skipped:number}
 type Reference={kind:string,index:number,state:string,token:string,removable:boolean}
 let references=$state<Reference[]>([])
 async function removeReference(reference:Reference){
   if(busy)return
   busy='trust.referenceRemove'
   try{
     if(await call<boolean>('trust.referenceRemove',{kind:reference.kind,index:reference.index,token:reference.token}))selfNote=t('Completed')
     else selfNote=t('Check the current state and refresh with F5.')
     references=await call<Reference[]>('trust.references')
     selfRows=await call<SelfRow[]>('trust.selfCheck')
   }catch{selfNote=t('Cancelled or invalid settings')}finally{busy=''}
 }
 let selfRows=$state.raw<SelfRow[]|null>(null),selfNote=$state('')
 const selfLabels:Record<string,string>={settings:'Settings',rules:'Custom cleanup rules',startup:'Startup snapshots',health:'Health snapshots',
  tweaks:'Tweaks',tasks:'Scheduled tasks',venv:'.venv',bookmarks:'Bookmarks',github:'GitHub Releases',registry:'Undo Center',relocations:'Relocated models',audit:'Local Audit Log',updates:'Updates',duplicates:'Duplicates',vault:'Quarantine',disk:'Disk snapshots'}
 function selfState(state:string){
  return t(state==='paused'?'Paused':state==='near-limit'?'Near limit':state==='stale-reference'?'Stale references':state==='legacy-unhashed'?'Legacy backup without checksum. Review manually before restoring.':state==='hash-mismatch'?'Hash mismatch':state==='valid'?'Valid':state==='missing'?'Missing':state==='corrupt'?'Corrupt':'Unavailable')
 }
 async function exportAuditScript(){
  if(busy)return
  busy='trust.auditScript';selfNote=''
  try{if(await call<boolean>('trust.auditScript'))selfNote=t('Saved')}
  catch{selfNote=t('Operation unavailable or failed')}finally{busy=''}
 }
 async function selfCheck(reset=false){
  if(busy)return
  busy='trust.selfCheck';selfNote=''
  try{
   const count=reset?await call<number>('trust.resetCaches'):null
   selfRows=await call<SelfRow[]>('trust.selfCheck')
   references=await call<Reference[]>('trust.references')
   if(count!==null)selfNote=t('Removed')+' · '+count
  }catch(e){selfNote=t(e===-32800?'Cancelled':'Operation unavailable or failed')}
  finally{busy=''}
 }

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
 let copyTimer:number|undefined
 $effect(()=>{void update;copied=false;clearTimeout(copyTimer)})
 async function copyCommand(){
   if(busy)return
   copied=false;updateError='';clearTimeout(copyTimer)
   try{await call('updates.copy');copied=true;copyTimer=window.setTimeout(()=>copied=false,2500)}
   catch{updateError=t('Copy failed')}
 }

 let received=$state(0),stage=$state(''),verified=$state('')
 let installing=$state(false)
 let auto=$derived(status?.auto??false)
 function updateErrorText(code:number){
  return code===-32010?t('Network error while downloading the update.')
   :code===-32011?t('rateLimited')
   :code===-32012?t('This release does not include a package for this build.')
   :code===-32013?t('The downloaded update did not match SHA256SUMS.txt.')
   :code===-32014?t('Not enough free space to download the update.')
   :code===-32015?t('Close running app instances and try again.')
   :code===-32016?t('Administrator approval was cancelled.')
   :code===-32017?t('Update failed to start and was rolled back to the previous version.')
   :code===-32018?t('Rollback failed. Reinstall from the release page.')
   :code===-32019?t('This copy is managed by Scoop or WinGet. Use the command above.')
   :code===-32024?t('Installation changed since the update check. Check again.')
   :code===-32025?t('adminRequired')
   :code===-32026?t('The app folder path is too long for automatic update. Move Cleanup Studio to a shorter path or download the new archive manually.')
   :code===-32022||code===-32023?t('Use the release page for manual installation.')
   :t('Update failed. Open the release page.')
 }
 function modeLabel(mode?:string){
  return mode==='installer'?t('Installed'):mode==='managed'?t('Managed'):t('Portable')
 }
 function unavailableText(info:UpdateInfo){
  if(info.unavailable==='pathTooLong')return t('The app folder path is too long for automatic update. Move Cleanup Studio to a shorter path or download the new archive manually.')
  if(info.unavailable==='missingAsset')return t('This release does not include a package for this build.')
  if(info.unavailable==='readOnly')return t('Updates cannot be installed in this folder. Use the release page.')
  return t('Use the release page for manual installation.')
 }
 async function toggle(){
   if(!status||busy)return
   busy='updates'
   try{status.auto=await call<boolean>('updates.auto')}
   catch{updateError=t('Update failed. Open the release page.')}
   finally{busy=''}
 }
 async function install(){
   if(busy||!update?.install)return
   busy='updates';installing=true;received=0;stage='download';verified='';updateError=''
   const progress=(e:Event)=>received=(e as CustomEvent<number>).detail
   const stageEvent=(e:Event)=>{
     const detail=(e as CustomEvent<{stage?:string,hash?:string}>).detail
     if(detail?.stage)stage=detail.stage
     if(detail?.hash)verified=detail.hash
   }
   events.addEventListener('updates.progress',progress)
   events.addEventListener('updates.stage',stageEvent)
   try{await call('updates.install')}
   catch(code){
     const err=typeof code==='number'?code:-32000
     if(err!==-32800){
       updateError=updateErrorText(err)
       if([-32012,-32016,-32022,-32024,-32026].includes(err))await load().catch(()=>{})
     }
     stage=''
   }
   finally{events.removeEventListener('updates.progress',progress);events.removeEventListener('updates.stage',stageEvent);installing=false;busy=''}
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

 let section=$state(''),auditStatus=$state(''),days=$state(0)
 const sections=['cleanup','updates','quarantine','registry','startup','ai','rules','other']
 const auditLabels=['Cleanup','Updates','Quarantine','Undo Center','Startup','AI Radar','Custom cleanup rules','Other']
 function auditState(row:AuditRow){
   const state=row.status.toLowerCase()
   return state==='ok'&&row.kind==='undo'?'restored':state==='partial'?'partial-failure':state==='cancelled'?'failed':state
 }
 const auditRows=$derived((status?.audit??[]).filter(row=>(!section||section===(row.section??'other'))&&
   (!auditStatus||auditStatus===auditState(row))&&(!days||Date.parse(row.utc)>=Date.now()-days*86400000)))
 let pruneDays=$state(90)
 let retentionEl=$state<HTMLElement|null>(null)
 function focusPrune(){
   retentionEl?.scrollIntoView({behavior:'smooth',block:'center'})
   retentionEl?.querySelector<HTMLButtonElement>('button')?.focus()
 }
 async function pruneAudit(){
   if(busy)return
   busy='trust.auditPrune'
   try {
     const count=await call<number>('trust.auditPrune',{days:pruneDays})
     status=await call<TrustStatus>('trust.status')
     exportMsg=t('Removed')+' · '+count
   }catch(e){exportMsg=t(e===-32800?'Cancelled':'Check the current state and refresh with F5.')}finally{busy=''}
 }
 async function exportAudit(format:string){
   if(busy)return
   busy='trust.export';exportMsg=''
   try{
     if(await call<boolean>('trust.export',{format,section,status:auditStatus,days}))exportMsg=t('Audit log exported.')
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

 async function exportBundle(save?:boolean){
   if(save===undefined&&bundleFiles.length){bundleFiles=[];bundleMsg='';return}
   if(busy)return
   busy='trust.bundle';bundleMsg=''
   try{
     if(save===undefined){
       const res=await call<{files:string[]}>('trust.bundle',{preview:true})
       bundleFiles=res?.files??[]
     }else if(await call<boolean>('trust.bundle',includeEvents?{save,events:true}:{save})){
       bundleMsg=t('Support bundle saved.')
     }
   }catch{
     bundleMsg=save===undefined?t('Preview unavailable'):t('Export failed.')
   }finally{busy=''}
 }
 type BundleDiff={schemaVersion:number,summaryChanged:boolean,changes:{section:string,key:string,before:string,after:string}[],sourceChanges?:{section:string,key:string,before:string,after:string}[],auditCountDelta?:number}
 let bundleDiff=$state.raw<BundleDiff|null>(null)
 async function compareBundles(){
   if(busy)return
   busy='trust.bundleDiff';bundleDiff=null;bundleMsg=''
   try{bundleDiff=await call<BundleDiff>('trust.bundleDiff')}
   catch{bundleMsg=t('Preview unavailable')}
   finally{busy=''}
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

 <article class="card" data-self-check>
  <div class="row-between">
   <strong><Activity/>{t('Cleanup Studio health')}</strong>
   <div class="bar">
    <button disabled={!!busy} onclick={()=>selfCheck()}>{t('Check')}</button>
    <button disabled={!!busy} onclick={exportAuditScript}>{t('Export audit script')}</button>
    <button disabled={!!busy||!selfRows?.some(r=>r.resettable)} onclick={()=>selfCheck(true)}>{t('Reset stale caches')}</button>
   </div>
  </div>
  <p>{t('Checks app data locally. Quarantine size comes from its manifest.')}</p>
  {#each references as row (row.kind+row.index)}
    <div class="self-row" data-stale-reference><b>{row.kind==='github'?'GitHub Releases':'.venv'} #{row.index+1}</b>
      <span>{row.state==='duplicate'?t('Duplicate'):selfState(row.state)}</span>
      {#if row.removable}<button disabled={!!busy} onclick={()=>removeReference(row)}>{t('Remove')}</button>{/if}
    </div>
  {/each}
  {#each selfRows??[] as row (row.key)}
   <div class="bundle-change"><b>{t(selfLabels[row.key]??row.key)}</b>
    <span>{selfState(row.state)} · {row.count} · {size(row.bytes)}{row.skipped?' · '+t('Skipped damaged rows: {0}',row.skipped):''}{row.resettable?' · '+t('Stale cache'):''}</span>
   </div>
  {/each}
  {#if selfNote}<p role="status">{selfNote}</p>{/if}
 </article>
 <article class="card" data-support-diagnostics>
  <div class="row-between">
   <strong><FileOutput/>{t('Anonymized diagnostics')}</strong>
   <div class="bar">
    <button disabled={!!busy} aria-expanded={!!preview} onclick={()=>exportDiagnostics()}>{preview?t('Close'):t('Preview')}</button>
    <button disabled={!!busy} onclick={()=>exportDiagnostics(false)}>{t('Copy diagnostics')}</button>
    <button disabled={!!busy} onclick={()=>exportDiagnostics(true)}>{t('Save TXT')}</button>
    <button data-support-bundle disabled={!!busy} onclick={()=>bundleFiles.length?exportBundle(true):exportBundle()}>{bundleFiles.length?t('Save'):t('Create support bundle')}</button>
    <button data-bundle-diff disabled={!!busy} onclick={compareBundles}>{t('Compare support bundles')}</button>
   </div>
  </div>
  {#if bundleDiff}
   <div role="status" data-bundle-diff-results class="bundle-diff">
    <p>{t('Compare support bundles')}: {bundleDiff.changes.length} · {t('Sources changed')}: {bundleDiff.sourceChanges?.length??0}</p>
    {#each [...bundleDiff.changes,...(bundleDiff.sourceChanges??[])].slice(0,12) as c}
     <div class="bundle-change"><b>{c.section} · {c.key}</b><span>{c.before} → {c.after}</span></div>
    {/each}
   </div>
  {/if}
  <p>{t('Version, OS, mode and source statuses only. No paths, usernames or apps.')}</p>
  {#if bundleFiles.length}
   <label><input type="checkbox" disabled={!!busy} bind:checked={includeEvents}/>{t('Include system event counts for 30 days')}</label>
   <p role="status"><small>{t('Bundle contents')}{': '+bundleFiles.join(', ')}</small></p>
  {/if}
  {#if bundleMsg}<p role="status">{bundleMsg}</p>{/if}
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
     {#if update.mode||update.file||update.needsAdmin}
      <div class="update-meta">
       {#if update.mode}<span class="pill-badge">{modeLabel(update.mode)}</span>{/if}
       {#if update.file}<small>{update.file}</small>{/if}
       {#if update.needsAdmin}<span class="pill-badge warn">{t('May request UAC')}</span>{/if}
      </div>
     {/if}
     {#if update.bytes}<p>{size(update.bytes)}</p>{/if}
     {#if update.command}
      <code>{update.command}</code>
      <button disabled={!!busy} onclick={copyCommand}>{copied?t('Copied'):t('Copy command')}</button>
     {:else if installing}
      <div class="bar update-progress">
       <progress aria-label={t('Install and restart')} max={update.bytes>0?update.bytes:undefined} value={stage==='download'&&update.bytes>0?Math.max(0,received):undefined}></progress>
       <span role="status">
        {#if stage==='verify'}{t('Verifying SHA-256…')}
        {:else if stage==='prepare'}{t('Preparing update…')}
        {:else if stage==='restart'}{t('Restarting to install…')}
        {:else}{t('Downloading update…')}{/if}
        {#if stage==='download'&&update.bytes>0&&received>0} · {size(received)} / {size(update.bytes)}{/if}
       </span>
       {#if stage==='download'||stage==='verify'||stage==='prepare'}<button onclick={()=>call('cancel')}>{t('Cancel')}</button>{/if}
       {#if verified}<small class="update-hash">{t('SHA-256 verified')} · {verified}</small>{/if}
      </div>
     {:else if update.install}
      <button class="primary" disabled={!!busy} onclick={install}>{t('Install and restart')}</button>
     {:else}
      <p>{update.unavailable?unavailableText(update):t('Use the release page for manual installation.')}</p>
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
   <strong><FileOutput/>{t('Local Audit Log')}{#if status.auditCapacity} <small data-audit-capacity>({status.auditCapacity.count} / {status.auditCapacity.limit} · {status.auditCapacity.percent}%)</small>{/if}</strong>
   <div class="bar">
    {#each ['csv','json','html'] as format}<button disabled={!!busy} onclick={()=>exportAudit(format)}>{format.toUpperCase()} ↗</button>{/each}
   </div>
  </div>
  {#if status.auditCapacity?.paused}
   <div class="audit-banner bad" role="alert" data-audit-paused>
    <span>{t('Audit log is full. Recording is paused until space is freed; Undo Center is unaffected.')}</span>
    <button type="button" disabled={!!busy} onclick={focusPrune}>{t('Prune history')}</button>
   </div>
  {:else if status.auditCapacity?.warning}
   <div class="audit-banner warn" role="status" data-audit-warning>
    <span>{t('Audit log is almost full. Prune older completed entries to keep recording.')}</span>
    <button type="button" disabled={!!busy} onclick={focusPrune}>{t('Prune history')}</button>
   </div>
  {/if}
  {#if exportMsg}<p role="status">{exportMsg}</p>{/if}
  <div class="bar" data-audit-timeline>
    <select aria-label={t('Category')} bind:value={section}><option value="">{t('All')}</option>{#each sections as key,i}<option value={key}>{t(auditLabels[i])}</option>{/each}</select>
    <select aria-label={t('Status')} bind:value={auditStatus}><option value="">{t('All')}</option>{#each ['ok','partial-failure','failed','restored'] as key}<option>{key}</option>{/each}</select>
    <select aria-label={t('days')} bind:value={days}><option value={0}>{t('All')}</option>{#each [7,30,90] as n}<option value={n}>{n} {t('days')}</option>{/each}</select>
  </div>
  <div class="bar" data-audit-retention bind:this={retentionEl}>
   <select aria-label={t('days')} bind:value={pruneDays} disabled={!!busy}><option value={90}>90 {t('days')}</option><option value={180}>180 {t('days')}</option></select>
   <button disabled={!!busy} onclick={pruneAudit}>{t('Prune history')}</button>
  </div>
  <div class="audit-list">
   {#each auditRows as row (row.id)}
    <div class="audit-row">
     <small>{new Date(row.utc).toLocaleString(document.documentElement.lang)}</small>
     <span class="tag">{row.kind}</span>
     <span>{auditState(row)}</span>
     {#if (row.undoKeys?.length??0)>1}
      <details><summary>{t('Undo Center')} · {row.undoKeys.length}</summary>
       {#each row.undoKeys as key,i}<button onclick={()=>onUndo(key)}>{t('Undo Center')} #{i+1}</button>{/each}
      </details>
     {:else if row.reversible}<button onclick={()=>onUndo(row.undoKeys?.[0]??row.undoKey??undefined)}>{t('Undo Center')}</button>{:else}<span>{t('Direct')}</span>{/if}
     <b>{row.bytes>0?size(row.bytes):row.count+' ×'}</b>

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
 .bundle-diff{margin-block:8px;overflow-wrap:anywhere}
 .bundle-change{display:flex;flex-wrap:wrap;justify-content:space-between;gap:4px 16px;padding-block:4px}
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
 .update-meta{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:6px 0}
 .update-meta small{margin:0;font-size:12px;overflow-wrap:anywhere}
 .pill-badge.warn{color:var(--c-amber);border-color:color-mix(in srgb,var(--c-amber) 45%,transparent);background:color-mix(in srgb,var(--c-amber) 14%,transparent)}
 .update-progress{flex-wrap:wrap;gap:6px 10px}
 .update-hash{flex:1 0 100%;margin:0;font-family:Consolas,'Cascadia Mono',monospace;font-size:11px;overflow-wrap:anywhere}
 .release-box summary{cursor:pointer;color:var(--mint);margin-top:10px}
 .release-box pre,[data-support-diagnostics] pre{user-select:text;white-space:pre-wrap;overflow-wrap:anywhere;max-height:200px;overflow:auto;color:var(--muted);font-size:13px;margin:8px 0 0}
 .audit-list{max-height:260px;overflow:auto;margin-top:10px}
 .audit-banner{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;margin:10px 0 4px;padding:10px 12px;border-radius:12px;border:1px solid var(--hairline);background:var(--surface-recessed);color:var(--ink);font-size:13px}
 .audit-banner.warn{border-color:var(--c-amber)}
 .audit-banner.bad{border-color:var(--blue)}
 .audit-row{display:grid;grid-template-columns:155px 90px 75px 95px 95px 1fr;gap:8px;align-items:center;padding:8px 0;border-bottom:1px solid var(--hairline);font-size:13px}
 .audit-row small{margin:0}
 .tag{font-size:11px;padding:2px 8px;border-radius:999px;background:var(--tint);color:var(--mint);text-align:center;font-weight:600}
 @media(max-width:900px){.audit-row{grid-template-columns:1fr 1fr;gap:4px}}
</style>
