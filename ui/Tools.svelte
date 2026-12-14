<script lang="ts">
 import {Copy as CopyIcon,FolderOpen,RefreshCw,LockOpen,ShieldCheck} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call,perform} from './rpc'
 let feedback=$state('')
 type Entry={grouped:boolean,id:string,name:string,kind:string,bytes:number,date:string,expired:boolean}
 type Copy={id:string,name:string,bytes:number,keep:boolean,blocked:boolean}
 type Group={hash:string,rows:Copy[]}
 type Target={id:string,name:string,rows:{id:string,name:string,pid:number,path:string,allowed:boolean}[]}
 let {mode,privacy,ru,size,busy=$bindable(),count=$bindable()}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,count:number}=$props()
 const t=(a:string,b:string)=>ru?b:a
 const mask=(s:string)=>privacy?'••••••':s
 let entries=$state<Entry[]>([]),query=$state(''),kind=$state(''),ids=$state<string[]>([])
 let groups=$state<Group[]>(),file=$state<Target>(),error=$state('')
 let visible=$derived(entries.filter(e=>(!kind||kind===e.kind)&&(privacy||e.name.toLowerCase().includes(query.toLowerCase()))))
 let checked=$derived(visible.filter(e=>ids.includes(e.id)).map(e=>e.id))
 let dup=$derived(mode==='dup')
 function typeName(k:string){return k==='Duplicate'?t('Duplicate','Дубликат'):k==='Leftover'?t('Leftover','Остатки'):t('Disk','Диск')}
 async function refresh(){entries=await call<Entry[]>('vault');count=entries.length;ids=[]}
 async function run(fn:()=>Promise<void>){
  if(busy)return
  busy=mode;error=''
  try{await fn()}catch(e){error=e===-32800?t('Cancelled','Отменено'):t('Operation incomplete. Check permissions and rescan.','Операция не завершена. Проверьте доступ и повторите поиск.')}
  finally{busy=''}
 }
 onMount(()=>{if(mode==='vault')void run(refresh)})
 function pick(method:string,files?:File[]){void run(async()=>{
  ids=[]
  if(dup){groups=undefined;groups=await call<Group[]>(method,{},files)}
  else{file=undefined;file=await call<Target>(method,{},files)}
 })}
 function drop(e:DragEvent){
  if(mode==='vault')return
  e.preventDefault()
  if(e.dataTransfer?.files.length===1)pick(dup?'duplicates.drop':'unlock.drop',[e.dataTransfer.files[0]])
 }
 function act(action:string,list:string[]){void run(async()=>{
  try{
   const originals=action==='copies'?groups?.filter(g=>g.rows.some(r=>list.includes(r.id))).map(g=>g.rows.find(r=>r.keep)!.id):undefined
   const result=await perform(action,list,originals)
   feedback=action==='purge'?(result?.delta==null?t('Space change unknown','Изменение места неизвестно'):t('Freed on quarantine volume (measured)','Освобождено на томе карантина (замер)')+' · '+size(Math.max(0,result.delta))):['copies','file'].includes(action)?t('Quarantined · space not freed','В карантине · место не освобождено'):''
   if(action==='copies')groups=groups?.map(g=>({...g,rows:g.rows.filter(r=>!list.includes(r.id))})).filter(g=>g.rows.length>1)
   if(action==='file')file=undefined
   if(action==='close')file=await call<Target>('unlock.refresh')
  }catch(e){if(action==='copies'&&e!==-32800)groups=undefined;throw e}finally{
   if(action!=='show'&&action!=='close'){

    await refresh()
   }
  }
 })}
 function selectCopies(){ids=groups?.filter(g=>!g.rows.some(r=>r.blocked)).flatMap(g=>g.rows.filter(r=>!r.keep&&!r.blocked).map(r=>r.id))??[]}
</script>
<svelte:window ondrop={drop}/>
<h1>{#if dup}<CopyIcon/>{:else if mode==='vault'}<ShieldCheck/>{:else}<LockOpen/>{/if}{dup?t('Duplicates','Дубликаты'):mode==='vault'?t('Quarantine','Карантин'):'Unlocker'}</h1>
{#if error}<p role="alert">{error}</p>{/if}
<p role="status">{feedback}</p>
<fieldset disabled={!!busy}>
{#if mode==='vault'}
 <div class="actions">
 {#if !privacy}<input type="search" placeholder={t('Search path','Поиск по пути')} bind:value={query}/>{/if}
 <select bind:value={kind}><option value="">{t('All types','Все типы')}</option>
 {#each [...new Set(entries.map(e=>e.kind))] as k}<option value={k}>{typeName(k)}</option>{/each}</select>
 <button onclick={()=>ids=checked.length===visible.length?[]:visible.map(e=>e.id)}>{t('Select all','Выбрать всё')}</button>
 </div>
 <div class="actions">
 {#each [['restore',t('Restore','Восстановить')],['folder',t('Restore to…','Восстановить в папку…')],['purge',t('Delete permanently','Удалить навсегда')]] as a}
 <button disabled={!checked.length||(a[0]==='folder'&&entries.some(e=>checked.includes(e.id)&&e.grouped))} onclick={()=>act(a[0],checked)}>{a[1]}</button>{/each} {checked.length}
 </div>
 {#each visible as e}
 <label><input type="checkbox"  value={e.id} bind:group={ids}/><span>{mask(e.name)}<small>{typeName(e.kind)} · {new Date(e.date).toLocaleString(ru?'ru':'en')} {e.expired?t('· TTL expired','· Срок истёк'):''}</small></span>{size(e.bytes)}</label>
 {:else}<p>{t('No entries','Нет записей')}</p>{/each}
{:else}
 <article class="drop">{dup?t('Drop a folder here · 1 MiB and up','Перетащите папку сюда · от 1 МиБ'):t('Drop a file to check for locks','Перетащите файл для проверки блокировок')}
 <button class="primary" onclick={()=>pick(dup?'duplicates.pick':'unlock.pick')}><FolderOpen/>{dup?t('Choose folder','Выбрать папку'):t('Choose file','Выбрать файл')}</button></article>
 {#if dup}
 <div class="actions">{#each [['downloads',t('Downloads','Загрузки')],['documents',t('Documents','Документы')],['pictures',t('Pictures','Изображения')]] as a}
 <button onclick={()=>pick(a[0])}>{a[1]}</button>{/each}</div>
 {#if groups?.length}
 <div class="actions"><button onclick={selectCopies}>{t('Keep one per group','Оставить по одному в каждой группе')}</button>
 <button class="primary" disabled={!ids.length} onclick={()=>act('copies',ids)}><ShieldCheck/>{t('Quarantine','В карантин')} · {ids.length}</button></div>
 {#each groups as g}
 <article><b>{size(g.rows[0].bytes)} · {g.hash.slice(0,16)}</b>
 {#each g.rows as r}
 <div class="line"><input type="checkbox" aria-label={t('Select copy','Выбрать копию')} disabled={r.keep||g.rows.some(x=>x.blocked)} value={r.id} bind:group={ids}/>
 <button class:active={r.keep} disabled={g.rows.some(x=>x.blocked)} onclick={()=>{g.rows.forEach(x=>x.keep=x.id===r.id);ids=ids.filter(id=>id!==r.id)}}>{r.keep?t('Original','Оригинал'):t('Copy','Копия')}</button>
 <span>{mask(r.name)}</span></div>{/each}</article>
 {/each}
 {:else if groups}<p>{t('No duplicates','Дубликатов нет')}</p>{/if}
 {:else if file}
 <div class="line"><span>{mask(file.name)}</span><button onclick={()=>pick('unlock.refresh')}><RefreshCw/>{t('Check again','Проверить снова')}</button></div>
 {#each file.rows as r}
 <div class="line"><span>{mask(r.name)} · PID {r.pid} · {r.allowed?t('Application','Приложение'):t('System or protected','Системный или защищённый')}<small>{mask(r.path)}</small></span>
 <button disabled={!r.path} onclick={()=>act('show',[r.id])}>{t('Open location','Открыть расположение')}</button>
 <button disabled={!r.allowed} onclick={()=>act('close',[r.id])}>{t('Request close','Вежливо закрыть')}</button></div>
 {:else}<button onclick={()=>act('file',[file!.id])}>{t('Move to quarantine','В карантин')}</button>{/each}
 {/if}
{/if}
</fieldset>
<style>
 fieldset{margin:0;padding:0;border:0;min-width:0}
 .actions,.line,label,.drop{display:flex;align-items:center;gap:10px;padding:12px 0}
 .actions{flex-wrap:wrap}
 .line,label{border-bottom:1px solid var(--line)}
 .drop{border:1px dashed var(--line);justify-content:center;padding:36px 12px}
 span{flex:1;overflow-wrap:anywhere}
 small{display:block;margin-top:5px}
 input[type=search]{padding:10px;border:1px solid var(--line);border-radius:8px;color:inherit;background:transparent}
</style>
