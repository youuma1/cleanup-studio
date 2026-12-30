<script lang="ts">
 import Share from "./Share.svelte"
 import {TrendingUp,TrendingDown,FolderPlus,FolderMinus,ChevronRight} from '@lucide/svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'
 import {quarantineSize} from './format'

 type NodeRef={id:string,name:string,bytes:number,files?:number,delta?:number,fresh?:boolean,self?:number,folder?:boolean}
 type ChangeEntry={destination:string,alias:string,path:string,name:string,currentBytes:number,previousBytes:number,deltaBytes:number,kind:string,nodeId?:string|null,trail?:NodeRef[]|null}
 type ChangeReport={
  status:'ready'|'missing'|'single'|'none'|'insufficientWindow',
  mode:'last'|'7d'|'30d',
  availableModes:string[],
  rootPath:string,
  latestUtc:string|null,
  baselineUtc:string|null,
  latestTotalBytes:number,
  baselineTotalBytes:number,
  logicalDeltaBytes:number,
  volumeFreeDeltaBytes:number|null,
  quarantineBytes:number,
  quarantineCount:number|null,
  otherDeltaBytes:number,
  grown:ChangeEntry[],
  shrunk?:ChangeEntry[],
  newFolders:ChangeEntry[],
  removedFolders:ChangeEntry[]
 }

 let {onCount,privacy,size,disabled=false,refreshKey=0,onOpenBranch,onSafeActions}:{
  onCount?:(value:number|null)=>void,
  privacy:boolean,
  size:(n:number)=>string,
  disabled?:boolean,
  refreshKey?:number,
  onOpenBranch?:(trail:NodeRef[])=>void,
  onSafeActions:(route:string,trail?:NodeRef[]|null)=>void
 }=$props()

 let mode=$state<'last'|'7d'|'30d'>('last')
 let report=$state<ChangeReport>()
 let loading=$state(false)
 let error=$state('')
 let quarantineCount=$derived(report?.quarantineCount??null)
 let quarantineBytes=$derived(report?.quarantineBytes??0)
 let quarantineLabel=$derived(quarantineCount===null?t('Unknown'):quarantineSize(quarantineBytes,quarantineCount,document.documentElement.lang,t))

 function signed(n:number){return (n>0?'+':n<0?'−':'')+size(Math.abs(n))}

 let generation=0
 async function load(nextMode:typeof mode,request:number){
   loading=true
   error=''
   try{
    const result=await call<ChangeReport>('disk.changes',{mode:nextMode})
    if(request===generation){report=result;onCount?.(result.quarantineCount)}
   }catch(code){
    if(request===generation){report=undefined;error=code===-32800?t('Cancelled'):t('Operation unavailable or failed')}
   }finally{if(request===generation)loading=false}
 }

 $effect(()=>{
  void refreshKey
  if(!disabled)void load(mode,++generation)
  else loading=false
  return ()=>{generation++}
 })
</script>

{#if report}
<article class={['changes', { compact: report.status==='missing'||report.status==='none'||report.status==='single' }]}>
 <div class="head">
  <div>
   <h2><TrendingUp/>{t('Where did my space go?')}</h2>
   {#if report.rootPath}
    <small class="scope-meta">{privacy?'••••':report.rootPath}{#if report.baselineUtc&&report.latestUtc}{' · '}{new Date(report.baselineUtc).toLocaleDateString(document.documentElement.lang)} → {new Date(report.latestUtc).toLocaleDateString(document.documentElement.lang)}{:else if report.latestUtc}{' · '}{new Date(report.latestUtc).toLocaleDateString(document.documentElement.lang)}{/if}</small>
   {/if}
  </div>
  {#if report.status!=='missing'&&report.status!=='none'&&report.status!=='single'}
  <div class="controls">
   <div class="segmented">
    {#each [['last',t('Since last run')],['7d',t('7 days')],['30d',t('30 days')]] as [key,label]}
     <button
      class={{ active: mode===key }}
      aria-pressed={mode===key} disabled={disabled||loading||(!report.availableModes.includes(key)&&key!==mode)}
      onclick={()=>mode=key as typeof mode}>{label}</button>
    {/each}
   </div>
   <Share mode="changes" bytes={report.logicalDeltaBytes}/>
  </div>
  {/if}
 </div>

 {#if report.status==='none'}
  <p>{t('No saved folder snapshots yet. Analyze a folder to save a baseline snapshot.')}</p>
 {:else if report.status==='missing'}
  <p>{t('Source folder deleted')}</p>
  <button {disabled} onclick={()=>onSafeActions('new-disk')}>{t('New X-Ray')}</button>
 {:else if report.status==='single'}
  <p>{t('One saved snapshot found. Scan the same folder again to compare.')}</p>
 {:else if report.status==='insufficientWindow'}
  <p>{t('Not enough snapshot history for this time window yet.')}</p>
 {:else}
  <div class="metrics">
   <div>
    <small>{t('Logical folder change')}</small>
    <b class={{ grow: report.logicalDeltaBytes>0 }}>{signed(report.logicalDeltaBytes)}</b>
   </div>
   {#if report.volumeFreeDeltaBytes!==null}
    <div>
     <small>{t('Actual volume free space change')}</small>
     <b>{signed(report.volumeFreeDeltaBytes)}</b>
    </div>
   {/if}
   <div>
    <small>{t('Quarantine')}{#if quarantineCount!==null&&quarantineCount>0}{' · '}{quarantineCount}{/if}</small>
    <b>{quarantineLabel}</b>
   </div>
  </div>
  <p class="note">{t('Logical folder totals exclude double-counting nested subfolders and can differ from actual free space due to system files, shadow copies, compression, or Quarantine.')} {t('Shared links may save no space.')}</p>

  {#if report.grown.length}
   <h3>{t('Largest growth')}</h3>
   <div class="rows">
    {#each report.grown as item}
     <div class="row-item">
      <button class="link" disabled={disabled||loading} onclick={()=>item.destination==="disk"&&item.trail&&onOpenBranch?onOpenBranch(item.trail):onSafeActions(item.destination,item.trail)}>
       <span>{privacy?item.alias:item.name}</span>
       <small>{privacy?'••••':item.path}</small>
       <em class="plus">{signed(item.deltaBytes)}</em>
       <b>{size(item.currentBytes)}</b>
       <ChevronRight/>
      </button>
     </div>
    {/each}
   </div>
  {/if}

  {#if report.shrunk?.length}
   <h3><TrendingDown/>{t('Largest decrease')}</h3>
   <div class="rows">
    {#each report.shrunk as item}
     <div class="row-item">
      <button class="link" disabled={disabled||loading} onclick={()=>item.destination==="disk"&&item.trail&&onOpenBranch?onOpenBranch(item.trail):onSafeActions(item.destination,item.trail)}>
       <span>{privacy?item.alias:item.name}</span>
       <small>{privacy?'••••':item.path}</small>
       <em class="minus">{signed(item.deltaBytes)}</em>
       <b>{size(item.currentBytes)}</b>
       <ChevronRight/>
      </button>
     </div>
    {/each}
   </div>
  {/if}

  {#if report.newFolders.length||report.removedFolders.length}
   <p class="note">{t('Snapshots retain a limited set of folders. A missing entry cannot confirm deletion or free space.')}</p>
  {/if}

  {#if report.newFolders.length}
   <h3><FolderPlus/>{t('Only in the latest snapshot')}</h3>
   <div class="rows">
    {#each report.newFolders as item}
     <div class="row-item">
      <button class="link" disabled={disabled||loading} onclick={()=>item.destination==="disk"&&item.trail&&onOpenBranch?onOpenBranch(item.trail):onSafeActions(item.destination,item.trail)}>
       <span>{privacy?item.alias:item.name}</span>
       <small>{privacy?'••••':item.path}</small>
       <b>{size(item.currentBytes)}</b>
       <ChevronRight/>
      </button>
     </div>
    {/each}
   </div>
  {/if}

  {#if report.removedFolders.length}
   <h3><FolderMinus/>{t('Only in the earlier snapshot')}</h3>
   <div class="rows">
    {#each report.removedFolders as item}
     <div class="row-item static">
      <span>{privacy?item.alias:item.name}</span>
      <small>{privacy?'••••':item.path}</small>
      <b>{size(item.previousBytes)}</b>
     </div>
    {/each}
   </div>
  {/if}

  {#if report.otherDeltaBytes!==0}
   <div class="other">
    <span>{t('Other / unexplained changes')}</span>
    <b>{signed(report.otherDeltaBytes)}</b>
   </div>
  {/if}
 {/if}
</article>
{/if}
{#if !report&&error}
 <article class="changes"><p role="alert">{error}</p><button {disabled} onclick={()=>load(mode,++generation)}>{t('Refresh')}</button></article>
{:else if loading&&!report}
 <article class="changes" role="status">{t('Working…')}</article>
{/if}

<style>
 .changes{margin:12px 0;padding:18px 22px}
 .head{display:flex;align-items:flex-start;justify-content:space-between;gap:12px;flex-wrap:wrap;margin-bottom:12px}
 .head h2{margin:0;font-size:18px;display:flex;align-items:center;gap:8px}
 .scope-meta{display:block;margin-top:4px;font-size:12.5px;color:var(--muted);overflow-wrap:anywhere}
 .minus{color:var(--mint);font-style:normal;font-weight:600;white-space:nowrap}
 .controls{display:flex;align-items:center;gap:6px;flex-wrap:wrap}
 .metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:10px;margin:10px 0}
 .metrics div{padding:12px 14px;border:1px solid var(--hairline);border-radius:12px;background:var(--surface-recessed)}
 .metrics small{display:block;margin-bottom:4px}
 .metrics b{font-size:18px;color:var(--ink)}
 .metrics b.grow{color:var(--blue)}
 .note{font-size:13px;color:var(--muted);margin:6px 0 12px}
 h3{display:flex;align-items:center;gap:6px;font-size:14px;color:var(--mint);margin:14px 0 6px}
 .rows{display:flex;flex-direction:column;border-top:1px solid var(--hairline)}
 .row-item{border-bottom:1px solid var(--hairline)}
 .link,.row-item.static{width:100%;display:flex;align-items:center;gap:10px;padding:10px 6px;text-align:left;color:var(--ink);font-weight:500;background:transparent;border-radius:8px}
 .link:disabled{opacity:1;cursor:default}
 .link span,.static span{font-weight:600;white-space:nowrap}
 .link small,.static small{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--muted);margin:0}
 .link em{font-style:normal;color:var(--muted);white-space:nowrap}
 .link em.plus{color:var(--mint);font-weight:600}
 .link b,.static b{min-width:86px;text-align:right;white-space:nowrap}
 .other{display:flex;justify-content:space-between;align-items:center;margin-top:12px;padding:10px 12px;border-radius:10px;background:var(--hover);font-size:14px}
 .changes.compact{padding:10px 14px;font-size:13px}
 .compact p{margin:4px 0}
</style>
