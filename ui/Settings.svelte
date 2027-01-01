<script lang="ts">
 import {FileOutput,FolderLock,Pencil,Plus,X,Trash2,ShieldCheck,Settings2} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call} from './rpc'
 import Environment from './Environment.svelte'
 import Trust from './Trust.svelte'
 type Settings={hidePhotos:boolean,watch:string,last:string|null,ttl:number,threshold:number,accent:boolean,tray:boolean,profile:string,time:string,schedule:string,portable:boolean,recovery:boolean,recoveryToken?:string|null,rules:{path:string,kind:string}[]}
 let {prefs,t,save,apply,themes,report,size,initialTab='general',onReplayWelcome=()=>{},onUndo=()=>{},busy=$bindable()}:{prefs:{choice:string,languages:Record<string,string>,lang:string,theme:string,privacy:boolean},t:(a:string)=>string,save:(v:{lang?:string,theme?:string,privacy?:boolean})=>void,apply:(v:any)=>void,themes:string[],report:(json:boolean,privacy:boolean)=>void,size:(n:number)=>string,initialTab?:'general'|'trust',onReplayWelcome?:()=>void,onUndo?:(key?:string)=>void,busy:string}=$props()
 let compact=$state(document.documentElement.classList.contains('compact-lists'))
 function toggleDensity(){
  compact=!compact
  document.documentElement.classList.toggle('compact-lists',compact)
  try{localStorage.setItem('cleanup-studio-compact',compact?'1':'0')}catch{}
 }
 let tab=$state<'general'|'trust'>('general')
 $effect(()=>{tab=initialTab})
 $effect(()=>{if(prefs.privacy)redact=true})
 let s=$state<Settings>(),message=$state(''),path=$state(''),index=$state(-1),kind=$state('Directory'),redact=$state(true)
 type BackupPreview={token:string,privacyExport:boolean,diff:{field:string,before:string,after:string}[]}
 let backupPreview=$state<BackupPreview|null>(null)
 async function exportBackup(){
  busy='settings';message=''
  try{await call('settings.backup.export',{privacy:redact||prefs.privacy});message=t('Completed')}
  catch{message=t('Cancelled or invalid settings')}
  finally{busy=''}
 }
 async function previewBackup(){
  busy='settings';message='';backupPreview=null
  try{backupPreview=await call<BackupPreview>('settings.backup.preview')}
  catch{message=t('Cancelled or invalid settings')}
  finally{busy=''}
 }
 async function applyBackup(){
  if(!backupPreview)return
  busy='settings';message=''
  try{const next=await call('settings.backup.apply',{token:backupPreview.token});apply(next);backupPreview=null;message=t('Completed')}
  catch{message=t('Cancelled or invalid settings')}
  finally{busy=''}
 }
 let pendingSave=false
 const kindLabel=(value:string)=>value==='Directory'?t('Folder'):value==='File'?t('File'):t('Mask')
 const themeSwatches:Record<string,{bg:string,side:string,card:string,accent:string}>={
  System:{bg:'linear-gradient(135deg,#0b0f17 50%,#f3f6fb 50%)',side:'#161c28',card:'#232d40',accent:'#5de4c7'},
  Light:{bg:'#f3f6fb',side:'#e8eef6',card:'#ffffff',accent:'#007d68'},
  Dark:{bg:'#0b0f17',side:'#121824',card:'#182030',accent:'#5de4c7'},
  Midnight:{bg:'#0a0d22',side:'#131736',card:'#1d234d',accent:'#b9a4ff'},
  Graphite:{bg:'#141518',side:'#1e2024',card:'#282b30',accent:'#9fd2ff'},
  AMOLED:{bg:'#000000',side:'#080a0d',card:'#12161b',accent:'#54f0d4'}
 }
 function saveGeneral(event:Event){
  const fields=event.currentTarget as HTMLFieldSetElement
  if(fields.querySelector(':invalid')){
   message=t('Cancelled or invalid settings')
   return
  }
  queueMicrotask(()=>{
   if(busy){pendingSave=true;return}
   void edit('settings.save')
  })
 }
 function reset(){path='';index=-1;kind='Directory'}
 async function edit(method='settings',params={},files?:File[]){
  if(busy){if(method==='settings.save')pendingSave=true;return}
  busy='hub';message=''
  let ok=false
  try{
   if(method==='settings.save'&&s){
    const {ttl,threshold,accent,tray,profile,time,schedule,hidePhotos}=s
    apply(await call(method,{ttl,threshold,accent,tray,profile,time,schedule,hidePhotos}))
   }else if(method==='preset.import'){
    apply(await call(method))
    s=await call<Settings>('settings')
    reset()
   }else{
    const next=await call<Settings|false>(method,params,files)
    if(!next)return
    if(s){s.watch=next.watch;s.last=next.last;s.rules=next.rules;s.recovery=next.recovery;s.recoveryToken=next.recoveryToken}else s=next
    reset()
   }
   ok=true
   if(method!=='settings')message=t('Saved')
  }catch{
   pendingSave=false
   message=t('Cancelled or invalid settings')
   if(method==='settings.save')s=await call<Settings>('settings').catch(()=>s)
  }finally{
   busy=''
   if(ok&&pendingSave){pendingSave=false;void edit('settings.save')}
  }
 }
 export function drop(files:File[]){if(s&&!s.recovery&&tab==='general')void edit('rules.drop',{},files)}
 export function openTrust(){tab='trust'}
 onMount(()=>{void edit()})
</script>
<div class="heading">
 <h1>{t('Settings')}</h1>
 <div class="tabs segmented" role="group" aria-label={t('Settings')}>
  <button aria-pressed={tab==='general'} class={{ active: tab==='general' }} onclick={()=>tab='general'}><Settings2/>{t('General')}</button>
  <button aria-pressed={tab==='trust'} class={{ active: tab==='trust' }} onclick={()=>tab='trust'}><ShieldCheck/>{t('Security & Transparency')}</button>
 </div>
 {#if s?.portable}<small>{t('Portable')}</small>{/if}
</div>
{#if tab==='trust'}
 <Trust privacy={prefs.privacy} {size} {onUndo} bind:busy/>
{:else}
{#if message}<p role="status">{message}</p>{/if}
{#if s}
<article class="settings-group">
 <strong>{t('Theme')} · {t('Language')}</strong>
 <label class="s-row"><span>{t('Language')}</span><select class="lang-select" value={prefs.choice} onchange={e=>save({lang:e.currentTarget.value})}><option value="auto">{t('Same as Windows')}</option>{#each Object.entries(prefs.languages) as [id,name]}<option value={id}>{name}</option>{/each}</select></label>
 <div class="theme-grid" role="group" aria-label={t('Theme')}>
  {#each themes as theme}
   {const sw=$derived(themeSwatches[theme]??themeSwatches.Dark)}
   <button type="button" data-theme-option={theme} class={['theme-tile', { active: prefs.theme===theme }]} aria-pressed={prefs.theme===theme} onclick={()=>save({theme})}>
    <span class="theme-mini" style:background={sw.bg} aria-hidden="true">
     <i class="tm-side" style:background={sw.side}></i>
     <i class="tm-body">
      <b class="tm-card" style:background={sw.card}></b>
      <b class="tm-pill" style:background={sw.accent}></b>
     </i>
    </span>
    <span class="theme-label">{t(theme)}</span>
   </button>
  {/each}
 </div>
 <label class="s-row"><span>{t('Compact lists')}</span><input type="checkbox" role="switch" aria-checked={compact} class="switch" checked={compact} onchange={toggleDensity}/></label>
 <div class="s-row"><span>{t('Show welcome guide')}</span><button type="button" disabled={!!busy} onclick={onReplayWelcome}>{t('Show welcome guide')}</button></div>
 <label class="s-row"><span>{t('Privacy Mode')}</span><input type="checkbox" role="switch" aria-checked={prefs.privacy} class="switch" data-privacy checked={prefs.privacy} disabled={!!busy} onchange={()=>{reset();save({privacy:!prefs.privacy})}}/></label>
</article>
<article class="settings-group">
 <fieldset disabled={!!busy} onchange={saveGeneral}>
 <strong>{t('General')}</strong>
 <label class="s-row"><span>{t('Disable photo previews')}</span><input type="checkbox" role="switch" aria-checked={s.hidePhotos} class="switch" bind:checked={s.hidePhotos}/></label>
 <label class="s-row"><span>{t('Windows accent')}</span><input type="checkbox" role="switch" aria-checked={s.accent} class="switch" bind:checked={s.accent}/></label>
 <label class="s-row"><span>{t('Minimize to tray')}</span><input type="checkbox" role="switch" aria-checked={s.tray} class="switch" bind:checked={s.tray}/></label>
 <label class="s-row"><span>{t('Low disk warning (%)')}</span><input class="field num-field" type="number" required min="1" max="90" bind:value={s.threshold}/></label>
 <label class="s-row"><span>{t('Quarantine (days)')}</span><input class="field num-field" type="number" required min="0" max="365" bind:value={s.ttl}/></label>
 <div class="s-row">
  <span>{t('Automatic cleanup')}</span>
  <div class="inline-controls">
   <select aria-label={t('Automatic cleanup')} bind:value={s.schedule}><option value="Off">{t('Off')}</option><option value="Daily">{t('Daily')}</option><option value="Weekly">{t('Mondays')}</option></select>
   <select aria-label={t('Profile')} disabled={s.schedule==="Off"} bind:value={s.profile}>{#each [['Basic','Basic'],['GamerMedia','Gaming and media'],['Developer','Developer'],['All','All safe']] as [value,label]}<option value={value}>{t(label)}</option>{/each}</select>
   <input class="field time-field" aria-label={t('Daily')} type="time" disabled={s.schedule==="Off"} bind:value={s.time}/>
  </div>
 </div>
 </fieldset>
</article>
<article class="settings-group">
 <div class="s-row no-border">
  <div>
   <strong>{t('Space Watch')} · {s.watch==='Enabled'?t('Enabled'):s.watch==='Disabled'?t('Disabled'):s.watch==='Off'?t('Off'):t('Unavailable')}</strong>
   <p>{s.last?t('Last sample (30 days)')+' · '+new Intl.DateTimeFormat(prefs.lang,{dateStyle:'short',timeStyle:'short'}).format(new Date(s.last)):t('No snapshot yet')}</p>
  </div>
  <div class="inline-controls">
   <label class="watch-toggle"><input type="checkbox" class="switch" role="switch" aria-checked={s.watch==='Enabled'} checked={s.watch==='Enabled'} disabled={!!busy||s.watch==='Unavailable'||s.watch==='Disabled'} onclick={e=>{e.preventDefault();void edit(s?.watch==='Off'?'watch.enable':'watch.remove')}}/>{t('Daily')} · 09:00</label>
   {#if s.watch==='Enabled'||s.watch==='Disabled'}<button disabled={!!busy} onclick={()=>edit('watch.remove')}>{t('Remove')}</button>{/if}
  </div>
 </div>
</article>
<article class="settings-group">
 <div class="s-row no-border">
  <strong><Settings2/>{t('Presets')}</strong>
  <div class="presets">
   <button disabled={!!busy||s.recovery} onclick={()=>edit('preset.export')}>{t('Export preset')}</button>
   <button disabled={!!busy||s.recovery} onclick={()=>edit('preset.import')}>{t('Import preset')}</button>
  </div>
 </div>
 <div class="s-row" data-settings-backup>
  <strong>{t('Settings backup')}</strong>
  <div class="inline-controls">
   <button data-backup-export disabled={!!busy||s.recovery} onclick={exportBackup}>{t('Export settings (JSON)')}</button>
   <button data-backup-import disabled={!!busy||s.recovery} onclick={previewBackup}>{t('Import settings')}</button>
  </div>
 </div>
 {#if backupPreview}
  <div class="s-row" role="status" data-backup-diff style="flex-direction:column;align-items:stretch;gap:6px">
   {#each backupPreview.diff as row}
    <div class="s-row no-border" style="padding:2px 0"><b>{row.field}</b><span>{row.before} → {row.after}</span></div>
   {:else}
    <p>{t('No changes')}</p>
   {/each}
   {#if backupPreview.diff.length}
    <div class="inline-controls"><button class="primary" data-backup-apply disabled={!!busy} onclick={applyBackup}>{t('Apply backup')}</button><button disabled={!!busy} onclick={()=>backupPreview=null}>{t('Cancel')}</button></div>
   {/if}
  </div>
 {/if}
</article>
{#if !prefs.privacy}<article class="settings-group"><Environment bind:busy/></article>{/if}
<article class="settings-group">
 <strong><FileOutput/>{t('Export report')}</strong>
 <label class="s-row"><span>{t('Export with Privacy Mode')}</span><input type="checkbox" role="switch" aria-checked={redact||prefs.privacy} class="switch" checked={redact||prefs.privacy} disabled={prefs.privacy||!!busy} onchange={()=>redact=!redact}/></label>
 {#if !redact&&!prefs.privacy}<p class="warn-note" role="status">{t('This report can include file paths and app names.')}</p>{/if}
 <div role="group" class="report-buttons" aria-label={t('Export report')}>
  <button disabled={!!busy} onclick={()=>report(false,redact||prefs.privacy)}>HTML ↗</button>
  <button disabled={!!busy} onclick={()=>report(true,redact||prefs.privacy)}>JSON ↗</button>
 </div>
</article>
<article class="settings-group rules"><strong><FolderLock/>{t('Exclusions')}</strong>
{#if s.recovery}<p>{t('Recovery required')}</p>
 <div class="inline-controls"><button disabled={!!busy} onclick={()=>edit('rules.recover',{token:s?.recoveryToken})}>{t('Repair storage')}</button><button disabled={!!busy} onclick={()=>edit('rules.reset',{token:s?.recoveryToken})}>{t('Reset rules')}</button></div>
{:else}
 <p>{t('Drop files or folders here')}</p>
 <div class="rule-editor">
  <input class="field path-field" aria-label={t('Path or mask')} type={prefs.privacy?'password':'text'} placeholder={t('Path or mask')} bind:value={path}/>
  <select aria-label={t('Type')} bind:value={kind}><option value="Directory">{t('Folder')}</option><option value="File">{t('File')}</option><option value="Mask">{t('Mask')}</option></select>
  <button class="primary" disabled={!path||!!busy} onclick={()=>edit('rules.edit',{path,index,kind})}><Plus/>{index<0?t('Add'):t('Save')}</button>
  <button onclick={reset} aria-label={t("Reset")}><X/></button>
 </div>
 {#each s.rules as r,i}<div class="rule-row"><button onclick={()=>{index=i;path=prefs.privacy?'':r.path;kind=r.kind}}>{kindLabel(r.kind)} · {prefs.privacy?t('Hidden path'):r.path} <Pencil/></button><button disabled={!!busy} onclick={()=>edit('rules.edit',{index:i,path:'',kind:'remove'})}><Trash2/>{t('Remove')}</button></div>{/each}
{/if}</article>
{/if}
{/if}
<style>
 .tabs{display:inline-flex;flex-wrap:wrap}
 .settings-group{display:flex;flex-direction:column;gap:0;padding:14px 22px;margin-bottom:12px}
 .settings-group>strong{margin-bottom:6px;font-size:14px;color:var(--muted);font-weight:600}
 .s-row{display:flex;align-items:center;justify-content:space-between;gap:12px 16px;padding:10px 0;min-height:46px;border-top:1px solid var(--hairline);flex-wrap:wrap;cursor:pointer}
 .s-row.no-border{border-top:0;padding:2px 0;cursor:default}
 .s-row span{font-size:14px;color:var(--ink)}
 .s-row select{min-width:160px;max-width:100%}
 .inline-controls{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-left:auto}
 .num-field{width:96px}
 .time-field{width:112px}
 fieldset{margin:0;padding:0;border:0;min-width:0}
 input:invalid{outline:2px solid #e58268}
 .presets{display:flex;gap:8px;flex-wrap:wrap;margin-left:auto}
 .presets button{height:42px;padding:8px 18px;border:0;background:var(--surface-recessed);justify-content:center}
 .presets button:hover:not(:disabled){background:var(--hover)}
 .watch-toggle{cursor:pointer}
 .warn-note{margin:4px 0 8px;font-size:13px}
 .report-buttons{display:flex;gap:8px;flex-wrap:wrap;justify-content:flex-end;padding-top:8px;border-top:1px solid var(--hairline)}
 .report-buttons button{border:0;background:var(--surface-recessed);color:var(--ink);padding:8px 15px;white-space:nowrap}
 .report-buttons button:hover:not(:disabled){background:var(--tint);color:var(--mint)}
 .rules>p{margin:0 0 10px}
 .rule-editor{display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding-bottom:8px}
 .path-field{flex:1 1 220px;width:auto}
 .rule-row{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:8px 0;border-top:1px solid var(--hairline);flex-wrap:wrap}
 .rule-row button{max-width:100%;text-align:left;overflow-wrap:anywhere}
 .theme-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(108px,1fr));gap:10px;padding:6px 0 12px}
 .theme-tile{display:flex;flex-direction:column;align-items:stretch;gap:7px;padding:8px;border-radius:13px;background:var(--surface-recessed);border:1px solid var(--hairline);text-align:center}
 .theme-tile:hover:not(:disabled){background:var(--hover)}
 .theme-tile.active{border-color:var(--mint);box-shadow:0 0 0 2px color-mix(in srgb,var(--mint) 24%,transparent)}
 .theme-mini{display:grid;grid-template-columns:22px 1fr;gap:5px;height:46px;padding:5px;border-radius:8px;border:1px solid var(--hairline);overflow:hidden}
 .tm-side{display:block;border-radius:4px}
 .tm-body{display:flex;flex-direction:column;gap:4px}
 .tm-card{display:block;flex:1;border-radius:4px}
 .tm-pill{display:block;height:7px;width:54%;border-radius:99px}
 .theme-label{font-size:12px;font-weight:600;color:var(--ink)}
</style>
