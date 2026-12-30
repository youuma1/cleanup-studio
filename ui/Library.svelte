<script module lang="ts">
 type Game={id:string,source:string,name:string,path:string,bytes:number,workshop:number,shaders:number,played:string|null,partial:boolean}
 export type LibraryData={findings:{category:string,source:string,id:string,path:string,bytes:number,partial:boolean,eligible:boolean}[],games:Game[],gpu:number,skipped:number,folders:string[]}
</script>
<script lang="ts">
 import {onMount} from "svelte"
 import {ChevronLeft,ChevronRight,FolderPlus,Gamepad2,RefreshCw} from '@lucide/svelte'
 import {call} from './rpc'
 import {quantity} from './progress'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'
 let {badge,lang,privacy,t,size,query=$bindable(""),sort=$bindable("size"),data=$bindable(),busy=$bindable()}:{query?:string,sort?:string,data?:LibraryData,badge:()=>Promise<void>,lang:string,privacy:boolean,t:(a:string)=>string,size:(n:number)=>string,busy:string}=$props()
 onMount(()=>{if(!data)void load()})
 let error=$state(false),findingsOpen=$state(false),notice=$state(''),staleOnly=$state(false)
 function launcherTone(src:string){
  const k=src.toLowerCase()
  if(k.includes('steam'))return 'var(--c-sky)'
  if(k.includes('epic'))return 'var(--c-indigo)'
  if(k.includes('gog'))return 'var(--c-violet)'
  if(k.includes('xbox'))return 'var(--c-emerald)'
  return 'var(--c-amber)'
 }
 const colors=['var(--mint)','var(--blue)','#be88ec','#ec9b67','#db7198','#89b24c','#a0acbc']
 const weight=(x:Game)=>x.bytes+x.workshop+x.shaders
 const games=$derived(data?.games??[])
 const groups=$derived.by(()=>{
   const bytesByLauncher=new Map<string,number>()
   for(const game of games)bytesByLauncher.set(game.source,(bytesByLauncher.get(game.source)??0)+weight(game))
   return [...bytesByLauncher].map(([name,n])=>({name,n})).sort((a,b)=>b.n-a.n)
 })
 const total=$derived(groups.reduce((a,x)=>a+x.n,0))
 const dates=$derived(new Intl.DateTimeFormat(lang))
 function timestamp(game:Game){return game.played?Date.parse(game.played):NaN}
 function playedOn(game:Game){
   const time=timestamp(game)
   return Number.isFinite(time)?dates.format(time):t('Unknown')
 }
 const sorted=$derived.by(()=>{
   if(sort==='size')return [...games].sort((a,b)=>weight(b)-weight(a))
   return games.map(game=>({game,time:timestamp(game)}))
     .sort((a,b)=>(Number.isFinite(a.time)?a.time:Number.MAX_SAFE_INTEGER)-(Number.isFinite(b.time)?b.time:Number.MAX_SAFE_INTEGER))
     .map(({game})=>game)
 })
 const visible=$derived.by(()=>{
   const cutoff=Date.now()-90*86400000
   const base=staleOnly?sorted.filter(g=>{const ts=timestamp(g);return Number.isFinite(ts)&&ts<cutoff}):sorted
   if(!query.trim())return base
   const matches=searchMatcher(query)
   return base.filter(game=>matches(game.source+' '+(privacy?'':game.name)))
 })
 const pageSize=100
 let gameOffset=$state(0),findingOffset=$state(0)
 $effect(()=>{void visible;gameOffset=0})
 $effect(()=>{void data;findingOffset=0})
 const scanning=$derived(busy==='games')
 async function load(method='games',params={}){
   if(busy)return
   busy='games';error=false;notice='';data=undefined
   try{data=await call<LibraryData>(method,params)}
   catch(code){if(code===-32800)notice=t('Cancelled');else error=true}
   finally{busy=''}
 }
 async function moveFinding(id:string){
   if(busy||privacy)return
   busy='games';error=false;notice=''
   try{
     if(!await call<boolean>('games.move',{id})){notice=t('Cancelled');return}
     notice=t('Quarantined')
     data=undefined
     await badge()
     data=await call<LibraryData>('games')
   }catch(code){
     data=undefined
     await badge()
     if(code===-32800&&!notice)notice=t('Cancelled')
     else error=true
   }finally{busy=''}
 }
 const summary=$derived.by(()=>{
   const totals:Record<string,number>={'Installed games':0,'Steam Workshop':0,'Shader caches':data?.gpu??0,'Unmatched folders':0}
   for(const g of games){totals['Installed games']+=g.bytes;totals['Steam Workshop']+=g.workshop;totals['Shader caches']+=g.shaders}
   for(const f of data?.findings??[]){
     const key=f.category==='Orphaned Workshop'?'Steam Workshop':f.category
     if(key in totals&&key!=='Shader caches')totals[key]+=f.bytes
   }
   return Object.entries(totals)
 })
</script>
{#snippet pages(label:string,count:number,offset:number,turn:(offset:number)=>void)}
 {#if count>pageSize}
  <nav class="pages" aria-label={label}>
   <button aria-label={t('Previous page')} disabled={!offset} onclick={()=>turn(offset-pageSize)}><ChevronLeft/></button>
   <span role="status">{(offset+1).toLocaleString(lang)}–{Math.min(offset+pageSize,count).toLocaleString(lang)} / {count.toLocaleString(lang)}</span>
   <button aria-label={t('Next page')} disabled={offset+pageSize>=count} onclick={()=>turn(offset+pageSize)}><ChevronRight/></button>
  </nav>
 {/if}
{/snippet}
<div class="heading">
 <h1><Gamepad2/>{t('Games')}</h1>
 <div class="heading-actions">
  <button disabled={!!busy||privacy} onclick={()=>load('games.add')}><FolderPlus/>{t('Library folder')}</button>
  <button class="primary" data-library disabled={!!busy} aria-busy={scanning} onclick={()=>load()}><RefreshCw/>{t('Scan games')}</button>
 </div>
</div>
{#if notice}<p role="status">{notice}</p>{/if}
{#if error}<p role="alert">{t(notice?'Operation unavailable. Check access and scan again.':'Could not complete operation')}</p>{/if}
{#if scanning}
<article class="loading skeleton" role="status" aria-live="polite" aria-busy="true">
 <span class="spinner" aria-hidden="true"></span>
 <strong>{t('Scanning…')}</strong>
 <progress aria-label={t('Progress')}></progress>
</article>
{/if}
{#if data}
<details data-summary><summary>{t("Games")} + GPU · {size(total+data.gpu)} · {quantity(games.length,'game',lang,t)}</summary>
 <div class="legend">{#each summary as [key,value]}<div>{t(key)}<strong>{data.skipped?'≥ ':''}{size(value)}</strong></div>{/each}</div>
 <div class="row"><strong>{t("Games")} + GPU · {size(total+data.gpu)}</strong> · {quantity(games.length,'game',lang,t)} <small>{t('Skipped')} · {data.skipped}</small></div>
 <div class="bar"><div style:flex={data.gpu} style:background="var(--blue)"></div>{#each groups as g,i}<div style:flex={g.n} style:background={colors[i%7]}></div>{/each}</div>
 <div class="legend"><span><i style:background="var(--blue)"></i>GPU · {size(data.gpu)}</span>{#each groups as g,i}<span><i style:background={colors[i%7]}></i>{g.name} · {size(g.n)}</span>{/each}</div>
 <p>{t("Shader caches")} · GPU + {t("Games")} — {t('Clearing shader caches forces recompilation. Uninstall games in the launcher.')}</p>
 {#if !privacy}{#each data.folders as path,index}<div class="row">{path}<button disabled={!!busy} onclick={()=>load('games.remove',{index})}>{t('Forget folder')}</button></div>{/each}{/if}
</details>
{#if data.findings.length}
 <details bind:open={findingsOpen}><summary>{t('Folders')} · {data.findings.length}</summary>
 {#if findingsOpen}
 <p>{t('Check for mods, saves and manual installs.')}</p>
 {@render pages(t('Folders'),data.findings.length,findingOffset,n=>findingOffset=n)}
 {#each data.findings.slice(findingOffset,findingOffset+pageSize) as f (f.id)}
 <article class="game">
  <div class="finding-main"><strong>{t(f.category)}</strong> {f.source}
   {#if !privacy}<p class="game-path" title={f.path}>{f.path}</p>{/if}</div>
  <b class="bytes">{f.partial?'≥ ':''}{size(f.bytes)}</b>
  {#if !privacy}<div><button disabled={!!busy} onclick={()=>call('games.open',{id:f.id}).catch(()=>error=true)}>{t('Open in Explorer')} ↗</button>
   {#if f.eligible}<button disabled={!!busy} onclick={()=>moveFinding(f.id)}>{t('Move to Quarantine')}</button>{:else}<small>{t('Read only')}</small>{/if}</div>{/if}
 </article>
 {/each}
 {/if}
 </details>
{/if}
<div class="heading game-search"><input type="search" class="field" aria-label={t('Find a game or launcher')} placeholder={t('Find a game or launcher')} bind:value={query}/>
<button type="button" class={{ active: staleOnly }} aria-pressed={staleOnly} onclick={()=>staleOnly=!staleOnly}>{t('Unplayed > 90 days')}</button>
<select aria-label={t('Sort by')} bind:value={sort}><option value="size">{t('Largest first')}</option><option value="age">{t('Oldest played first')}</option></select></div>
{@render pages(t('Games'),visible.length,gameOffset,n=>gameOffset=n)}
{#each visible.slice(gameOffset,gameOffset+pageSize) as g (g.id)}
 {const w=$derived(weight(g))}
 {const sharePct=$derived(total>0?Math.max(0,Math.min(100,Math.round(100*w/total))):0)}
 {const gamePct=$derived(w>0?100*g.bytes/w:100)}
 {const wsPct=$derived(w>0?100*g.workshop/w:0)}
 {const shPct=$derived(w>0?100*g.shaders/w:0)}
 <article class="game">
  <span class="game-badge" style:--tone={launcherTone(g.source)} aria-hidden="true">{g.source.slice(0,2).toUpperCase()}</span>
  <div class="game-main">
   <div class="row" style="gap:8px;flex-wrap:wrap;margin-top:0"><strong>{privacy?'••••':g.name}</strong><span class="pill-badge" style:--tone={launcherTone(g.source)}>{g.source}</span></div>
   <span>{t('Last played')} · {playedOn(g)}</span>
   {#if !privacy}<p class="game-path" title={g.path}>{g.path}</p>{/if}
   <div class="game-share" aria-hidden="true" title={sharePct+'%'}>
    <div class="game-share-fill" style:width={Math.max(sharePct,w>0?3:0)+'%'}>
     <i style:width={gamePct+'%'} style:background={launcherTone(g.source)}></i>
     {#if g.workshop>0}<i style:width={wsPct+'%'} style:background="var(--c-amber)"></i>{/if}
     {#if g.shaders>0}<i style:width={shPct+'%'} style:background="var(--blue)"></i>{/if}
    </div>
   </div>
  </div>
  <div class="game-end">
   <div class="game-sizes">
    <strong>{g.partial?'≥ ':''}{size(w)}</strong>
    <span class="game-parts">
     <span><em class="dot" style:background={launcherTone(g.source)}></em>{t('Game')} {size(g.bytes)}</span>
     {#if g.source==='Steam'||g.workshop>0}<span><em class="dot" style:background="var(--c-amber)"></em>Workshop {size(g.workshop)}</span>{/if}
     {#if g.source==='Steam'||g.shaders>0}<span><em class="dot" style:background="var(--blue)"></em>{t('Shaders')} {size(g.shaders)}</span>{/if}
    </span>
   </div>
   {#if !privacy}<button disabled={!!busy} onclick={()=>call('games.open',{id:g.id}).catch(()=>error=true)}>{t('Open in Explorer')} ↗</button>{/if}
  </div>
 </article>
{:else}
 {#if games.length&&(query.trim()||staleOnly)}
  <article class="empty-filter"><Illustration kind="search"/><div><p role="status">{t('No matches')}</p><button type="button" onclick={()=>{query='';staleOnly=false}}>{t('Reset')}</button></div></article>
 {:else}<p>{t('No games found')}</p>{/if}
{/each}
{/if}
<style>
 .pages{display:flex;align-items:center;gap:12px;margin:12px 0}.pages button{display:inline-grid;place-items:center;min-width:40px}
 .game-search .field{flex:1 1 200px;width:auto}.legend:first-child{align-items:stretch}.game-search select{margin:0}
 details{margin-top:6px}summary{font-weight:600;padding:4px 8px}.legend>div{padding:10px 12px;border-radius:12px;background:var(--surface-recessed);border:1px solid var(--hairline)}.row{margin-top:12px}
 .bar,.legend,.legend span,.game{display:flex;align-items:center;gap:12px}
 .bar{margin:16px 0;border-radius:999px;overflow:hidden;gap:2px;background:var(--surface-recessed);padding:2px}.bar div{height:14px;border-radius:3px}
 .bar div:first-child{border-radius:999px 3px 3px 999px}.bar div:last-child{border-radius:3px 999px 999px 3px}.bar div:only-child{border-radius:999px}
 .legend{flex-wrap:wrap;font-weight:600}.legend>div{flex:1 1 130px;overflow-wrap:anywhere}.game{flex-wrap:wrap;justify-content:space-between;margin-bottom:4px;padding:9px 16px;font-size:13px;color:var(--muted);overflow-wrap:anywhere}
 .game strong{color:var(--ink);margin-bottom:2px}.game p{margin:3px 0 0;font-size:12.5px}.game button{color:var(--mint);background:var(--tint);padding:7px 13px;border-radius:999px;font-size:12.5px;font-weight:600}
 .game-main,.finding-main{flex:1 1 260px;min-width:0}
 .game-path{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:100%}
 .game-badge{flex:none;display:grid;place-items:center;width:40px;height:40px;border-radius:12px;font-size:12px;font-weight:700;background:color-mix(in srgb,var(--tone,var(--mint)) 16%,var(--surface-recessed));color:var(--tone,var(--mint));border:1px solid color-mix(in srgb,var(--tone,var(--mint)) 28%,transparent)}
 .game-share{height:5px;border-radius:99px;background:var(--surface-recessed);overflow:hidden;margin-top:8px;max-width:240px}
 .game-share-fill{display:flex;height:100%;border-radius:99px;overflow:hidden;gap:1px}
 .game-share-fill i{display:block;height:100%;min-width:2px}
 .game-end{display:flex;align-items:center;gap:14px;flex-wrap:wrap;margin-left:auto}
 .game-sizes{text-align:right}
 .game-sizes strong{justify-content:flex-end;font-size:16px}
 .game-parts{display:flex;flex-wrap:wrap;justify-content:flex-end;gap:4px 10px;font-size:12px}
 .game-parts span{display:inline-flex;align-items:center;gap:4px}
 .dot{display:inline-block;width:6px;height:6px;border-radius:50%;flex:none}
 .bytes{min-width:110px;text-align:right;color:var(--ink)}.game>div{min-width:0;max-width:100%}
 .loading{display:flex;align-items:center;gap:12px;margin:12px 0;padding:14px 18px}
 .empty-filter{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;margin-top:8px}
 .loading progress{flex:1;min-width:100px}
 .spinner{width:18px;height:18px;border-radius:50%;border:2px solid var(--line);border-top-color:var(--mint);animation:spin .8s linear infinite;flex:none}
 @keyframes spin{to{transform:rotate(360deg)}}
 @media(prefers-reduced-motion:reduce){.spinner{animation:none}}
</style>
