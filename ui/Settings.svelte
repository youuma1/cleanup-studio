<script lang="ts">
 import {FileOutput,FolderLock,Check,Pencil,Plus,X,Trash2,ShieldCheck,Settings2} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call} from './rpc'
 import Trust from './Trust.svelte'
 type Settings={hidePhotos:boolean,watch:string,last:string|null,ttl:number,threshold:number,accent:boolean,tray:boolean,profile:string,time:string,schedule:string,portable:boolean,recovery:boolean,recoveryToken?:string|null,rules:{path:string,kind:string}[]}
 let {prefs,t,save,apply,themes,report,size,initialTab='general',busy=$bindable()}:{prefs:{choice:string,languages:Record<string,string>,lang:string,theme:string,privacy:boolean},t:(a:string)=>string,save:(v:{lang?:string,theme?:string,privacy?:boolean})=>void,apply:(v:any)=>void,themes:string[],report:(json:boolean,privacy:boolean)=>void,size:(n:number)=>string,initialTab?:'general'|'trust',busy:string}=$props()
 let tab=$state<'general'|'trust'>('general')
 $effect(()=>{tab=initialTab})
 $effect(()=>{if(prefs.privacy)redact=true})
 let s=$state<Settings>(),message=$state(''),path=$state(''),index=$state(-1),kind=$state('Directory'),redact=$state(true)
 const kindLabel=(value:string)=>value==='Directory'?t('Folder'):value==='File'?t('File'):t('Mask')
 function reset(){path='';index=-1;kind='Directory'}
 async function edit(method='settings',params={},files?:File[]){
  if(busy)return
  busy='hub';message=''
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
   if(method!=='settings')message=t('Saved')
  }catch{message=t('Cancelled or invalid settings')}finally{busy=''}
 }
 export function drop(files:File[]){if(s&&!s.recovery&&tab==='general')void edit('rules.drop',{},files)}
 export function openTrust(){tab='trust'}
 onMount(()=>{void edit()})
</script>
<div class="heading">
 <h1>{t('Settings')}</h1>
 <div class="tabs segmented">
  <button class={{ active: tab==='general' }} onclick={()=>tab='general'}><Settings2/>{t('General')}</button>
  <button class={{ active: tab==='trust' }} onclick={()=>tab='trust'}><ShieldCheck/>{t('Security & Transparency')}</button>
 </div>
 {#if s?.portable}<small>{t('Portable')}</small>{/if}
</div>
{#if tab==='trust'}
 <Trust privacy={prefs.privacy} {size} bind:busy/>
{:else}
{#if message}<p role="status">{message}</p>{/if}
{#if s}
<article>
 <strong>{t('Saved immediately')}</strong>
 <label>{t('Language')}<select class="lang-select" value={prefs.choice} onchange={e=>save({lang:e.currentTarget.value})}><option value="auto">{t('Same as Windows')}</option>{#each Object.entries(prefs.languages) as [id,name]}<option value={id}>{name}</option>{/each}</select></label>
 <label>{t('Theme')}<select class="theme-select" value={prefs.theme} onchange={e=>save({theme:e.currentTarget.value})}>{#each themes as theme}<option value={theme}>{t(theme)}</option>{/each}</select></label>
 <label><input type="checkbox" role="switch" class="switch" data-privacy checked={prefs.privacy} disabled={!!busy} onchange={()=>{reset();save({privacy:!prefs.privacy})}}/>{t('Privacy Mode')}</label>
</article>
<article>
 <strong>{t('Save with Apply')}</strong>
 <label><input type="checkbox" role="switch" class="switch" bind:checked={s.hidePhotos}/>{t('Disable photo previews')}</label>
 <label><input type="checkbox" role="switch" class="switch" bind:checked={s.accent}/>{t('Windows accent')}</label>
 <label><input type="checkbox" role="switch" class="switch" bind:checked={s.tray}/>{t('Minimize to tray')}</label>
 <label>{t('Low disk warning (%)')}<input class="field" type="number" min="1" max="90" bind:value={s.threshold}/></label>
 <label>{t('Quarantine (days)')}<input class="field" type="number" min="0" max="365" bind:value={s.ttl}/></label>
 <label>{t('Automatic cleanup')}<select bind:value={s.schedule}><option value="Off">{t('Off')}</option><option value="Daily">{t('Daily')}</option><option value="Weekly">{t('Mondays')}</option></select></label>
 <label><select disabled={s.schedule==="Off"} bind:value={s.profile}>{#each [['Basic','Basic'],['GamerMedia','Gaming and media'],['Developer','Developer'],['All','All safe']] as [value,label]}<option value={value}>{t(label)}</option>{/each}</select><input class="field" type="time" disabled={s.schedule==="Off"} bind:value={s.time}/></label>
 <button class="primary" disabled={!!busy} onclick={()=>edit('settings.save')}><Check/>{t('Apply')}</button>
</article>
<article>
 <strong>{t('Space Watch')} · {s.watch==='Enabled'?t('Enabled'):s.watch==='Disabled'?t('Disabled'):s.watch==='Off'?t('Off'):t('Unavailable')}</strong>
 <p>{s.last?t('Last sample (30 days)')+' · '+new Intl.DateTimeFormat(prefs.lang,{dateStyle:'short',timeStyle:'short'}).format(new Date(s.last)):t('No snapshot yet')}</p>
 <label class="watch-toggle"><input type="checkbox" class="switch" role="switch" checked={s.watch==='Enabled'} disabled={!!busy||s.watch==='Unavailable'||s.watch==='Disabled'} onclick={e=>{e.preventDefault();void edit(s?.watch==='Off'?'watch.enable':'watch.remove')}}/>{t('Daily')} · 09:00</label>
 {#if s.watch==='Enabled'||s.watch==='Disabled'}<button disabled={!!busy} onclick={()=>edit('watch.remove')}>{t('Remove')}</button>{/if}
</article>
<article><strong><Settings2/>{t('Presets')}</strong>
 <div class="presets">
 <button disabled={!!busy||s.recovery} onclick={()=>edit('preset.export')}>{t('Export preset')}</button>
 <button disabled={!!busy||s.recovery} onclick={()=>edit('preset.import')}>{t('Import preset')}</button>
 </div>
</article>
<article><strong><FileOutput/>{t('Export report')}</strong>
 <label><input type="checkbox" role="switch" class="switch" checked={redact||prefs.privacy} disabled={prefs.privacy||!!busy} onchange={()=>redact=!redact}/>{t('Export with Privacy Mode')}</label>
 {#if !redact&&!prefs.privacy}<p role="status">{t('This report can include file paths and app names.')}</p>{/if}
 <div role="group" class="report-buttons" aria-label={t('Export report')}>
  <button disabled={!!busy} onclick={()=>report(false,redact||prefs.privacy)}>HTML ↗</button>
  <button disabled={!!busy} onclick={()=>report(true,redact||prefs.privacy)}>JSON ↗</button>
 </div>
</article>
<article class="rules"><strong><FolderLock/>{t('Exclusions')}</strong>
{#if s.recovery}<p>{t('Recovery required')}</p>
 <div class="bar"><button disabled={!!busy} onclick={()=>edit('rules.recover',{token:s?.recoveryToken})}>{t('Repair storage')}</button><button disabled={!!busy} onclick={()=>edit('rules.reset',{token:s?.recoveryToken})}>{t('Reset rules')}</button></div>
{:else}
 <p>{t('Drop files or folders here')}</p>
 <label><input class="field" type={prefs.privacy?'password':'text'} placeholder={t('Path or mask')} bind:value={path}/><select bind:value={kind}><option value="Directory">{t('Folder')}</option><option value="File">{t('File')}</option><option value="Mask">{t('Mask')}</option></select></label>
 <label><button disabled={!path||!!busy} onclick={()=>edit('rules.edit',{path,index,kind})}><Plus/>{index<0?t('Add'):t('Save')}</button><button onclick={reset} aria-label={t("Reset")}><X/></button></label>
 {#each s.rules as r,i}<div><button onclick={()=>{index=i;path=prefs.privacy?'':r.path;kind=r.kind}}>{kindLabel(r.kind)} · {prefs.privacy?t('Hidden path'):r.path} <Pencil/></button><button disabled={!!busy} onclick={()=>edit('rules.edit',{index:i,path:'',kind:'remove'})}><Trash2/>{t('Remove')}</button></div>{/each}
{/if}</article>
{/if}
{/if}
<style>
 article select{max-width:100%}
 article>label{align-content:center}
 article>label>select{margin-left:auto;min-width:140px}
 article>label:has(>input.field[type=time])>select{margin-left:0}
 article>button.primary{justify-self:end;width:auto;min-width:136px;padding:10px 26px}
 article>strong,.rules>p,.rules>label{grid-column:1/-1}
 .rules>label{padding:5px 0;flex-wrap:wrap}
 .rules label input.field{flex:1 1 220px;width:auto}
 .rules>div{align-items:center;gap:12px;padding:8px 0;border-top:1px solid var(--hairline);flex-wrap:wrap}
 .rules button{max-width:100%;text-align:left;overflow-wrap:anywhere}

 .presets{grid-column:1/-1;display:flex;gap:10px;flex-wrap:wrap}
 .presets button{height:42px;padding:8px 18px;border:0;background:var(--surface-recessed);justify-content:center}
 .presets button:hover:not(:disabled){background:var(--hover)}
 .watch-toggle{justify-self:end}
 .report-buttons{display:flex;gap:8px;flex-wrap:wrap;justify-content:flex-end}
 .report-buttons button{border:0;background:var(--surface-recessed);color:var(--ink);padding:9px 15px;white-space:nowrap}
 .report-buttons button:hover:not(:disabled){background:var(--tint);color:var(--mint)}
 .tabs{display:inline-flex;flex-wrap:wrap}
 article{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));align-items:center;gap:14px 24px;margin-bottom:14px}
 div:not(.heading):not(.tabs):not(.presets):not(.report-buttons){grid-column:1/-1;display:flex;justify-content:space-between;overflow-wrap:anywhere}
 input.field{width:120px;margin-left:auto}input.field:not([type]){flex:1}
 label{min-width:0;min-height:42px;border:0;padding:6px 0;flex-wrap:wrap}
 @media(max-width:940px){article{grid-template-columns:minmax(0,1fr)}}
</style>
