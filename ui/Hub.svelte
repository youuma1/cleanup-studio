<script lang="ts">
 import {Download,ExternalLink,PinOff,FileOutput,Info,RefreshCw,Check,Undo2,Trash2} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call} from './rpc'
 let {mode,privacy,ru,size,busy=$bindable(),badge}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,badge:()=>Promise<void>}=$props()
 type Row={id:string,name:string,info?:string,date?:string,sort?:string,bytes:number,files:number,days:number,blocked?:boolean,on?:boolean,admin?:boolean,broken?:boolean,critical?:boolean,privacy?:boolean,saved?:boolean,conflict?:boolean,risk?:string,key?:string,error?:boolean}
 type Listing={rows:Row[],worker:string,files?:Record<string,number>,wer?:number,incomplete?:boolean}
 const t=(a:string,b:string)=>ru?b:a
 const mask=(s:string)=>privacy?'••••••':s
 let tab=$state(''),rows=$state<Row[]>([]),data=$state<Listing>(),unknown=$state(false),query=$state(''),filter=$state('all'),order=$state('name')
 let picked=$state<string[]>([]),note=$state(''),details=$state(''),loading=$state(false)
 import {labelsFor} from './labels'
 const labels=$derived(labelsFor(t))
 const tabs=$derived(mode==='apps'?['apps','winget','left']:mode==='tweaks'?['tweaks','appx']:[])
 const wing=$derived(['winget','pins','history'].includes(tab))
 let showSystem=$state(false)
 const protectedCount=$derived(rows.filter(x=>x.risk==='protected').length)
 const visible=$derived.by(()=>{
  const list=rows.filter(x=>(tab!=='appx'||showSystem||x.risk!=='protected')&&(x.name+' '+(x.info??'')).toLowerCase().includes(query.toLowerCase())&&
   (filter==='all'||(filter==='broken'?x.broken:filter==='on'?x.on:!x.on)))
  if(tab==='appx')list.sort((a,b)=>Number(a.risk==='protected')-Number(b.risk==='protected'))
  if(tab==='apps')list.sort((a,b)=>order==='size'?b.bytes-a.bytes:order==='date'?(b.sort??'').localeCompare(a.sort??''):a.name.localeCompare(b.name))
  return list
 })
 async function run(fn:()=>Promise<void>){
  if(busy)return
  busy='hub';note=details=''
  try{await fn()}catch(e){note=e===-32800?t('Cancelled','Отменено'):t('Operation unavailable or failed','Операция недоступна или завершилась ошибкой')+' · '+e}
  finally{busy='';loading=false}
 }
 function reset(key:string){
  tab=key;query='';filter='all';picked=[];rows=[];data=undefined
 }
 async function load(key:string){
  reset(key);loading=true
  const result=await call<Row[]|Listing>('hub.list',{tab:key,unknown})
  if(Array.isArray(result))rows=result
  else {data=result;rows=result.rows}
  loading=false
 }
 function open(key:string){return run(()=>load(key))}
 function retry(){
  const latest=new Map([...rows].reverse().map(x=>[x.key,x.on]))
  return run(async()=>{
   await load('winget')
   picked=rows.filter(x=>!x.on&&latest.get(x.key)===false).map(x=>x.id)
   if(!picked.length)note=t('No failed updates available','Нет доступных обновлений для повтора')
  })
 }
 function act(action:string,ids=picked){return run(async()=>{
  const plan=await call<{planId:string}>('hub.prepare',{action,ids})
  const result=await call<any>('hub.execute',{planId:plan.planId})
  if(action==='show'){details=mask(result.details);return}
  if(action==='uninstall'){reset('left');rows=result.rows;note=t('Post-uninstall scan','Поиск после удаления');return}
  if(action==='move')await badge()
  if(action==='vss'||action==='analyze'){
   note=labels[action]+' · '+size(result.bytes)+' · '+(action==='vss'?t('Volumes','Томов')+' '+result.other:t('Reclaimable','Можно освободить')+' '+size(result.other))
   return
  }
  if(action!=='export')await load(action==='update'?'history':tab)
  note=t('Completed','Выполнено')+(result.done==null?'':' · '+result.done+' / '+ids.length)
 })}
 let pending=''
 export function jump(key:string,value:string){
   if(key==='item'&&tab==='tweaks'){query=value;return}
   pending=key==='item'?'tweaks':value
   if(!busy){void open(pending);pending='';if(key==='item')query=value}
 }
 onMount(()=>{void open(mode).then(()=>{if(pending){void open(pending);pending=''}})})
</script>
<div class="heading"><h1>{mode==='apps'?t('Apps','Программы'):labels[mode]}</h1>
 <button disabled={!!busy} onclick={()=>open(tab)}><RefreshCw/>{t('Refresh','Обновить')}</button></div>
<fieldset disabled={!!busy}>
 {#if tabs.length}<div class="bar">{#each tabs as key}
  <button class:active={key===tab||key==='winget'&&wing} onclick={()=>open(key)}>{labels[key]}</button>
 {/each}</div>{/if}
 {#if wing}<div class="bar">
  {#each ['winget','pins','history'] as key}<button class:active={tab===key} onclick={()=>open(key)}>{labels[key]}</button>{/each}
  {#if tab==='winget'}
   <label><input class="switch" type="checkbox" checked={unknown} onchange={()=>{unknown=!unknown;open(tab)}}/>--include-unknown</label>
   <button disabled={!data} onclick={()=>act('export',[data!.worker])}><FileOutput/>{t('Export software','Экспорт ПО')}</button>
   <button class="active" disabled={!picked.length} onclick={()=>act('update')}><Download/>{t('Update','Обновить')} · {picked.length}</button>
  {:else if tab==='history'}<button onclick={retry}>{t('Retry failed','Повторить неудачные')}</button>{/if}
 </div>{/if}
 {#if tab==='storage'}
  <div class="bar">{#each ['analyze','cleanup','vss'] as op}
   <button disabled={!data} onclick={()=>act(op,[data!.worker])}><ExternalLink/>{labels[op]}</button>
  {/each}</div>
  <p>{t('Each request requires administrator approval. VSS reports space used.','Каждый запуск требует подтверждения администратора. VSS показывает занятое место.')}</p>
  {#if data?.files}<article>{#each Object.entries(data.files) as [key,value]}
   <div class="entry"><b>{key}</b><span>{value<0?'—':size(value)} {key==='WER'?' · '+data.wer:key==='Windows.old'&&data.incomplete?t('Incomplete','Неполные данные'):''}</span></div>
  {/each}</article><h2>{t('Recycle Bin','Корзина')}</h2>{/if}
 {:else if tab==='tweaks'}
  <p>{t('Review HKCU changes. Some settings take effect after signing in again.','Проверьте изменения HKCU. Для некоторых настроек нужен повторный вход.')}</p>
  <div class="bar">
   {#each [false,true] as priv}
    <button onclick={()=>picked=rows.filter(x=>!x.on&&!x.conflict&&(!priv||x.privacy)).map(x=>x.id)}>{priv?t('Privacy','Приватность'):t('Clean Windows','Чистая Windows')}</button>
   {/each}
   <button disabled={!picked.length} class="active" onclick={()=>act('apply')}><Check/>{t('Apply','Применить')} · {picked.length}</button>
   <button disabled={!rows.some(x=>x.saved)||rows.some(x=>x.conflict)} onclick={()=>act('undo',rows.filter(x=>x.saved).reverse().map(x=>x.id))}><Undo2/>{t('Undo all','Откатить все')}</button>
  </div>
  {#if picked.length}<article>{t('Preview','Предпросмотр')}{#each rows.filter(x=>picked.includes(x.id)) as x}<p>{x.info}</p>{/each}</article>{/if}
 {:else}
  <div class="bar">
   <input type={privacy?'password':'search'} placeholder={t('Search','Поиск')} bind:value={query}/><b>{visible.length}</b>
   {#if tab==='apps'}<select bind:value={order}><option value="name">{t('Name','Название')}</option><option value="date">{t('Date','Дата')}</option><option value="size">{t('Size','Размер')}</option></select>
   {:else if tab==='startup'}{#each ['all','on','off','broken'] as k}<button class:active={filter===k} onclick={()=>filter=k}>{labels[k]}</button>{/each}
   {:else if tab==='left'||tab==='appx'}
    <button disabled={!picked.length} class="active" onclick={()=>act(tab==='left'?'move':'remove')}><Trash2/>{tab==='left'?t('Quarantine','В карантин'):t('Remove','Удалить')} · {picked.length}</button>
   {/if}
  </div>
  {#if tab==='appx'}
   <label><input class="switch" type="checkbox" role="switch" bind:checked={showSystem}/>{t('Show Windows system packages','Показать системные пакеты Windows')} ({protectedCount})</label>
   <p>{t('Only safe packages can be removed. Reinstall via Store or WinGet.','Можно удалить только безопасные пакеты. Вернуть их можно через Store или WinGet.')}</p>{/if}
 {/if}
 {#if note}<article role="status">{note}</article>{/if}
 {#if details}<article><button onclick={()=>details=''}>{t('Close','Закрыть')}</button><pre>{details}</pre></article>{/if}
 {#if visible.length}<article class:tweakGrid={tab==='tweaks'}>
 {#each visible as x (x.id)}
  <div class="entry">
   {#if tab==='left'||tab==='winget'&&!x.on||tab==='appx'&&x.risk==='safe'||tab==='tweaks'&&!x.on&&!x.conflict}
    <input type="checkbox" class:switch={tab==='tweaks'} aria-label={t('Select','Выбрать')} value={x.id} bind:group={picked}/>
   {/if}
   <div class="text"><b>{tab==='tweaks'?labels[x.name]:tab==='storage'?x.name:mask(x.name)}</b>
    {#if x.info}<p>{tab==='tweaks'?x.info:mask(x.info)}</p>{/if}
    {#if x.date}<p>{x.date}</p>{/if}
    {#if x.files!=null}<p>{t('Items','Объектов')} · {x.files} {x.days!=null?' · '+x.days+t(' days',' дн.'):''}</p>{/if}
   </div>
   {#if x.bytes!=null}<span>{x.bytes<0||(tab==='apps'&&!x.bytes)?'—':size(x.bytes)}</span>{/if}
   {#if tab==='apps'}<button disabled={x.blocked} onclick={()=>act('uninstall',[x.id])}><Trash2/>{t('Uninstall','Удалить')}</button>
   {:else if tab==='winget'}
    <button onclick={()=>act('show',[x.id])}><Info/>{t('Details','Подробнее')}</button>
    <button disabled={x.on} onclick={()=>act('pin',[x.id])}>{x.on?t('Pinned','Закреплено'):t('Pin','Закрепить')}</button>
   {:else if tab==='pins'}<button onclick={()=>act('unpin',[x.id])}><PinOff/>{t('Unpin','Открепить')}</button>
   {:else if tab==='history'}{x.on?t('Success','Успешно'):t('Failed','Ошибка')}
   {:else if tab==='startup'}
    <div class="startup-ctrl">
     {#if x.broken}<span class="badge warn">{labels.broken}</span>{/if}
     {#if x.critical}<span class="badge critical">{t('Critical','Критично')}</span>{:else if x.admin}<span class="badge uac">HKLM · UAC</span>{/if}
     <label class="toggle" title={x.critical?t('Protected system startup entry','Защищённая системная запись'):x.on?t('Disable startup item','Отключить в автозагрузке'):t('Enable startup item','Включить в автозагрузке')}>
      <input type="checkbox" role="switch" class="switch" checked={!!x.on} disabled={x.critical||!!busy} aria-label={mask(x.name)} onchange={e=>{e.currentTarget.checked=!!x.on;void act('toggle',[x.id])}}/>
      <span class:on={x.on}>{x.on?labels.on:labels.off}</span>
     </label>
    </div>
   {:else if tab==='appx'}{labels[x.risk!]}
   {:else if tab==='tweaks'}
    {x.conflict?t('Changed externally','Изменено вручную'):x.on?labels.on:''}
    <button disabled={!x.saved||x.conflict} onclick={()=>act('undo',[x.id])}><Undo2/>{t('Undo','Откатить')}</button>
   {:else if tab==='storage'}<button disabled={!!x.error||!x.files} onclick={()=>act('empty',[x.id])}><Trash2/>{t('Empty','Очистить')}</button>{/if}
  </div>
 {/each}
 </article>{:else if !busy&&!note}<p>{t('No results','Нет результатов')}</p>{/if}
</fieldset>
{#if busy}<article class="meter">{t('Working…','Обработка…')}{#if loading}<button onclick={()=>call('cancel')}>{t('Cancel','Отмена')}</button>{/if}<progress aria-label={t('Progress','Ход работы')}></progress></article>{/if}
<style>
 fieldset{border:none;margin:0;padding:0;min-width:0}
 .entry,.bar{display:flex;align-items:center;gap:12px;padding:12px 0;font-size:14px}
 .bar{flex-wrap:wrap;gap:6px}
 .entry+.entry{border-top:1px solid var(--line)}
 .text,.entry>b{flex:1;min-width:0;overflow-wrap:anywhere}
 p,pre{color:var(--muted);font-size:13px;margin:5px 0;white-space:pre-wrap;overflow-wrap:anywhere}
 input:not([type=checkbox]){background:var(--hover);color:inherit;border:1px solid var(--line);border-radius:8px;padding:10px}
 input{accent-color:var(--mint)}
 article{margin:12px 0}
 .tweakGrid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:12px;padding:0;background:none;border:none;box-shadow:none}
 .tweakGrid .entry{border:1px solid var(--line);border-radius:14px;background:var(--panel);padding:16px;flex-wrap:wrap}
 .startup-ctrl{display:flex;align-items:center;gap:8px;flex-wrap:wrap;justify-content:flex-end}
 .badge{font-size:11px;font-weight:600;padding:3px 8px;border-radius:7px;background:var(--hover);color:var(--muted);white-space:nowrap}
 .badge.critical{background:var(--tint);color:var(--blue)}
 .badge.uac{border:1px solid var(--line);color:var(--ink)}
 .badge.warn{color:var(--ink);border:1px solid var(--blue)}
 .toggle{display:inline-flex;align-items:center;gap:8px;padding:4px 6px;min-width:128px;justify-content:flex-end;border-radius:10px}
 .toggle:hover{background:var(--hover)}
 .toggle span{font-size:13px;color:var(--muted);min-width:74px;text-align:left}
 .toggle span.on{color:var(--mint);font-weight:600}
 @media(max-width:1080px){.tweakGrid{grid-template-columns:minmax(0,1fr)}}
</style>
