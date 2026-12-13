<script lang="ts">
 import Share from "./Share.svelte"
 import Treemap from './Treemap.svelte'
 import ForecastCard from './ForecastCard.svelte'
 import {call,perform} from './rpc'
 import {FolderOpen,CodeXml,ChartNoAxesCombined,ChevronLeft,ChevronRight,X} from '@lucide/svelte'
 type Row={id:string,name:string,bytes:number,files?:number,delta?:number,fresh?:boolean,self?:number,folder?:boolean,date?:string,category?:boolean,ru?:string}
 type Artifact=Row & {kind:string,path:string,restore:string,days:number,eligible:number,partial:boolean}
 type Page<T>={total:number,rows:T[]}
 type Branch={node:Row,page:Page<Row>}
 type Base={errors:number,skipped:number}
 type Disk=Base & {branch:Branch,previous?:string}
 type Projects=Base & {page:Page<Artifact>,scanId:string,containers:{disks:number[],docker?:string}}
 type Outcome={declined?:boolean,bytes:number,skipped:number,dryRun:boolean,seconds:number}
 let direct=$state(false)
 let {badge,dev,ru,privacy,size,busy=$bindable(),disabled}:{badge:()=>Promise<void>,dev:boolean,ru:boolean,privacy:boolean,size:(n:number)=>string,busy:string,disabled:boolean}=$props()
 const t=(en:string,rus:string)=>ru?rus:en
 const categories:Record<string,[string,string]>={video:['Video','Видео'],images:['Images','Изображения'],audio:['Audio','Аудио'],archives:['Archives','Архивы'],installers:['Images and installers','Образы и установщики'],documents:['Documents','Документы'],code:['Code and builds','Код и сборки'],other:['Other','Прочее']}
 const title=(r:Row)=>r.category?categories[r.name]?.[ru?1:0]??r.name:privacy?'••••':r.name
 const methods=['getNode','getCategories','getLargest','getStale','getGrowth']
 let tabs=$derived([t('Tree + Treemap','Карта папок'),t('File Categories','Категории'),t('Largest Files','Крупные файлы'),t('Forgotten Giants','Забытые гиганты'),t('Where did my space go?','Куда ушло место?')])
 let message=$state(''),disk=$state<Disk>(),trail=$state<Row[]>([]),tab=$state(0),offset=$state(0)
 let page=$state<Page<Row>>({total:0,rows:[]}),selected=$state(''),category=$state<Row>()
 let current=$derived(trail.at(-1)),choice=$derived(page.rows.find(r=>r.id===selected))
 let projects=$state<Projects>(),days=$state(0),ids=$state<string[]>([]),result=$state<Outcome>()
 let visible=$derived(projects?.page.rows.filter(a=>!days||a.days>days)??[])
 let kinds=$derived([...new Set(visible.map(a=>a.kind))])
 let sum=$derived(visible.reduce((s,a)=>s+(ids.includes(a.id)?a.eligible:0),0))
 let stats=$derived(projects??disk)
 async function run(fn:()=>Promise<void>){
   if(busy)return
   busy='space';message=''
   try{await fn()}catch(e){message=e===-32800?t('Cancelled','Отменено'):t('Operation unavailable. Check access and scan again.','Операция недоступна. Проверьте доступ и повторите поиск.')}
   finally{busy=''}
 }
 export function back(){if(trail.length>1)show(0,0,trail.slice(0,-1))}
 export function scan(){run(async()=>{
   if(dev){
     projects=undefined;ids=[];result=undefined
     projects=await call<Projects>('dev.scan')
   }else{
     disk=await call<Disk>('disk.analyze')
     trail=[disk.branch.node];page=disk.branch.page;category=undefined;selected='';tab=0
   }
   offset=0
 })}
 function show(index:number,start=0,path=trail,cat?:Row){run(async()=>{
   if(index===0){
     const branch=await call<Branch>('disk.getNode',{offset:start,id:path.at(-1)!.id})
     page=branch.page;trail=path
   }else page=await call<Page<Row>>('disk.'+(cat?'getLargest':methods[index]),cat?{id:cat.id,offset:start}:{offset:start})
   offset=start;tab=index;category=cat;selected=''
 })}
 function open(row:Row){
   if(row.category)show(1,0,trail,row)
   else if(row.folder)show(0,0,tab===4?[trail[0],row]:[...trail,row])
 }
 function paginate(start:number){
   if(projects)run(async()=>{
     projects!.page=await call<Page<Artifact>>('dev.page',{scanId:projects!.scanId,offset:start})
     ids=[];offset=start
   })
   else show(tab,start,trail,category)
 }
 function action(method:string){run(async()=>{
   if(await call<boolean>(method,{id:selected}))message=t('Done','Готово')
 })}
 function execute(dryRun:boolean){run(async()=>{
   result=undefined
   const plan=await call<{planId:string}>('dev.prepare',{scanId:projects!.scanId,ids,dryRun,direct})
   result=await call<Outcome>('dev.execute',{planId:plan.planId})
   if(!dryRun&&!result.declined){projects=undefined;ids=[];await badge()}
 })}
 let count=$derived(projects?.page.total??page.total)
</script>
<div class="heading">
 <h1>{#if dev}<CodeXml/>{t('Dev Space','Проекты')}{:else}<ChartNoAxesCombined/>{t('Disk Space','Диск')}{/if}</h1>
 {#if !busy}<button class="primary" disabled={disabled} onclick={scan}><FolderOpen/>{t('Analyze folder','Выбрать папку')}</button>{/if}
</div>

{#if message}<p role="status">{message}</p>{/if}
{#if !dev}<ForecastCard {ru} {privacy} {size} {disabled}/>{/if}
{#if result&&!result.declined}
 <article class="summary" role="status">
  <div class="summary-head">
   <div>{result.dryRun?t('Preview','Предпросмотр'):t('Processed','Обработано')} <b>{size(result.bytes)}</b> · {result.seconds.toFixed(2)} {t('s','с')} · {t('Skipped','Пропущено')} {result.skipped}</div>
   <button class="dismiss" aria-label={t('Dismiss','Закрыть')} title={t('Dismiss','Закрыть')} onclick={()=>result=undefined}><X/></button>
  </div>
  {#if dev}<div class="result-footer"><Share {ru} bytes={result.bytes} seconds={result.seconds} groups={[{group:4,bytes:result.bytes}]} mode={result.dryRun?"found":"dev"}/></div>{/if}
 </article>
{/if}
{#if !stats&&!busy}
 <article class="intro">
  <h2><FolderOpen/>{dev?t('Build less clutter','Сколько места занимают сборки?'):tabs[4]}</h2>
  <p>{dev?t('Find project outputs by manifest. Review generated files before removal.','Выберите папку с проектами. Проверьте найденные по манифестам артефакты перед удалением.'):t('Map a folder now. Scan it again later to compare with this snapshot.','Выберите папку для карты. Повторный анализ покажет изменения относительно первого снимка.')}</p>
  <div class="bar">{#each (dev?['Node.js','Rust','.NET','Python','JVM','CMake']:tabs.slice(0,4)) as name}<strong>{name}</strong>{/each}</div>
 </article>
{/if}
{#if stats}<p>{t('Skipped','Пропущено')} {stats.skipped} · {t('Errors','Ошибки')} {stats.errors}</p>{/if}
{#if disk&&current}
 <div class="bar">{#each tabs as text,i}<button class:active={tab===i} onclick={()=>show(i)}>{text}</button>{/each}</div>
 <article>
 {#if tab===0}
  <div class="bar">
   <button disabled={trail.length<2} onclick={()=>show(0,0,trail.slice(0,-1))}><ChevronLeft/>{t('Back','Назад')}</button>
   {#each trail as n,i}<button onclick={()=>show(0,0,trail.slice(0,i+1))}>/ {title(n)}</button>{/each}
   <b>{size(current.bytes)}</b>
  </div>
  <p>{t('Direct files','Файлы в папке')} · {size(current.self??0)} — {t('Map shows folders on this page. Double-click to explore.','На карте папки текущей страницы. Двойной щелчок открывает папку.')}</p>
  {#if page.rows.some(r=>r.bytes>0)}
   <Treemap items={page.rows.map(r=>({...r,name:title(r)}))} total={current.bytes} {size} {selected}
     choose={id=>{selected=id;const row=document.getElementById(id)?.parentElement,list=row?.parentElement;if(row&&list)list.scrollTop+=row.getBoundingClientRect().top-list.getBoundingClientRect().top}} open={id=>open(page.rows.find(r=>r.id===id)!)}/>
  {/if}
 {:else if category}
  <button onclick={()=>show(1)}><ChevronLeft/>{title(category)} · {tabs[2]}</button>
 {:else if tab===3}<p>{t('At least 100 MiB and 180 days old','От 100 МиБ, возраст от 180 дней')}</p>
 {:else if tab===4}
  <p>{disk.previous?t('Growth since ','Рост с ')+new Date(disk.previous).toLocaleString(ru?'ru':'en'):t('First snapshot. Scan this folder again to compare.','Первый снимок. Повторите анализ этой папки для сравнения.')}</p>
  <p>{t('Parent totals include subfolders. New means absent from the previous top 200 (10 MiB minimum).','Объём родителя включает подпапки. «Новая» означает отсутствие в прошлой выборке из 200 папок от 10 МиБ.')}</p>
 {/if}
 <div class="list">
 {#each page.rows as r}
  <div class="entry" class:chosen={selected===r.id}>
   <button class="item" id={r.id} onclick={()=>r.category?open(r):selected=r.id} ondblclick={()=>r.folder&&open(r)}>
    <span>{title(r)}</span>
    {#if r.category||tab===4}
     <svg width="26%" height="7"><rect rx="3" height="7" fill="currentColor" width={100*(tab===4?r.delta!:r.bytes)/((tab===4?page.rows[0].delta:disk.branch.node.bytes)||1)+'%'}/></svg>
    {/if}
    {#if r.date}<time>{new Date(r.date).toLocaleDateString(ru?'ru':'en')}</time>{/if}
    {#if r.fresh}<em>{t('New','Новая')}</em>{:else if r.delta}<em>{r.delta>0?'+':''}{size(r.delta)}</em>{/if}
    <b>{size(r.bytes)}</b>
   </button>
   {#if tab>=2&&!privacy}
    <button onclick={()=>{selected=r.id;action('shell.openApprovedLocation')}}>{t('Explorer','Проводник')}</button>
    <button onclick={()=>{selected=r.id;action('disk.exclude')}}>{t('Exclude','Исключить')}</button>
    <button onclick={()=>run(async()=>{await perform('disk',[r.id]);disk=undefined;await badge()})}>{t('Quarantine','В карантин')}</button>
   {/if}
   {#if r.folder}<button aria-label={t('Explore','Открыть')} onclick={()=>open(r)}><ChevronRight/></button>{/if}
  </div>
 {:else}<p>{t('No entries','Нет записей')}</p>{/each}
 </div>
 {#if choice&&!privacy}
  <div class="bar"><button onclick={()=>action('shell.openApprovedLocation')}>{t('Show in Explorer','В Проводнике')}</button>
   <button onclick={()=>action('shell.copyPath')}>{t('Copy path','Копировать путь')}</button>
   <button onclick={()=>action('disk.exclude')}>{t('Exclude','В исключения')}</button></div>
 {/if}
 </article>
{:else if projects}
 <article>
  <div class="bar"><b>{t('Recoverable on this page','Доступно на странице')} · {size(visible.reduce((s,a)=>s+a.eligible,0))}</b>
   {#each [0,30,90] as d}<button disabled={!!busy} class:active={days===d} onclick={()=>{days=d;ids=[];result=undefined}}>{d?'> '+d+t(' days',' дней'):t('All','Все')}</button>{/each}
   <button onclick={()=>ids=ids.length?[]:visible.filter(a=>a.eligible&&!a.partial&&!a.kind.includes('venv')).map(a=>a.id)}>{ids.length?t('Clear','Сбросить'):t('Select page','Выбрать страницу')}</button>
  </div>
  <p>{t('Eligible artifact folders include all contents. Sizes show recoverable / total.','Подходящие каталоги обрабатываются целиком. Размеры — доступно / всего.')}</p>
  {#each kinds as kind}
   <h3>{kind} · {size(visible.filter(a=>a.kind===kind).reduce((s,a)=>s+a.eligible,0))}</h3>
   {#if kind.includes('venv')}<p>{t('Recreating an environment requires reinstalling dependencies.','При пересоздании окружения потребуется переустановка зависимостей.')}</p>{/if}
   {#each visible.filter(a=>a.kind===kind) as a}
    <label><input type="checkbox" disabled={!!busy||!a.eligible} bind:group={ids} value={a.id}/>
     <span>{privacy?'••••':a.path}<br/><code>{a.restore}</code> · {a.days} {t('days inactive','дн. без изменений')} {a.partial?t('· incomplete','· неполные данные'):''}</span>
     <b>{size(a.eligible)} / {size(a.bytes)}</b>
    </label>
   {/each}
  {:else}<p>{t('No matching projects on this page','На странице нет подходящих проектов')}</p>{/each}
  <div class="bar"><b>{ids.length} · {size(sum)}</b>
   <button disabled={!ids.length||!!busy} onclick={()=>execute(true)}>{t('Dry run','Проверить')}</button>
   <label><input type="checkbox" bind:checked={direct}/>{t('Delete directly','Удалить напрямую')}</label>
   <button class="primary" disabled={!ids.length||!!busy} onclick={()=>execute(false)}>{direct?t('Delete outputs','Удалить артефакты'):t('Quarantine','В карантин')}</button>
  </div>
 </article>
 <article><strong>WSL2 · {size(projects.containers.disks.reduce((s,n)=>s+n,0))} / Docker · {t('Read only','Только просмотр')}</strong>
  {#if !privacy}<pre>{projects.containers.docker&&projects.containers.docker!=='unavailable'?projects.containers.docker:t('Docker unavailable','Docker недоступен')}</pre>{/if}
 </article>
{/if}
{#if count>50}<div class="bar"><button disabled={!offset} onclick={()=>paginate(offset-50)}><ChevronLeft/></button>
 {offset+1}–{Math.min(count,offset+50)} / {count}<button disabled={offset+50>=count} onclick={()=>paginate(offset+50)}><ChevronRight/></button></div>{/if}
<style>
 .bar,h1,.entry,.summary-head{display:flex;align-items:center;gap:6px}
 .summary-head{justify-content:space-between;flex-wrap:wrap}
 .bar{flex-wrap:wrap;margin:10px 0}
 .bar button{max-width:100%;overflow:hidden;text-overflow:ellipsis}
 article{margin:12px 0;padding:20px}
 .intro{padding:42px;background:linear-gradient(110deg,var(--panel),var(--tint))}
 .intro strong{padding:10px 14px;border:1px solid var(--line);border-radius:20px}
 p,time,pre{color:var(--muted);font-size:14px}
 pre{overflow:auto}
 em,code,h3,.summary b{color:var(--mint);font-style:normal}
 .summary b{font-size:25px}
 .list{max-height:335px;overflow:auto;margin-top:16px}
 .entry{border-bottom:1px solid var(--line)}
 .chosen{background:var(--tint)}
 .item{flex:1;min-width:0;color:var(--ink)}
 span{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;text-align:left}
 label span{white-space:normal;overflow-wrap:anywhere}
 label b{width:auto}
 .item b{width:110px;text-align:right}
 svg{color:var(--blue)}

</style>
