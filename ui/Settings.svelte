<script lang="ts">
 import {FileOutput,FolderLock,Check,Pencil,Plus,X,Trash2,ShieldCheck,Settings2} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call} from './rpc'
 import Trust from './Trust.svelte'
 type Settings={ttl:number,threshold:number,accent:boolean,tray:boolean,profile:string,time:string,schedule:string,portable:boolean,recovery:boolean,rules:{path:string,kind:string}[]}
 let {prefs,t,save,apply,themes,report,size,initialTab='general',busy=$bindable()}:{prefs:{lang:string,theme:string,privacy:boolean},t:(a:string,b:string)=>string,save:(v:{lang?:string,theme?:string,privacy?:boolean})=>void,apply:(v:any)=>void,themes:string[],report:(json:boolean,privacy:boolean)=>void,size:(n:number)=>string,initialTab?:'general'|'trust',busy:string}=$props()
 let tab=$state<'general'|'trust'>('general')
 $effect(()=>{tab=initialTab})
 let s=$state<Settings>(),message=$state(''),path=$state(''),index=$state(-1),kind=$state('Directory'),redact=$state(true)
 function reset(){path='';index=-1;kind='Directory'}
 async function edit(method='settings',params={},files?:File[]){
  if(busy)return
  busy='hub';message=''
  try{
   if(method==='settings.save'&&s){
    const {ttl,threshold,accent,tray,profile,time,schedule}=s
    apply(await call(method,{ttl,threshold,accent,tray,profile,time,schedule}))
   }else{
    const next=await call<Settings>(method,params,files)
    if(s)s.rules=next.rules;else s=next
    reset()
   }
   if(method!=='settings')message=t('Saved','Сохранено')
  }catch{message=t('Cancelled or invalid settings','Отменено или некорректные параметры')}finally{busy=''}
 }
 export function drop(files:File[]){if(s&&!s.recovery&&tab==='general')void edit('rules.drop',{},files)}
 export function openTrust(){tab='trust'}
 onMount(()=>{void edit()})
</script>
<div class="heading">
 <h1>{t('Settings','Настройки')}</h1>
 <div class="tabs">
  <button class:active={tab==='general'} onclick={()=>tab='general'}><Settings2/>{t('General','Общие')}</button>
  <button class:active={tab==='trust'} onclick={()=>tab='trust'}><ShieldCheck/>{t('Security & Transparency','Безопасность и прозрачность')}</button>
 </div>
 {#if s?.portable}<small>Portable</small>{/if}
</div>
{#if tab==='trust'}
 <Trust ru={prefs.lang==='ru'} privacy={prefs.privacy} {size} bind:busy/>
{:else}
{#if message}<p role="status">{message}</p>{/if}
{#if s}
<article>
 <label>{t('Language','Язык')}<select value={prefs.lang} onchange={e=>save({lang:e.currentTarget.value})}><option value="ru">RU</option><option value="en">EN</option></select></label>
 <label>{t('Theme','Тема')}<select value={prefs.theme} onchange={e=>save({theme:e.currentTarget.value})}>{#each themes as theme}<option>{theme}</option>{/each}</select></label>
 <label><input type="checkbox" role="switch" class="switch" checked={prefs.privacy} onchange={()=>{reset();save({privacy:!prefs.privacy})}}/>Privacy Mode</label>
 <label><input type="checkbox" role="switch" class="switch" bind:checked={s.accent}/>{t('Windows accent','Системный акцент Windows')}</label>
 <label><input type="checkbox" role="switch" class="switch" bind:checked={s.tray}/>{t('Minimize to tray','Сворачивать в трей')}</label>
 <label>{t('Low disk warning (%)','Мало места (%)')}<input class="field" type="number" min="1" max="90" bind:value={s.threshold}/></label>
 <label>{t('Quarantine (days)','Карантин (дней)')}<input class="field" type="number" min="0" max="365" bind:value={s.ttl}/></label>
 <label>{t('Automatic cleanup','Автоочистка')}<select bind:value={s.schedule}><option value="Off">{t('Off','Выкл.')}</option><option value="Daily">{t('Daily','Ежедневно')}</option><option value="Weekly">{t('Mondays','По понедельникам')}</option></select></label>
 <label><select bind:value={s.profile}>{#each ['Basic','GamerMedia','Developer','All'] as p}<option>{p}</option>{/each}</select><input class="field" type="time" bind:value={s.time}/></label>
 <button class="primary" disabled={!!busy} onclick={()=>edit('settings.save')}><Check/>{t('Apply','Применить')}</button>
</article>
<article><strong><FileOutput/>{t('Export report','Экспорт отчёта')}</strong>
 <label><input type="checkbox" role="switch" class="switch" checked={redact||prefs.privacy} disabled={prefs.privacy} onchange={()=>redact=!redact}/>{t('Export with Privacy Mode','Экспорт с Privacy Mode')}</label>
 <label><button onclick={()=>report(false,redact)}>HTML ↗</button><button onclick={()=>report(true,redact)}>JSON ↗</button></label>
</article>
<article><strong><FolderLock/>{t('Exclusions','Исключения')}</strong>
{#if s.recovery}<p>{t('Recovery required','Требуется восстановление')}</p>
{:else}
 <p>{t('Drop files or folders here','Перетащите сюда файлы или папки')}</p>
 <label><input class="field" type={prefs.privacy?'password':'text'} placeholder={t('Path or mask','Путь или маска')} bind:value={path}/><select bind:value={kind}><option value="Directory">{t('Folder','Папка')}</option><option value="File">{t('File','Файл')}</option><option value="Mask">{t('Mask','Маска')}</option></select></label>
 <label><button disabled={!path||!!busy} onclick={()=>edit('rules.edit',{path,index,kind})}><Plus/>{index<0?t('Add','Добавить'):t('Save','Сохранить')}</button><button onclick={reset} aria-label={t("Reset","Сбросить")}><X/></button></label>
 {#each s.rules as r,i}<div><button onclick={()=>{index=i;path=prefs.privacy?'':r.path;kind=r.kind}}>{r.kind} · {prefs.privacy?'[hidden path]':r.path} <Pencil/></button><button disabled={!!busy} onclick={()=>edit('rules.edit',{index:i,path:'',kind:'remove'})}><Trash2/>{t('Remove','Убрать')}</button></div>{/each}
{/if}</article>
{/if}
{/if}
<style>
 .tabs{display:flex;gap:6px;flex-wrap:wrap}
 article{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));align-items:center;gap:18px;margin-bottom:16px}
 div:not(.heading):not(.tabs){grid-column:1/-1;display:flex;justify-content:space-between;overflow-wrap:anywhere}
 input.field{width:120px;margin-left:auto}input.field:not([type]){flex:1}
 label{min-width:0;min-height:42px}
 @media(max-width:940px){article{grid-template-columns:minmax(0,1fr)}}
</style>