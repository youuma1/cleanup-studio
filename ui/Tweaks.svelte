<script lang="ts">
 import {confirmationKeys} from './confirmation'
 import {onMount,tick} from 'svelte'
 import {call,demo} from './rpc'
 import {t} from './locale.svelte'
 import {labelsFor,tweakIds} from './labels'
 import {searchMatcher} from './command-search'
 import TweakPreview from './TweakPreview.svelte'
 type ExecuteResult={done:number,results:{id:string,status:string}[]}
 type Change={path:string,kind:string,now:string,next:string,before:string}
 type Preview={id:string,conflict?:boolean,diff:Change[]|null}
 type Row=Preview & {category:string,scope:string,refresh:string,user:string,machine:string,on:boolean,saved:boolean,
  blocked:boolean,reason:string,conflict:boolean,drift:boolean,buildChanged:boolean,stage:string}
 let {privacy,focusNonce=0,presetKey='',presetNonce=0,busy=$bindable(),query=$bindable()}:{privacy:boolean,focusNonce?:number,presetKey?:string,presetNonce?:number,busy:string,query:string}=$props()
 $effect(()=>{if(focusNonce){group='';filter=''}})
 const labels=$derived(labelsFor(t))
 const groups=['Explorer','Taskbar','Input','Start & privacy','Windows AI diagnostics']
 const filters=['Zero UAC','With history','Drift','After Windows update','Unavailable','Selected','Caution']
 const presets=['Clean & Safe','Windows 11 Classic','Performance & Visuals','Fewer recommendations','Developer','Gaming & Speed','Undo my changes']
 const sets:string[][]=[
  ['extensions','explorer.launchToPc','explorer.noSyncAds','privacy.noTips','privacy.noLockTips','privacy.noFinishSetupNag'],
  ['explorer.classicMenu','explorer.compactMode','explorer.noClipchampMenu','taskbar.alignLeft','taskbar.hideWidgets','taskbar.hideTaskView','taskbar.hideSearch','taskbar.hideCopilotButton'],
  ['ux.snappyMenus','ux.disableTransparency','ux.bestPerformanceVisuals','explorer.separateProcess','gaming.disableGameDvr'],
  ['explorer.searchHistory','start.section','start.sites','spotlight.thirdParty','privacy.tailored','privacy.advertisingId','privacy.noTips','privacy.noLockTips','privacy.noConsumerFeatures','privacy.noFeedbackPrompts','privacy.noFinishSetupNag','privacy.noSearchHighlights'],
  ['extensions','hidden','explorer.fullPath','explorer.classicMenu','explorer.statusBar','explorer.noSharingWizard','explorer.separateProcess','taskbar.endTask','taskbar.lastActiveClick','taskbar.clockSeconds'],
  ['input.noMouseAccel','input.noStickyKeysPrompt','input.noFilterKeysPrompt','input.noToggleKeysPrompt','gaming.disableGameDvr','gaming.hideGameBarTips','ux.snappyMenus']
 ]
 const quickProfiles:[string,string,string[]][]=[
  ['clean','Clean & Safe',sets[0]],
  ['dev','Developer',sets[4]],
  ['gaming','Gaming & Speed',sets[5]],
  ['privacy','Fewer recommendations',sets[3]],
  ['minimal','Minimalism',['explorer.compactMode','explorer.noSyncAds','explorer.noRecentFiles','taskbar.hideTaskView','taskbar.hideSearch','taskbar.hideWidgets','taskbar.noBadges','taskbar.hideCopilotButton']],
  ['battery','Laptop & Battery',['ux.disableTransparency','ux.bestPerformanceVisuals','taskbar.hideWidgets','privacy.noTips','privacy.noLockTips','privacy.noSearchHighlights','gaming.disableGameDvr']]
 ]
 let appliedPresetNonce=0
 $effect(()=>{
  if(presetNonce&&presetNonce!==appliedPresetNonce&&rows.length&&presetKey){
   const hit=quickProfiles.find(([k])=>k===presetKey)
   if(hit){appliedPresetNonce=presetNonce;select(hit[2])}
  }
 })
 let rows=$state<Row[]>([]),picked=$state<string[]>([]),undo=$state(false),group=$state(''),filter=$state('')
 let notice=$state(''),profile=$state(''),feedback=$state(''),refresh=$state(false)
 let dialog:HTMLDialogElement
 let plan=$state<{planId:string,rows:Preview[]}>()
 const ai=(x:Row)=>x.scope!=='Hkcu'
 const category=(x:Row)=>ai(x)?groups[4]:x.category==='Privacy'?groups[3]:x.category
 const review=(x:Row)=>x.conflict||!!x.reason||x.saved&&!x.on&&!x.drift
 const available=(x:Row)=>!x.blocked&&!x.on
 const statusKey=(x:Row)=>x.conflict?'Conflict':x.reason?'Unavailable':x.on?'Applied':x.drift?'Drift':'Default'
 const effectMap:Record<string,string>={
  'input.focusScroll':'input.focusScroll.effect',
  'explorer.showAllFolders':'explorer.showAllFolders.effect',
  'explorer.ntfsColor':'explorer.ntfsColor.effect',
  'extensions':'Check the real file suffix',
  'hidden':'Includes AppData',
  'explorer.launchToPc':'Open drives with Win+E',
  'explorer.searchHistory':'Stop saving recent queries',
  'explorer.classicMenu':'Restore full Windows 10 right-click menu',
  'explorer.compactMode':'Tighter spacing in Explorer lists',
  'explorer.fullPath':'Show full folder path in title bar',
  'explorer.noSyncAds':'Hide OneDrive sync banners in Explorer',
  'explorer.noRecentFiles':'Stop showing recent and frequent items',
  'explorer.showEmptyDrives':'Show removable drives even when empty',
  'explorer.noClipchampMenu':'Remove Edit with Clipchamp from right-click menu',
  'explorer.statusBar':'Always show item count and size bar at bottom',
  'explorer.noCheckBoxes':'Hide hover selection check boxes on file icons',
  'explorer.separateProcess':'Isolate Explorer windows so one hang does not crash shell',
  'explorer.noSharingWizard':'Use full security and permissions sharing tab',
  'explorer.expandToCurrent':'Automatically highlight active folder in left tree',
  'taskbar.endTask':'Force quit from the context menu',
  'taskbar.alignLeft':'Move Start and pinned icons',
  'taskbar.lastActiveClick':'Skip grouped previews',
  'ux.disableShake':'Keep other windows open',
  'taskbar.clockSeconds':'Display live seconds in system clock',
  'taskbar.hideTaskView':'Hide Task View button from taskbar',
  'taskbar.hideSearch':'Hide Search box from taskbar',
  'taskbar.hideWidgets':'Hide Widgets button from taskbar',
  'ux.snappyMenus':'Faster popup menus and minimize animation',
  'ux.disableTransparency':'Turn off acrylic and mica blur to reduce GPU load',
  'ux.bestPerformanceVisuals':'Disable taskbar and listview selection animations',
  'ux.fastShutdown':'Shorten wait timeout for hung apps at sign-out',
  'ux.jpegWallpaperQuality':'Keep 100% uncompressed desktop wallpaper quality',
  'taskbar.noBadges':'Hide unread counter badges on taskbar icons',
  'taskbar.hideCopilotButton':'Remove Copilot button from taskbar',
  'input.noMouseAccel':'Reset both acceleration thresholds',
  'input.noStickyKeysPrompt':'Disable five Shift presses only',
  'gaming.disableGameDvr':'Disable background Xbox Game Bar capture',
  'input.noFilterKeysPrompt':'Disable holding Right Shift prompt',
  'gaming.disableFsoGlobal':'Prefer low-latency exclusive fullscreen mode in games',
  'gaming.hideGameBarTips':'Stop Xbox Game Bar startup tips and controller overlay',
  'input.noToggleKeysPrompt':'Disable five-second NumLock beep shortcut',
  'input.printScreenSnip':'Open Snipping Tool directly with Print Screen key',
  'start.section':'Depends on Windows edition',
  'start.sites':'No links based on browsing history',
  'spotlight.thirdParty':'Limit partner content',
  'privacy.tailored':'Diagnostic collection stays unchanged',
  'privacy.advertisingId':'Prevent apps from using advertising ID',
  'privacy.noTips':'Hide Windows tips and app suggestions',
  'privacy.noLockTips':'Hide fun facts and tips on lock screen',
  'privacy.noConsumerFeatures':'Stop automatic installation of promoted Store apps',
  'privacy.noFeedbackPrompts':'Stop Windows feedback survey popups',
  'privacy.noFinishSetupNag':'Disable post-update full-screen account setup nag',
  'privacy.noSearchHighlights':'Hide daily web illustrations in Search box'
 }
 const tweakEffect=(x:Row)=>t(effectMap[x.id]||'Policy only')
 const description=(x:Row)=>[tweakEffect(x),category(x),x.refresh,x.reason].filter((v,i,a)=>v&&a.indexOf(v)===i).map(k=>t(k)).join(' · ')
 const saved=$derived(rows.filter(x=>x.saved))
 const desired=$derived(saved.filter(x=>x.stage))
 const matches=$derived(searchMatcher(query))
 const caution=(x:Row)=>['ux.fastShutdown','gaming.disableFsoGlobal','taskbar.endTask','explorer.noSharingWizard','gaming.disableGameDvr'].includes(x.id)
 const pickedIds=$derived(new Set(picked))
 const visible=$derived(rows.filter(x=>{
  if(group&&group!==category(x))return false
  if(filter&&![!ai(x),x.saved,x.drift,x.buildChanged,!!x.reason&&!ai(x),pickedIds.has(x.id),caution(x)][filters.indexOf(filter)])return false
  return matches([x.id,labels[x.id],description(x),privacy?'':x.diff?.map(d=>d.path.split('\\').pop()).join(' ')].join(' '))
 }))
 const hidden=$derived(picked.length-visible.filter(x=>pickedIds.has(x.id)).length)
 let filterSelect:HTMLSelectElement
 function revealPicked(){
  query='';group='';filter='Selected'
  filterSelect.focus()
 }
 const repair=$derived(rows.filter(x=>x.drift&&available(x)&&picked.includes(x.id)).map(x=>x.id))
 const value=(s:string)=>!s||s==='invalid'||s==='unavailable'?t('Unavailable'):s==='denied'?t('Access denied'):s.startsWith('missing')||s==='Unavailable'?t(s):s
 function clear(){if(filter==='Selected')filter='';picked=[];undo=false;feedback=''}
 function select(ids:string[]){
  clear()
  picked=rows.filter(x=>ids.includes(x.id)&&available(x)).map(x=>x.id)
  if(ids.length>picked.length)feedback=t('Skipped')+' · '+ids.filter(id=>!picked.includes(id)).map(id=>labels[id]).join(', ')
 }
 function preset(index:number){
  if(index===6){clear();picked=saved.map(x=>x.id);undo=!!picked.length}
  else select(sets[index])
 }
 async function run(fn:()=>Promise<void>){
  if(busy)return
  busy='hub';notice=''
  try{await fn()}catch(code){notice=code===-32800?t('Cancelled'):t('Operation unavailable or failed')}
  finally{busy=''}
 }
 async function load(method='list'){
  rows=await call<Row[]>('tweaks.'+method)
  picked=picked.filter(id=>rows.some(x=>x.id===id&&(undo?x.saved:available(x))))
  if(!picked.length){undo=false;if(filter==='Selected')filter=''}
 }
 onMount(()=>{void tick().then(()=>run(()=>load()))})
 async function transfer(output:boolean){
  feedback=''
  try{
   if(output)profile=(await call<{profile:string}>('tweaks.export',{ids:picked})).profile
   else select((await call<{ids:string[]}>('tweaks.import',{profile})).ids)
  }catch{
   feedback=t('Invalid profile')
   if(!output&&profile.length<=32768)try{
    const ids=JSON.parse(profile)?.ids
    if(Array.isArray(ids)&&ids.some(id=>!tweakIds.includes(id)||id.startsWith('ai.')))feedback=t('Unknown ID')
   }catch{}
  }
 }
 let reversing=$state(false)
 function prepare(ids:string[],back=false){
  return run(async()=>{
   reversing=back
   plan=await call('tweaks.prepare',{action:back?'undo':'apply',ids})
   await tick()
   dialog.showModal()
   dialog.scrollTop=0
  })
 }
 function confirm(){
  dialog.close()
  return run(async()=>{
   try{
    const {done,results}=await call<ExecuteResult>('tweaks.execute',{planId:plan!.planId,confirmed:true})
    notice=t('Completed')+' · '+done+' / '+results.length
    for(const {id,status} of results){
     if(['ok','retained'].includes(status)&&rows.some(x=>x.id===id&&x.refresh==='ExplorerRefresh'))refresh=true
     if(!['ok','unchanged'].includes(status))notice+=' · '+labels[id]+' — '+t(status==='retained'?'Key retained':status==='conflict'?'Conflict':'Failed')
    }
    clear()
   }finally{plan=undefined;await load('recheck')}
  })
 }
</script>

{#snippet registryPath(path:string)}
 {#each path.split('\\') as part,i}{#if i}\<wbr/>{/if}{part}{/each}
{/snippet}

{#snippet diff(row:Preview,back=false)}
 {#if privacy||!row.diff}{t('Privacy Mode')}
 {:else}
  {#each row.diff as d}
   <code>{@render registryPath(d.path)} · {d.kind}</code>
   <b>{t('Now')} · {value(d.now)} → {t('Next value')} · {value(d.next)}</b>
   {#if !back}<div>{t('Undo restores')} · {value(d.before)}</div>{/if}
  {/each}
 {/if}
{/snippet}

<article class="overview">
 <div class="line overview-head">
  {#if desired.length}
  <span class="positive">{t('Matching')} · {desired.filter(x=>x.on&&!review(x)).length}</span>
  <span>{t('Drift')} · {desired.filter(x=>x.drift).length}</span>
  <span>{t('Needs review')} · {desired.filter(review).length}</span>
  {#if desired.some(x=>x.buildChanged)}<b>{t('After Windows update')} · {desired.filter(x=>x.buildChanged).length}</b>{/if}
  {/if}
  <div class="overview-tools">
   {#if repair.length}<button class="active" disabled={undo} onclick={()=>prepare(repair)}>{t('Restore selected')} · {repair.length}</button>{/if}
   <button onclick={()=>run(()=>load('recheck'))}>{t('Recheck')}</button>
   {#if demo}<button onclick={()=>run(()=>load('simulate'))}>{t('Simulate Windows update')}</button>{/if}
  </div>
 </div>
 <div class="line filter-bar">
  <input class="field search-field" data-search aria-label={t('Search')} type={privacy?'password':'search'} placeholder={t('Search')} bind:value={query}/>
  <select aria-label={t('Category')} bind:value={group}><option value="">{t('All')}</option>{#each groups as g}<option value={g}>{t(g)}</option>{/each}</select>
  <select bind:this={filterSelect} aria-label={t('Filter')} bind:value={filter}><option value="">{t('Filter')}</option>{#each filters as f}<option value={f} disabled={f==='Selected'&&!picked.length}>{t(f)}{f==='Selected'?' · '+picked.length:''}</option>{/each}</select>
  <select aria-label={t('Profile')} onchange={e=>{preset(e.currentTarget.selectedIndex-1);e.currentTarget.selectedIndex=0}}>
   <option disabled selected>{t('Profile')}</option>{#each presets as p}<option>{t(p)}</option>{/each}
  </select>
 </div>
 {#if rows.length}
 <div class="profile-strip" role="group" aria-label={t('Quick profiles')}>
  {#each quickProfiles as [key,labelKey,ids] (key)}
   {const onCount=$derived(rows.filter(r=>ids.includes(r.id)&&r.on).length)}
   {const remCount=$derived(rows.filter(r=>ids.includes(r.id)&&available(r)).length)}
   <button type="button" class="profile-chip" disabled={!!busy||!remCount} onclick={()=>select(ids)}>
    <b>{t(labelKey)}</b>
    <small>{onCount}/{ids.length}</small>
   </button>
  {/each}
 </div>
 {/if}
 <div class="overview-meta">
  <details class="json-panel">
   <summary>{t('Profile')} · JSON</summary>
   <textarea aria-label="JSON" rows="3" maxlength="32769" bind:value={profile}></textarea>
   <div class="line">
    <button onclick={()=>run(()=>transfer(false))}>{t('Import preset')}</button>
    <button disabled={!picked.length||undo} onclick={()=>run(()=>transfer(true))}>{t('Export preset')}</button>
   </div>
  </details>
  <p class="safety-note">{t('53 reversible tweaks and 3 read-only diagnostics. Every change can be undone here.')}</p>
 </div>
 {#if feedback}<p role="status">{feedback}</p>{/if}
</article>
{#each groups as g}
 {const items=$derived(visible.filter(x=>category(x)===g))}
 {#if items.length}
 <article>
  <strong>{t(g)} · {items.length}</strong>
  {#if ai(items[0])}<p>{t('Policy only')}</p>{/if}
  {#each items as x (x.id)}
   <div class="entry" data-id={x.id}>
    {#if ai(x)}
     <b>{labels[x.id]}</b>
     {#if privacy||!x.diff}{t('Privacy Mode')}{:else}
      <code>{x.diff[0].path} · {value(x.user)}</code>
      <code>{x.diff[0].path.replace('HKCU','HKLM')} · {value(x.machine)}</code>
     {/if}
    {:else}
     <div class="line">
      <div class="tweak-info">
       <label for={'tw-'+x.id}>{labels[x.id]}</label>
       <p class="effect">{#if caution(x)}<b class="warning">{t('Caution')} · </b>{/if}{tweakEffect(x)}</p>
       <TweakPreview id={x.id}/>
      </div>
      <div class="tweak-ctrl">
       <span class={['status-pill', { positive: x.on, warning: x.conflict||x.drift }]}>{t(statusKey(x))}</span>
       {#if x.saved}<button onclick={()=>prepare([x.id],true)}>{t('Undo')}</button>{/if}
       <input id={'tw-'+x.id} class="switch" type="checkbox" role="switch" aria-checked={picked.includes(x.id)} disabled={undo?!x.saved:!available(x)} value={x.id} checked={picked.includes(x.id)} onchange={e=>{picked=e.currentTarget.checked?[...picked,x.id]:picked.filter(id=>id!==x.id);if(!picked.length)clear()}}/>
      </div>
     </div>
     {#if x.reason}{t(x.reason)}{/if}
     {#if x.buildChanged}<b>{t('After Windows update')}</b>{/if}
     <details>
      <summary>{t('Review')} · {t(x.refresh)}</summary>
      {#if x.reason==='Access denied'}{t(x.reason)}{:else}{@render diff(x)}{/if}
     </details>
    {/if}
   </div>
  {/each}
 </article>
{/if}
{/each}
{#if !visible.length&&!busy}
 {#if rows.length>0&&(query.trim()||group||filter)}
  <article class="line"><span role="status">{t('No matches')}</span><button type="button" onclick={()=>{query='';group='';filter=''}}>{t('Reset')}</button></article>
 {:else}<p>{t('No results')}</p>{/if}
{/if}
{#if picked.length||notice||refresh}
<article class="bar action-dock">
 <div class="dock-start">
  {#if notice}<span role="status">{notice}</span>{/if}
  {#if refresh}<button onclick={()=>run(async()=>{if(!await call('tweaks.refresh'))throw Error();refresh=false})}>{t('ExplorerRefresh')}</button>{/if}
  {#if hidden}<button onclick={revealPicked}>{t('Hidden by filter')} · {hidden}</button>{/if}
  {#if picked.length}<button onclick={clear}>{t('Clear')}</button>{/if}
 </div>
 {#if picked.length}<div class="dock-center">
  <button class="primary hero active" disabled={!picked.length} onclick={()=>prepare(picked,undo)}>{t(undo?'Undo':'Apply')} · {picked.length}</button>
 </div>{/if}
</article>
{/if}
<dialog {@attach confirmationKeys} bind:this={dialog} aria-label={t('Review')}>
 {#if plan}
  <strong>{t('Review')} · {plan.rows.length}</strong>
  {#each plan.rows as row}
   {const x=$derived(rows.find(x=>x.id===row.id)!)}
   <section class="entry">
    <strong>{labels[row.id]}</strong>
    {#if !reversing&&caution(x)}<p class="warning">{t('Caution')} · {tweakEffect(x)}</p>{/if}
    {#if row.conflict}<b>{t('Conflict')} · {t('Skipped')}</b>
     {#each row.diff??[] as d}<code>{@render registryPath(d.path)} · {d.kind} · {value(d.now)}</code>{/each}
    {:else}{@render diff(row,reversing)}{/if}
    <p>{t(x.refresh)}</p>
   </section>
  {/each}
  <button onclick={()=>dialog.close()}>{t('Cancel')}</button>
  <button class="active" onclick={confirm}>{t(reversing?'Undo':'Apply')} · {plan.rows.length}</button>
 {/if}
</dialog>

<style>
 .overview{display:block;padding:10px 14px;margin-bottom:8px}
 .overview-tools{display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin-left:auto}
 .overview-tools button{padding:5px 10px;font-size:12.5px}
 .overview .filter-bar{margin-top:6px;display:grid;grid-template-columns:1.55fr repeat(3,minmax(0,1fr));gap:6px}
 .profile-strip{display:flex;flex-wrap:wrap;gap:5px;margin-top:7px}
 .profile-chip{display:inline-flex;align-items:center;gap:5px;padding:4px 9px;min-height:0;border-radius:999px;border:1px solid var(--hairline);background:var(--surface-recessed);color:var(--ink);font-size:12px}
 .profile-chip:hover:not(:disabled){background:var(--tint);border-color:color-mix(in srgb,var(--mint) 40%,var(--hairline));color:var(--mint)}
 .profile-chip b{font-weight:600;font-size:12px}
 .profile-chip small{font-size:11px;color:var(--muted)}
 .overview-meta{display:flex;align-items:baseline;justify-content:space-between;flex-wrap:wrap;gap:4px 12px;margin-top:6px;padding-top:6px;border-top:1px solid var(--hairline)}
 .json-panel{padding:0;flex:0 1 auto}
 .json-panel[open]{flex:1 0 100%}
 .json-panel summary{padding:2px 0;font-size:12px}
 .safety-note{margin:0;font-size:12px;color:var(--muted)}
 .filter-bar select{min-width:0;width:100%}
 @media(max-width:800px){.overview .filter-bar{grid-template-columns:repeat(2,minmax(0,1fr))}}
 .search-field{flex:2 1 180px;width:auto}
 .line{display:flex;align-items:center;gap:8px 12px;flex-wrap:wrap}
 select{margin:0;flex:1 1 125px;max-width:100%}
 button{max-width:100%;text-wrap:pretty;overflow-wrap:anywhere}
 .field,textarea{width:100%;min-width:0}
 textarea{background:var(--bg);color:var(--ink);border:1px solid var(--line);margin-top:10px}
 article,dialog{overflow-wrap:anywhere}
 .entry button{border:0;background:var(--surface-recessed);color:var(--ink)}
 .entry button:hover:not(:disabled){background:var(--hover)}
 .entry{border-top:1px solid var(--hairline);padding:12px 0;margin-top:8px}
 .tweak-info{flex:1 1 200px;min-width:0}
 .tweak-info label{display:block;padding:0;font-weight:600;cursor:pointer;color:var(--ink)}
 .effect{margin:2px 0 0;font-size:13px;color:var(--muted)}
 .tweak-ctrl{display:flex;align-items:center;gap:10px;margin-left:auto;flex:none}
 .status-pill{padding:2px 10px;border-radius:999px;background:var(--surface-recessed);font-size:12px;color:var(--muted);font-weight:560}
 .status-pill.positive{background:var(--tint);color:var(--mint)}
 .status-pill.warning{background:var(--hover);color:var(--ink);font-weight:620}
 input[type=checkbox]{flex:none}
 span,summary{font-size:13px;color:var(--muted)}
 .positive{color:var(--mint)}
 .warning{font-weight:bold;color:var(--ink)}
 details{padding:7px 0 0}
 code{display:block;color:var(--muted);margin:8px 0;white-space:normal}
 .bar{max-height:40vh;overflow:auto}
 .bar .active{color:var(--bg);background:var(--mint)}
 dialog .entry{display:block;min-height:0}
</style>
