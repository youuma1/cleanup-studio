<script lang="ts">
 import {onMount} from 'svelte'
 import {Download,RefreshCw,ShieldCheck,X} from '@lucide/svelte'
 import {call} from './rpc'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'

 type Row={match?:'current'|'older',id:string,name:string,ext:string,category:'installer'|'image'|'archive',bytes:number,ageDays:number,date:string}
 type Scan={scanId:string,folder:string,inspectedBytes?:number,totalBytes:number,skipped:number,errors:number,rows:Row[]}
 type Outcome={declined?:boolean,bytes:number,quarantined:number,skipped:number,seconds:number}

 let {privacy,size,badge,busy=$bindable(),disabled}:{privacy:boolean,size:(n:number)=>string,badge:()=>Promise<void>,busy:string,disabled:boolean}=$props()
 import {t} from './locale.svelte'

 let minDays=$state(30)
 let minMb=$state(50)
 let category=$state<'all'|'installer'|'image'|'archive'>('all')
 let scan=$state<Scan>()
 let selected=$state<string[]>([])
 let message=$state('')
 let outcome=$state<Outcome>()

 let query=$state(''),sort=$state('size'),grouped=$state(false)
 $effect(()=>{if(privacy){query='';grouped=false}})
 const normalized=(r:Row)=>r.name.toLowerCase().replace(/\s*\(\d+\)(?=\.[^.]+$)/,'')
 const family=(r:Row)=>normalized(r).replace(/[\s._-]*v?\d+(?:[._-]\d+)+(?=[\s._-]|$)/gi,'')
 const tags=$derived.by(()=>{
   const hints=new Map<string,string>()
   if(privacy)return hints
   const groups=new Map<string,Row[]>()
   for(const row of scan?.rows??[]){
     const key=family(row)
     if(!groups.has(key))groups.set(key,[])
     groups.get(key)!.push(row)
   }
   for(const group of groups.values()){
     if(group.length<2)continue
     const counts=new Map<string,number>()
     const key=(r:Row)=>normalized(r)+'/'+r.bytes
     for(const row of group)counts.set(key(row),(counts.get(key(row))??0)+1)
     const newest=group.reduce((a,b)=>normalized(a).localeCompare(normalized(b),undefined,{numeric:true})>0?a:b)
     for(const row of group){
       if(counts.get(key(row))!>1)hints.set(row.id,t('Possible copy'))
       else if(normalized(row)!==normalized(newest))hints.set(row.id,t('Possibly older'))
     }
   }
   return hints
 })
 const matches=$derived(searchMatcher(query))
 let visible=$derived((scan?.rows??[]).filter(r=>(category==='all'||r.category===category)&&matches(r.name))
    .sort((a,b)=>(grouped?family(a).localeCompare(family(b)):0)||(sort==='age'?b.ageDays-a.ageDays:sort==='name'?a.name.localeCompare(b.name):b.bytes-a.bytes)))
 let shown=$derived(visible.reduce((n,r)=>n+r.bytes,0))
 let chosen=$derived(new Set(selected))
 let selectedBytes=$derived(visible.filter(r=>chosen.has(r.id)).reduce((s,r)=>s+r.bytes,0))

 let custom=$state(false)
 async function runScan(pick=false){
   if(busy||disabled)return
   busy='sweeper';message='';selected=[];scan=undefined
   try{
     scan=await call<Scan>('sweeper.scan',pick?{minDays,minMb,pick:true}:{minDays,minMb})
     custom=pick
     selected=[]
   }catch(e){
     message=e===-32800?t('Cancelled'):t('Downloads scan unavailable.')
   }finally{busy=''}
 }

 async function quarantine(){
   if(busy||disabled||!scan||!selected.length)return
   busy='sweeper';message='';outcome=undefined
   try{
     const plan=await call<{planId:string}>('sweeper.prepare',{scanId:scan.scanId,ids:selected})
     const res=await call<Outcome>('sweeper.execute',{planId:plan.planId})
     if(res.declined){message=t('Cancelled');return}
     outcome=res
     selected=[]
     await badge()
     if(custom){scan=undefined;return}
     scan=await call<Scan>('sweeper.scan',{minDays,minMb})
   }catch(e){
     selected=[];scan=undefined
  if(!outcome)await badge()
  message=outcome?t('Operation unavailable. Check access and scan again.'):e===-32800?t('Cancelled'):t('Quarantine failed. Rescan and try again.')
   }finally{busy=''}
 }

 onMount(()=>{void runScan()})
</script>

<div class="heading">
 <h1><Download/>{t('Smart Downloads Sweeper')}</h1>
 <button class="primary" disabled={!!busy||disabled} onclick={()=>runScan()}><RefreshCw/>{t('Scan Downloads')}</button>
 <button disabled={!!busy||disabled} onclick={()=>runScan(true)}>{t('Choose folder')}</button>
</div>

<p>{t('Finds forgotten heavy installers (.exe, .msi, .msix), disc images (.iso, .img), and archives (.zip, .7z, .rar) in Downloads. Documents, photos, and projects are never listed. Selected items move strictly to reversible Quarantine.')}</p>

{#if message}<p role="status">{message}</p>{/if}
{#if outcome&&!outcome.declined}
 <article class="result" role="status">
 <p>{t('Quarantined · space is freed after permanent deletion')}</p>
  <ShieldCheck/>
  <div>
   <h2>{t('Moved to Quarantine: ')+size(outcome.bytes)}</h2>
   <div>{t('Files')}: {outcome.quarantined}{#if outcome.skipped>0}{' · '}{t('Skipped')}: {outcome.skipped}{/if}</div>
  </div>
  <button class="dismiss" aria-label={t('Dismiss')} title={t('Dismiss')} onclick={()=>outcome=undefined}><X/></button>
 </article>
{/if}

<div class="filters sweep-filters">
 {#if visible.length&&!selected.length}<button disabled={!!busy} onclick={()=>selected=visible.map(r=>r.id)}>{t('Select all')}</button>{/if}
 <input class="field" type="search" aria-label={t('Search')} disabled={privacy||!!busy} placeholder={t('Search')} bind:value={query} oninput={()=>selected=[]}/>
 <select aria-label={t('Sort by')} bind:value={sort}><option value="size">{t('Largest first')}</option><option value="age">{t('Oldest')}</option><option value="name">{t('Name')}</option></select>
 <label><input type="checkbox" role="switch" aria-checked={grouped} class="switch" disabled={privacy} bind:checked={grouped}/>{t('Group similar names')}</label>
 <select disabled={!!busy} bind:value={minDays} onchange={()=>runScan()} aria-label={t('Older than')}>
  <option value={30}>{t('Older than 30 days')}</option>
  <option value={60}>{t('Older than 60 days')}</option>
  <option value={90}>{t('Older than 90 days')}</option>
 </select>
 <select disabled={!!busy} bind:value={minMb} onchange={()=>runScan()} aria-label={t('Minimum size')}>
  <option value={50}>{t('≥ 50 MiB')}</option>
  <option value={200}>{t('≥ 200 MiB')}</option>
  <option value={500}>{t('≥ 500 MiB')}</option>
 </select>
 <select disabled={!!busy} onchange={()=>selected=[]} bind:value={category} aria-label={t('Type')}>
  <option value="all">{t('All types')}</option>
  <option value="installer">{t('Installers')}</option>
  <option value="image">{t('Disc images')}</option>
  <option value="archive">{t('Archives')}</option>
 </select>
 {#if scan?.rows.some(r=>r.category==='installer')}
  <button type="button" disabled={!!busy} onclick={()=>{category='installer';selected=[]}}>{t('Old installers')}</button>
 {/if}
 {#if scan}<small>{t('Scanned')} · {size(scan.inspectedBytes??scan.totalBytes)} → {t('After filters')} · {visible.length.toLocaleString(document.documentElement.lang)} · {size(shown)}</small>{/if}
</div>

{#if scan}
 <article class="list">
  {#each visible as r,i (r.id)}
   {#if grouped&&(i===0||family(visible[i-1])!==family(r))}<h3>{family(r)}</h3>{/if}
   <label class={{ similar: tags.has(r.id) }}>
    <input type="checkbox" disabled={!!busy} bind:group={selected} value={r.id}/>
    <div class="meta">
     <div class="row" style="gap:6px;flex-wrap:wrap">
      <strong>{r.name}</strong>
      <span class="pill-badge" style:--tone={r.category==='installer'?'var(--c-amber)':r.category==='image'?'var(--c-violet)':'var(--c-sky)'}>{r.ext}</span>
      {#if !privacy&&(r.category==='installer'||r.ext==='.zip')}
       <em>{r.match==='current'?t('Same or newer version installed'):r.match==='older'?t('Older version installed'):t('No confident match')}</em>
      {/if}
      {#if tags.has(r.id)}<em>{tags.get(r.id)}</em>{/if}
     </div>
     <small>{r.ageDays} {t('days old')} · {new Date(r.date).toLocaleDateString(document.documentElement.lang)}</small>
    </div>
    <b>{size(r.bytes)}</b>
   </label>
  {:else}
   {#if scan.rows.length>0&&(query.trim()||category!=='all')}
    <div class="empty-filter"><Illustration kind="search"/><div><p role="status">{t('No matches')}</p><button type="button" onclick={()=>{selected=[];query='';category='all'}}>{t('Reset')}</button></div></div>
   {:else}
    <p class="empty">{t('No forgotten installers, images, or heavy archives matching the current filter.')}</p>
   {/if}
  {/each}
 </article>
 {#if selected.length}
  <div class="action-dock sweep-dock">
   <div class="dock-start">
    <b>{t("Selected")} · {selected.length.toLocaleString(document.documentElement.lang)} · {size(selectedBytes)}</b>
    <button disabled={!!busy} onclick={()=>selected=[]}>{t('Clear')}</button>
   </div>
   <div class="dock-center">
    <button class="primary hero" disabled={!selected.length||!!busy} onclick={quarantine}>
     <ShieldCheck/>{t('Move to Quarantine')}
    </button>
   </div>
  </div>
 {/if}
{/if}

<style>
 .sweep-filters{position:sticky;z-index:3;top:0;background:color-mix(in srgb,var(--panel) 88%,transparent);backdrop-filter:blur(12px);padding:12px 14px;border:1px solid var(--hairline);border-radius:16px;box-shadow:0 8px 28px #0003;display:flex;flex-wrap:wrap;gap:8px;align-items:center}
 .sweep-filters .field{flex:1 1 175px}
 .sweep-filters select,.sweep-filters small{margin:0}
 .sweep-filters label{padding:4px}
 .sweep-filters small{flex:1 0 100%;font-size:13px}
 .similar em{color:var(--blue);font-style:normal;font-size:13px}
 .list h3{font-size:13px;color:var(--mint);overflow-wrap:anywhere}

 .heading>button{margin-left:auto}
 .meta{flex:1;min-width:0}
 .meta strong{display:block;font-size:15px;overflow-wrap:anywhere}
 .meta small{margin:2px 0 0}
 .empty{padding:18px 0}
 .empty-filter{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;padding:14px 0}
</style>
