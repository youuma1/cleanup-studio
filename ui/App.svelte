<script lang="ts">
 import {renderCard} from './card'
 import {onMount,tick} from 'svelte'
 import Undo from './Undo.svelte'
 import Share from './Share.svelte'
 import AiRadar from './AiRadar.svelte'
 import Sweeper from './Sweeper.svelte'
 import ForecastCard from './ForecastCard.svelte'
 let viewport=$state(window.innerWidth),manual=$state<boolean>(),settingsTab=$state<'general'|'trust'>('general')
 let compact=$derived(manual??viewport<1100)
 import {History,PanelLeft,Search,LayoutDashboard,Brush,Copy,CodeXml,LockOpen,PanelsTopLeft,Rocket,SlidersHorizontal,Gamepad2,Settings2,EyeOff,Eye,Sun,Moon,Cpu,MemoryStick,ScanLine,HardDrive,CheckCircle2,ShieldCheck,ArrowRight,RefreshCw,BrainCircuit,X} from '@lucide/svelte'
 import Library from './Library.svelte'
 import Settings from './Settings.svelte'
 import {labelsFor} from './labels'
 const themes=['System','Light','Dark','Midnight','Graphite','AMOLED']
 let settings:ReturnType<typeof Settings>|undefined=$state(), explorer:ReturnType<typeof Space>|undefined=$state(),hub:ReturnType<typeof Hub>|undefined=$state()
 let dialog=$state<HTMLDialogElement>(null!), search=$state<HTMLInputElement>(null!)
 let query=$state(''), cursor=$state(0), revision=$state(0),notice=$state(''),finding=$state(false)
 let timer:number
 function toast(text:string){notice=text;clearTimeout(timer);timer=window.setTimeout(()=>notice='',3000)}
 async function report(json=false,privacy=true){
  try{if(await call<boolean>('report',{json,privacy}))toast(t('Report saved','Отчёт сохранён'))}catch{toast(t('Cannot save report. Choose a new file.','Не удалось сохранить. Выберите новое имя файла.'))}
 }
 function summary(r:Result){return (r.quarantined?t('Quarantined · space not freed ','В карантине · место не освобождено '):t('Deleted ','Удалено '))+size(r.bytes)+t(' in ',' за ')+r.seconds.toFixed(1)+t(' s',' с')}
 function share(r:Result){call('share',{text:summary(r)+' · '+r.outcome+' · '+t('Errors','Ошибки')+' '+r.failed}).then(()=>toast(t('Copied','Скопировано')),()=>toast(t('Copy failed','Ошибка копирования')))}
 function rank(s:string){
  let pos=-1,score=0
  for(const c of query.trim().toLowerCase()){
   const next=s.toLowerCase().indexOf(c,pos+1)
   if(next<0)return Infinity
   score+=next-pos-1;pos=next
  }
  return score
 }
 const commands=$derived.by(()=>{
  const names:Record<string,string>={home:t('Dashboard','Обзор'),scan:t('Smart Scan','Умный поиск')+' · Smart Scan',cleanup:t('Cleanup profiles','Профили очистки'),sweeper:t('Smart Downloads Sweeper','Умные загрузки'),disk:t('Disk Space','Диск'),ai:'AI Radar · '+t('AI & ML Models','ИИ-модели и кэши'),dup:t('Duplicates','Дубликаты'),dev:t('Developer','Разработка'),unlock:'Unlocker',undo:t('Undo Center','Центр отката'),games:t('Games','Игры'),apps:t('Apps','Программы'),startup:t('Startup','Автозагрузка'),tweaks:t('Tweaks','Твики'),storage:t('System reserves','Системные резервы'),vault:t('Quarantine','Карантин'),settings:t('Settings','Настройки'),trust:t('Security & Transparency','Безопасность и прозрачность'),report:t('Export report','Экспорт отчёта')+' · HTML',json:t('Export report','Экспорт отчёта')+' · JSON',language:t('Language','Язык')+' · EN / RU',privacy:t('Privacy Mode','Приватность · Privacy Mode'),taskmgr:t('Task Manager','Диспетчер задач'),msinfo32:t('System Information','Сведения о системе'),resmon:t('Resource Monitor','Монитор ресурсов')}
  for(const key of themes)names['theme/'+key]=t('Theme','Тема')+' · '+key
  const labels=labelsFor(t)
  for(const key of prefs?.tweaks??[])names['item/'+key]=labels.tweaks+' · '+labels[key]
  for(const key of ['appx','winget','pins','history','left'])names['tab/'+key]=(key==='appx'?'AppX':key==='left'?names.apps:'WinGet')+' · '+labels[key]
  return Object.entries(names).map(([id,name])=>({id,name,score:rank(name+' '+id)})).filter(x=>isFinite(x.score)).sort((a,b)=>a.score-b.score)
 })
 async function choose(id:string){
  dialog.close()
  if(!prefs||busy||!id)return
  const [key,value]=id.split('/')
  if(key==='theme')return save({theme:value})
  if(key==='language')return save({lang:t('ru','en')})
  if(key==='privacy')return save({privacy:!prefs.privacy})
  if(key==='report'||key==='json')return report(key==='json')
  if(['taskmgr','msinfo32','resmon'].includes(key))return call('utility',{name:key}).catch(()=>toast(t('Unavailable','Недоступно')))
  if(key==='scan'){space='';home=true;return run()}
  if(key==='trust'){settingsTab='trust';space='settings';await tick();settings?.openTrust();return}
  if(key==='settings'){settingsTab='general';space='settings';return}
  if(key==='home'||key==='cleanup'){space='';home=key==='home';return}
  if(key==='item'||key==='tab'){
    space=key==='item'||value==='appx'?'tweaks':'apps'
    await tick();hub?.jump(key,value);return
  }
  space=key
 }
 async function palette(find=false){
  if(!prefs||prefs.probe||busy)return
  query='';cursor=0;finding=find
  if(!dialog.open)dialog.showModal()
  await tick();search.focus()
 }
 function hotkey(e:KeyboardEvent){
  const k=e.code
  if(e.ctrlKey&&k==='KeyK'){e.preventDefault();void palette();return}
  if(dialog?.open){
   if(k==='Enter'){
    e.preventDefault()
    if(finding){dialog.close();(window as any).find(query,false,false,true)}
    else void choose(commands[cursor]?.id)
   }else if(!finding&&commands.length&&['ArrowUp','ArrowDown'].includes(k)){
    e.preventDefault();cursor=(cursor+(k==='ArrowUp'?-1:1)+commands.length)%commands.length
    void tick().then(()=>dialog.querySelector('.active')?.scrollIntoView({block:'nearest'}))
   }
   return
  }
  if(e.ctrlKey&&k==='KeyF'){
   e.preventDefault()
   const field=document.querySelector<HTMLInputElement>('section input[type=search],section input[type=password]')
   if(field){field.focus();field.select()}else void palette(true)
  }else if(k==='F5'){
   e.preventDefault()
   if(!busy&&!prefs?.probe){if(explorer)explorer.scan();else if(space)revision++;else void run()}
  }else if(e.altKey&&k==='ArrowLeft'){e.preventDefault();if(!busy)explorer?.back()}
 }
 import Tools from './Tools.svelte'
 let count=$state(0),profile=$state(0),group=$state(-1)
 type Meter={files:number,bytes:number,totalFiles?:number,totalBytes?:number,item?:string,action?:string}
 let meter=$state<Meter>({files:0,bytes:0})
 function theme(e:Event){if(prefs)apply({...prefs,dark:(e as CustomEvent).detail})}
 async function badge(){if(!prefs?.probe)try{count=(await call<unknown[]>('vault')).length}catch{}}
 function items(n:number){
  const form=new Intl.PluralRules(prefs?.lang).select(n)
  return n+' '+t(n===1?'item':'items',form==='one'?'объект':form==='few'?'объекта':'объектов')
 }
 import Hub from './Hub.svelte'
 import Space from './Space.svelte'
 let space=$state('')
 import {events,call} from './rpc'
 type Prefs={profile:number,dark:boolean,backdrop:boolean,brand:string,privacy:boolean,user:string|null,theme:string,lang:string,probe:boolean,accent:string|null,tweaks:string[]}
 type Disk={name:string,free:number,total:number}
 type Metrics={cpu:number|null,ram:number,total:number,disks:Disk[]}
 let direct=$state(false)
 type Row={direct:boolean,profile:number,group:number,files:string[],id:string,bytes:number,count:number,enabled:boolean,selected:boolean,status:string}
 type Plan={preview:boolean,scanId:string,profile?:number,rows:Row[]}
 type Result={quarantined:boolean,groups:{group:number,bytes:number}[],declined?:boolean,seconds:number,bytes:number,delta:number|null,outcome:string,skipped:number,failed:number}
 let prefs=$state<Prefs>(), metrics=$state<Metrics>(), plan=$state<Plan>(), result=$state<Result>()
 let home=$state(true),saving=$state(false),busy=$state(''),stage=$state(''),error=$state(''),drive=$state(''),dropCount=$state(0)
 let history=$state<number[][]>([[],[]])
 let disk=$derived(metrics?.disks.find(d=>d.name===drive)??metrics?.disks[0])
 let percent=$derived(disk?100*disk.free/disk.total:0)
 let rows=$derived(plan?.rows.filter(r=>(profile===3||r.profile===0||profile===r.profile)&&(group<0||r.group===group))??[])
 let selected=$derived(rows.filter(r=>r.selected))
 let sum=$derived(selected.reduce((n,r)=>n+r.bytes,0))
 const t=(en:string,ru:string)=>prefs?.lang==='ru'?ru:en
 function label(id:string){
   const names:Record<string,string>={
    'bin':t('Recycle Bin','Корзина'),
    'user-temp-files':t('Temporary files','Временные файлы'),
    'user-temp-folders':t('Temporary folders','Временные папки'),
    'windows-thumbnails':t('Thumbnail cache','Кэш миниатюр'),
    'app-crash-dumps':t('Crash dumps','Дампы сбоев')
   }
   const match=/^(?:game|app|media|dev|gpu)-(.+)-(cache|shaders|logs|webcache)$/.exec(id)
   if(match)return match[1].replaceAll('-',' ').toUpperCase()+' · '+(match[2]==='shaders'?t('Shaders','Шейдеры'):match[2]==='logs'?t('Logs','Журналы'):t('Cache','Кэш'))
   if(id==='scan')return t('Scanning','Сканирование')
   return names[id]??id.replace('browser-',t('Browser cache · ','Кэш браузера · ')).replace(/\b[a-z]/g,c=>c.toUpperCase())
 }
 function size(bytes:number){
   const n=Math.min(4,Math.max(0,Math.floor(Math.log10(Math.abs(bytes)||1)/3)))
   return (bytes/1000**n).toLocaleString(prefs?.lang,{maximumFractionDigits:n?2:0})+' '+(prefs?.lang==='ru'?['Б','КБ','МБ','ГБ','ТБ']:['B','KB','MB','GB','TB'])[n]
 }
 function apply(p:Prefs){
   if(prefs && p.privacy!==prefs.privacy){
     plan=undefined; result=undefined; meter={files:0,bytes:0}
     query=''; notice=''; revision++
   }
   prefs=p
   if(p.probe)Object.assign(window,{testCard:()=>renderCard(p.lang==='ru',2e9,1.2,[{group:1,bytes:2e9}],'clean')})
   profile=p.profile
   document.documentElement.lang=p.lang
   document.documentElement.dataset.theme=p.theme==='System'?(p.dark?'Dark':'Light'):p.theme
   const root=document.documentElement
   root.style.removeProperty('--mint')
   if(p.accent)root.style.setProperty('--mint','color-mix(in srgb,'+p.accent+' 38%, '+(p.dark?'white':'black')+')')
   document.documentElement.dataset.mica=String(p.backdrop&&['Dark','Light','System'].includes(p.theme))
 }
 let writes=Promise.resolve()
 function save(change:Partial<Prefs>){
   if(!prefs)return
   return writes=writes.then(()=>persist(change))
 }
 async function persist(change:Partial<Prefs>){
   saving=true
   try{apply(await call<Prefs>('preferences',change))}
   catch{error=t('Could not save settings','Не удалось сохранить настройки')}
   finally{saving=false}
 }
 function sample(e:Event){
   const m:Metrics=(e as CustomEvent).detail
   metrics=m
   if(m)[m.cpu,100*m.ram/m.total].forEach((value,i)=>{
     if(value!==null)history[i]=[...history[i].slice(-59),value]
   })
 }
 function progress(e:Event){stage=(e as CustomEvent).detail}
 $effect(()=>{if(!busy)meter={files:0,bytes:0}})
 onMount(()=>{
   events.addEventListener('changedSinceScan',()=>toast(t('Item changed. Scan again.','Объект изменился. Повторите сканирование.')))
   events.addEventListener('metrics',sample)
   events.addEventListener('stage',progress)
   events.addEventListener('theme',theme)
   events.addEventListener('shortcut',e=>void choose((e as CustomEvent).detail))
   events.addEventListener('meter',e=>meter=(e as CustomEvent).detail)
   call<Prefs>('init').then(async p=>{
     apply(p)
     await tick()
     void call('ready').then(badge)
   })
   return ()=>{events.removeEventListener('metrics',sample);events.removeEventListener('stage',progress)}
 })
 async function run(clean=false){
   if(busy)return
   busy=clean?'clean':'scan'
   error=stage=''
   result=undefined
   dropCount=0
   try{
     if(clean && plan){
       const {planId}=await call<{planId:string}>('cleanup.prepare',{scanId:plan.scanId,direct,ids:selected.map(r=>r.id)})
       const r=await call<Result>('cleanup.execute',{planId})
       if(!r.declined){result=r;plan=undefined;home=false}
     }else{
       plan=undefined
       direct=false;plan=await call<Plan>('cleanup.scan',{profile})
       home=false
     }
   }catch(code){
     plan=undefined
     error=code===-32800?t('Cancelled','Отменено'):t('Operation unavailable. Check exclusions and scan again.','Операция недоступна. Проверьте исключения и повторите поиск.')
   }finally{busy=stage=''}
 }
 async function drop(e:DragEvent){
   e.preventDefault()
   if(space==='settings'){settings?.drop(Array.from(e.dataTransfer?.files??[]));return}
   if(space==='dup'||space==='unlock')return
   try{dropCount=await call<number>('drop',{},Array.from(e.dataTransfer?.files??[]))}
   catch{error=t('Drop 1–32 local files','Перетащите от 1 до 32 локальных файлов')}
 }
 function line(data:number[]){
   return data.map((v,i)=>(i?'L':'M')+(300-5*(data.length-1-i))+' '+(63-.6*v)).join(' ')
 }
</script>

<svelte:window bind:innerWidth={viewport} onkeydown={hotkey} ondragover={e=>e.preventDefault()} ondrop={drop}/>
{#if prefs}
<header class:compact>
 <strong><svg width="30" height="32" viewBox="0 0 30 32" fill="none" stroke="currentColor" stroke-width="3" stroke-linejoin="round"><path d="M2 9 15 2 28 9 15 16Z M2 16 15 23 28 16 M2 23 15 30 28 23"/></svg><span>{prefs.brand}</span><button class="collapse" aria-expanded={!compact} title={t('Sidebar','Боковая панель')} aria-label={t('Sidebar','Боковая панель')} onclick={()=>manual=!compact}><PanelLeft/></button></strong>
 <button class="trigger" title={t('Commands','Команды')} aria-label={t('Commands','Команды')} disabled={!!busy} onclick={()=>palette()}><Search/><span>{t('Commands','Команды')}</span> <kbd>Ctrl K</kbd></button>
 <nav>
  <button title={t('Dashboard','Обзор')} aria-label={t('Dashboard','Обзор')} disabled={!!busy} class:active={!space&&home} onclick={()=>{space='';home=true}}><LayoutDashboard/><span>{t('Dashboard','Обзор')}</span></button>
  <button title={t('Cleanup','Очистка')} aria-label={t('Cleanup','Очистка')} disabled={!!busy} class:active={(!space&&!home)||space==='storage'||space==='sweeper'} onclick={()=>{space='';home=false}}><Brush/><span>{t('Cleanup','Очистка')}</span></button>
  <button title={t('Disk Space','Диск')} aria-label={t('Disk Space','Диск')} disabled={!!busy} class:active={space==='disk'} onclick={()=>space='disk'}><HardDrive/><span>{t('Disk Space','Диск')}</span></button>
  <button title={'AI Radar'} aria-label={'AI Radar'} disabled={!!busy||prefs.probe} class:active={space==='ai'} onclick={()=>space='ai'}><BrainCircuit/><span>{'AI Radar'}</span></button>
  <button title={t('Duplicates','Дубликаты')} aria-label={t('Duplicates','Дубликаты')} disabled={!!busy||prefs.probe} class:active={space==='dup'} onclick={()=>space='dup'}><Copy/><span>{t('Duplicates','Дубликаты')}</span></button>
  <button title={t('Dev Space','Проекты')} aria-label={t('Dev Space','Проекты')} disabled={!!busy} class:active={space==='dev'} onclick={()=>space='dev'}><CodeXml/><span>{t('Dev Space','Проекты')}</span></button>
  <button title={'Unlocker'} aria-label={'Unlocker'} disabled={!!busy||prefs.probe} class:active={space==='unlock'} onclick={()=>space='unlock'}><LockOpen/><span>{'Unlocker'}</span></button>
  <button title={t('Apps','Программы')} aria-label={t('Apps','Программы')} disabled={!!busy||prefs.probe} class:active={space==='apps'} onclick={()=>space='apps'}><PanelsTopLeft/><span>{t('Apps','Программы')}</span></button>
  <button title={t('Startup','Автозагрузка')} aria-label={t('Startup','Автозагрузка')} disabled={!!busy||prefs.probe} class:active={space==='startup'} onclick={()=>space='startup'}><Rocket/><span>{t('Startup','Автозагрузка')}</span></button>
  <button title={t('Tweaks','Твики')} aria-label={t('Tweaks','Твики')} disabled={!!busy||prefs.probe} class:active={space==='tweaks'} onclick={()=>space='tweaks'}><SlidersHorizontal/><span>{t('Tweaks','Твики')}</span></button>
  <button title={t('Games','Игры')} aria-label={t('Games','Игры')} disabled={!!busy||prefs.probe} class:active={space==='games'} onclick={()=>space='games'}><Gamepad2/><span>{t('Games','Игры')}</span></button>
  <button title={t('Undo Center','Центр отката')} aria-label={t('Undo Center','Центр отката')} disabled={!!busy||prefs.probe} class:active={space==='undo'} onclick={()=>space='undo'}><History/><span>{t('Undo Center','Центр отката')}</span></button>
 </nav>
 <button title={t('Quarantine','Карантин')} aria-label={t('Quarantine','Карантин')} class="vault" disabled={!!busy||prefs.probe} class:active={space==='vault'} onclick={()=>space='vault'}><ShieldCheck/><span>{t('Quarantine','Карантин')}</span> <b>{count}</b></button>
 <button title={t('Settings','Настройки')} aria-label={t('Settings','Настройки')} disabled={!!busy||prefs.probe} class:active={space==='settings'} onclick={()=>space='settings'}><Settings2/><span>{t('Settings','Настройки')}</span></button>
 <div class="tools">
  <button title={t('Privacy Mode','Приватность')} aria-label={t('Privacy Mode','Приватность')} aria-pressed={prefs.privacy} class:active={prefs.privacy} disabled={saving||!!busy} onclick={()=>save({privacy:!prefs?.privacy})}>
   {#if prefs.privacy}<EyeOff/>{:else}<Eye/>{/if}<span>{t('Privacy Mode','Приватность')}</span></button>
  <button disabled={saving} onclick={()=>save({lang:t('ru','en')})}>{prefs.lang.toUpperCase()}</button>
  <button disabled={saving} aria-label={t('Change theme','Сменить тему')} onclick={()=>save({theme:themes[(themes.indexOf(prefs?.theme??'System')+1)%themes.length]})}>{#if prefs.theme==='Dark'}<Sun/>{:else}<Moon/>{/if}{prefs.theme==='System'?t('Auto','Авто'):''}</button>
 </div>
</header>
<dialog bind:this={dialog} aria-label={t('Commands','Команды')}>
 <input bind:this={search} class="field" placeholder={finding?t('Find on page','На странице'):t('Search commands…','Найти команду…')} bind:value={query} oninput={()=>cursor=0}/>
 {#if !finding}<div>{#each commands as c,i}<button class:active={cursor===i} onclick={()=>choose(c.id)}>{c.name}</button>{:else}<small>{t('No matches','Нет совпадений')}</small>{/each}</div>{/if}
</dialog>
{#if notice}<article class="toast" role="status">{notice}</article>{/if}
<section>
{#key revision}
 {#if space&&busy&&busy!=='hub'}
 <article class="meter">
  <strong>
   {#if meter.action==='transfer'}
    {#if meter.totalBytes&&meter.totalBytes>0}
     {#if meter.bytes>0}
      {t('Moving to quarantine','Перенос в карантин')} · {meter.files}/{meter.totalFiles??1} ({size(meter.bytes)} / {size(meter.totalBytes)}){meter.item&&!prefs.privacy?' · '+meter.item:''}
     {:else}
      {t('Moving ','Перенос ')}{items(meter.totalFiles??1)} ({size(meter.totalBytes)}){meter.item&&!prefs.privacy?' · '+meter.item:''}…
     {/if}
    {:else if meter.totalFiles}
     {t('Processing ','Обработка ')}{meter.files}/{meter.totalFiles}{meter.item&&!prefs.privacy?' · '+meter.item:''}…
    {:else}
     {t('Moving to quarantine…','Перенос в карантин…')}
    {/if}
   {:else if meter.files>0||meter.bytes>0}
    {t('Scanning','Сканирование')} · {items(meter.files)} · {size(meter.bytes)}
   {:else}
    {t('Preparing…','Подготовка…')}
   {/if}
  </strong>
  <button onclick={()=>call('cancel')}>{t('Cancel','Отмена')}</button>
  {#if meter.action==='transfer'&&meter.totalBytes&&meter.totalBytes>0&&meter.bytes>0}
   <progress aria-label={t('Progress','Ход работы')} max={meter.totalBytes} value={Math.min(meter.bytes,meter.totalBytes)}></progress>
  {:else}
   <progress aria-label={t('Progress','Ход работы')}></progress>
  {/if}
 </article>
 {/if}
 {#if (!space&&!home)||space==='storage'||space==='sweeper'}
  <div class="heading"><button disabled={!!busy} class:active={!space} onclick={()=>space=''}>{t('Categories','Категории')}</button>
  <button disabled={!!busy||prefs.probe} class:active={space==='sweeper'} onclick={()=>space='sweeper'}>{t('Smart Downloads','Умные загрузки')}</button>
  <button disabled={!!busy||prefs.probe} class:active={space==='storage'} onclick={()=>space='storage'}>{t('System reserves','Системные резервы')}</button></div>
 {/if}
 {#if space==='undo'}
  <Undo bind:busy {badge} privacy={prefs.privacy} ru={prefs.lang==='ru'}/>
 {:else if space==='ai'}
  <AiRadar {badge} ru={prefs.lang==='ru'} privacy={prefs.privacy} {size} bind:busy disabled={prefs.probe}/>
 {:else if space==='sweeper'}
  <Sweeper {badge} ru={prefs.lang==='ru'} privacy={prefs.privacy} {size} bind:busy disabled={prefs.probe}/>
 {:else if space==='games'}
 <Library {t} {size} privacy={prefs.privacy} bind:busy/>
 {:else if space==='settings'}
 <Settings bind:this={settings} {prefs} {save} {apply} {t} {themes} {report} {size} initialTab={settingsTab} bind:busy/>
 {:else if ['apps','startup','tweaks','storage'].includes(space)}
  {#key space}<Hub bind:this={hub} mode={space} privacy={prefs.privacy} ru={prefs.lang==='ru'} {size} bind:busy {badge}/>{/key}
 {:else if ['vault','dup','unlock'].includes(space)}
  {#key space}<Tools mode={space} privacy={prefs.privacy} ru={prefs.lang==='ru'} {size} bind:busy bind:count/>{/key}
 {:else if space}
  {#key space}<Space bind:this={explorer} {badge} dev={space==='dev'} privacy={prefs.privacy} ru={prefs.lang==='ru'} {size} bind:busy disabled={prefs.probe}/>{/key}
 {:else}
 <div class="heading"><h1>{home?t('System overview','Обзор системы'):t('Cleanup','Очистка')}</h1>
 <small><i></i>{prefs.privacy?t('Private session','Приватный режим'):prefs.user}</small></div>
 {#if error}<p role="alert">{error}</p>{/if}
 {#if dropCount}<p>{t('Files received for preview only','Файлы приняты только для просмотра')} · {dropCount}</p>{/if}
 {#if result&&!home}
 <article class="result" role="status">
  <CheckCircle2/>
  <div><h2>{summary(result)}</h2><b>{result.outcome==='Completed'?t('Cleanup complete','Очистка завершена'):result.outcome==='Cancelled'?t('Cancelled','Отменено'):t('Partial cleanup','Частичная очистка')}</b>
  <div>{t('Skipped','Пропущено')} {result.skipped} · {t('Errors','Ошибки')} {result.failed}</div></div>
  <strong>{result.delta!==null?t('Measured free space change · system volume','Изменение свободного места · системный том')+' '+(result.delta>0?'+':'')+size(result.delta):t('Space change unknown','Изменение неизвестно')}</strong>
  <button class="dismiss" aria-label={t('Dismiss','Закрыть')} title={t('Dismiss','Закрыть')} onclick={()=>result=undefined}><X/></button>
  <div class="result-footer">
   <button onclick={()=>result&&share(result)}><Copy/>{t('Copy summary','Скопировать итог')}</button>
   <Share ru={prefs.lang==='ru'} bytes={result.bytes} seconds={result.seconds} groups={result.groups} mode="clean"/>
  </div>
 </article>
 {/if}
 {#if home}
 <div class="overview">
 <article class="storage">
  <div class="row"><HardDrive/>{t('Storage','Хранилище')}
  {#if disk}<select aria-label={t('Disk','Диск')} value={disk.name} onchange={e=>drive=e.currentTarget.value}>{#each metrics?.disks??[] as d}<option>{d.name}</option>{/each}</select>{/if}</div>
  <div class="gauge">
   <svg viewBox="0 0 240 240" fill="none">
    <defs><linearGradient id="arc"><stop stop-color="var(--blue)"/><stop offset="1" stop-color="var(--mint)"/></linearGradient></defs>
    <circle cx="120" cy="120" r="115" pathLength="120" stroke="var(--muted)" stroke-dasharray=".16 .84" stroke-width="4" opacity=".55"/>
    <circle cx="120" cy="120" r="100" stroke="var(--line)" stroke-width="13"/>
    <circle cx="120" cy="120" r="100" pathLength="100" stroke="url(#arc)" stroke-width="13" stroke-linecap="round" stroke-dasharray={percent+' 100'} transform="rotate(-90 120 120)"/>
   </svg>
   <div><b>{disk?percent.toFixed(1)+'%':'—'}</b><span>{t('Free space','Свободно')}</span></div>
  </div>
  <div class="capacity">{#if disk}<b>{size(disk.free)}</b> {t('free of','из')} {size(disk.total)}{:else}—{/if}</div>
 </article>
 {#each history as data,i}
  <article class="metric" class:ram={i===1}>
   <div class="row">{#if i}<MemoryStick/>{t('Memory','Память')}{:else}<Cpu/>{t('Processor','Процессор')}{/if}
    <small>{i && metrics?size(metrics.ram)+' / '+size(metrics.total):'60 '+t('s','с')}</small></div>
   <b>{metrics&&data.length?data.at(-1)?.toFixed(1)+'%':'—'}</b>
   <svg class="graph" viewBox="0 0 300 68" preserveAspectRatio="none">
   <defs><linearGradient id={'fill'+i} x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".4"/><stop offset="1" stop-color="currentColor" stop-opacity="0"/></linearGradient></defs>
   {#if data.length}<path d={line(data)+' L300 68 H'+(300-5*(data.length-1))+' Z'} fill={'url(#fill'+i+')'}/>
   <path d={line(data)} fill="none" stroke="currentColor" stroke-width="2" vector-effect="non-scaling-stroke"/>{/if}
   </svg>
  </article>
 {/each}
 </div>
 <ForecastCard ru={prefs.lang==='ru'} privacy={prefs.privacy} {size} disabled={prefs.probe}/>
 {/if}
 <article class="action">
  <div class="symbol"><ScanLine/></div>
  <div aria-live="polite"><b>{busy?busy==='scan'?t('Scanning…','Поиск…'):t('Cleaning…','Очистка…'):t('Smart Scan','Умный поиск')}</b>
  <div>{busy?label(stage):plan?.preview?t('Preview only','Только просмотр'):plan?t('Selected','Выбрано')+' · '+size(sum):t('Find temporary files and caches. Review before deleting.','Найдите временные файлы и кэш. Проверьте список перед удалением.')}</div></div>
  {#if busy}<button onclick={()=>call('cancel')}>{t('Cancel','Отмена')}</button>
  {:else}
   {#if plan}<button aria-label={t('Rescan','Повторить поиск')} onclick={()=>run()}><RefreshCw/></button>{/if}
   {#if plan&&!home&&!plan.preview}
    <span>{t('Detected','Обнаружено')} · {size(rows.reduce((n,r)=>n+r.bytes,0))}</span>
    <label><input type="checkbox" bind:checked={direct} onchange={()=>rows.forEach(r=>r.selected=false)}/>{t('Permanent deletion · safe caches and Recycle Bin only','Безвозвратно · только безопасные кэши и Корзина')}</label>
   {/if}
   {#if !plan?.preview || home}<button class="primary" disabled={!!plan&&!home&&(!selected.length||prefs.probe)} onclick={()=>plan&&home?home=false:run(!!plan)}>
   {plan?home?t('Review','Проверить'):direct?t('Delete','Удалить'):t('Quarantine','В карантин'):t('Start scan','Начать поиск')}<ArrowRight/></button>{/if}
  {/if}
 </article>
 {#if !home}
 <div class="filters"><select value={profile} onchange={e=>{const next=Number(e.currentTarget.value);if(plan&&plan.profile!==undefined&&plan.profile!==next&&plan.profile!==3)plan=undefined;save({profile:next})}} aria-label={t('Profile','Профиль')}>
 {#each [t('Basic','Базовая'),t('Gaming and media','Геймер и медиа'),t('Developer','Разработчик'),t('All safe','Все безопасные')] as p,i}<option value={i}>{p}</option>{/each}</select>
 <select bind:value={group} aria-label={t('Group','Группа')}>
 {#each [t('All groups','Все группы'),t('System','Система'),t('Browsers','Браузеры'),t('Games and graphics','Графика и игры'),t('Media and chats','Мессенджеры и медиа'),t('Development','Разработка')] as g,i}<option value={i-1}>{g}</option>{/each}</select></div>
 {/if}
 {#if !home && plan}
  {#if plan.preview}<p role='alert'>{t('Preview only. Exclusions unavailable. Estimates include excluded files. Deletion disabled.','Только просмотр. Исключения недоступны и не учтены в оценке. Удаление отключено.')}</p>{:else}
  <p>{t('Permanent deletion after confirmation. Selection expires in 5 minutes.','После подтверждения файлы удаляются безвозвратно. Выбор действует 5 минут.')}</p>{/if}
  <article class="list">
   {#each rows as row}
    <label><input type="checkbox" disabled={!row.enabled||!!busy||(direct?!row.direct:row.id==='bin')} bind:checked={row.selected}/>{label(row.id)}
    <small>{row.status==='busy'?t('In use','Занято'):row.status==='partial'?t('Incomplete','Неполный поиск'):items(row.count)}</small>
    <b>{size(row.bytes)}</b></label>
    {#if row.files.length&&!prefs.privacy}<details><summary>{t('Preview','Предпросмотр')} · {row.files.length}</summary>{#each row.files as path}<p>{path}</p>{/each}</details>{/if}
   {/each}
  </article>
 {/if}
 {/if}
 <footer><ShieldCheck/>{t('Local processing','Обработка на этом устройстве')}<small>v1.0.0 {prefs.probe?'· PROBE':''}</small></footer>
{/key}
</section>
{/if}
