<script lang="ts">
 import {onMount} from 'svelte'
 import {BrainCircuit,FolderPlus,RefreshCw,ShieldCheck,AlertTriangle,Trash2,X,ChevronDown,ChevronUp,ChevronLeft,ChevronRight} from '@lucide/svelte'
 import {call,events} from './rpc'
 import Share from './Share.svelte'
 import {confirmationKeys} from './confirmation'
 import {searchMatcher} from './command-search'

 type BlobNode={k:string,b:number,saved?:number,kind?:string,ext:number,m:string[]}
 type BlobSummary={totalBlobs:number,sharedBlobs:number,uniqueBlobs:number,sharedPhysicalBytes:number,logicalSharedBytes:number,dedupSavedBytes:number}
 type OllamaAudit={rootPath:string,validManifests:number,corruptManifests:number,corruptNames:string[],missingBlobRefs:number,referencedBlobs:number,orphanBlobs:number,orphanBytes:number,partialBlobs:number,partialBytes:number,totalStoreBytes:number}
 type StorePlan={platform:string,sourceRoot:string,targetPath:string,envVar:string,envCommand:string,files:number,totalBytes:number,freeBytes:number,enoughSpace:boolean,junctionSupported:boolean,busy:boolean}
 type Relocation={id:string,name:string,platform:string,sourcePath:string,targetPath:string,files:number,bytes:number,stage:string,utc:string,intact:boolean}
 type GgufMeta={arch:string,quant:string,paramsLabel:string,ctx:number,layers:number,kvPer1k:number}
 type Hardware={ramBytes:number,vramBytes:number,gpuCount:number,gpuName:string}
 type StreamRow={id:string,platform:string,kind:'component'|'model'|'incomplete'|'cache',format:string,componentFolder?:string,label:string,bytes:number,logicalBytes?:number,cloudOnly?:boolean}
 type ModelfileMeta={numCtx:number|null,temperature:number|null,stop:string[],hasSystemPrompt:boolean,systemPromptLength:number,contextComparison:string}
 type Row={componentFolder?:string,transferable?:boolean,relocatable?:boolean,hasMmproj?:boolean,inventoryOnly?:boolean,directOnly?:boolean,canQuarantine?:boolean,canDelete?:boolean,blockReason?:string|null,cloudOnly?:boolean,logicalBytes?:number,blocked:boolean,linked:boolean,id:string,platform:string,kind:'component'|'model'|'incomplete'|'cache',format:string,label?:string,name:string,path:string,bytes:number,uniqueBytes:number,exclusiveBytes?:number,otherModelRefs?:number,relation?:string,lastUsed:string,duplicateGroup:string|null,crossEcosystem?:boolean,sharedBlobs:number,files?:number,isDirectory:boolean,busy:boolean,partial?:boolean,gguf?:GgufMeta|null,modelfile?:ModelfileMeta|null}
 type ErrorDetail={platform:string,path:string,reason:string}
 import AiLocations,{type Location} from './AiLocations.svelte'
 type Scan={sharedBytes:number,scanId:string,activeProcesses:string[],totalModels:number,logicalBytes:number,totalBytes:number,duplicateBytes:number,duplicateGroupCount?:number,crossEcosystemDuplicateGroups?:number,skipped:number,errors:number,hardware?:Hardware|null,errorDetails?:ErrorDetail[],locations:Location[],rows:Row[],blobGraph?:BlobNode[],blobSummary?:BlobSummary|null,ollamaAudit?:OllamaAudit|null,relocations?:Relocation[]}
 type Outcome={declined?:boolean,direct?:boolean,bytes:number,quarantined:number,preservedSharedBlobs:number,skipped:number,seconds:number,errorCode?:string,errorPath?:string|null}

 let {deferScan=false,privacy,size,badge,busy=$bindable(),disabled}:{deferScan?:boolean,privacy:boolean,size:(n:number)=>string,badge:()=>Promise<void>,busy:string,disabled:boolean}=$props()
 import QuickActions from './QuickActions.svelte'
 import Illustration from './Illustration.svelte'
 import {t} from './locale.svelte'

 function platformTone(p:string){
  const k=p.toLowerCase()
  if(k.includes('ollama'))return 'var(--c-emerald)'
  if(k.includes('lm studio'))return 'var(--c-sky)'
  if(k.includes('hugging'))return 'var(--c-amber)'
  if(k.includes('comfy')||k.includes('stability'))return 'var(--c-violet)'
  if(k.includes('llama'))return 'var(--c-cyan)'
  return 'var(--c-indigo)'
 }
 import {detectQuant,variants,memoryEstimate} from './model-memory'
 let ctxK=$state(8),cache=$state('q8')
 function estimateFit(r:Row,hw?:Hardware|null){
  if(r.kind!=='model'||!hw||(hw.ramBytes<=0&&hw.vramBytes<=0))return null
  const w=r.cloudOnly?(r.logicalBytes??0):r.bytes
  if(w<=0)return null
  const {kv,est}=memoryEstimate(w,r.gguf?.kvPer1k??0,ctxK,cache)
  if(!Number.isSafeInteger(est))return null
  const usableVram=hw.vramBytes*0.9
  const usableRam=hw.ramBytes*0.8
  if(hw.vramBytes>=1024**3&&est<=usableVram)return {est,kv,label:t('Fits VRAM'),tone:'var(--c-emerald)'}
  if(hw.vramBytes>=1024**3&&est<=usableVram+usableRam)return {est,kv,label:t('GPU + RAM'),tone:'var(--c-sky)'}
  if(est<=usableRam)return {est,kv,label:t('CPU RAM'),tone:'var(--c-amber)'}
  if(est<=hw.ramBytes+hw.vramBytes)return {est,kv,label:t('Tight fit'),tone:'var(--c-amber)'}
  return {est,kv,label:t('Too large'),tone:'var(--c-coral)'}
 }

 let scan=$state<Scan>()
 const families=$derived(privacy?[]:variants(scan?.rows??[]))
 let liveRows=$state<StreamRow[]>([])
 let liveModels=$state(0)
 let liveBytes=$state(0)
 let livePhase=$state('scan')
 let liveStageItem=$state('')
 let graphOpen=$state(false),graphStart=$state(0),relocOpen=$state(false),auditOpen=$state(false)
 let storePlan=$state<StorePlan|null>(null),copiedCmd=$state(false)
 const hasHfFound=$derived((scan?.locations??[]).some(l=>l.platform.toLowerCase().includes('hugging')&&l.status==='Found'))
 const graphPage=20
 const hasShared=$derived(scan?.blobGraph?.some(n=>n.m.length>1&&n.b>0))
 const sharedNodes=$derived((scan?.blobGraph??[]).filter(n=>n.m.length>1&&n.b>0).sort((a,b)=>b.b-a.b))
 const modelIndex=$derived(new Map(scan?.rows.map(r=>[r.id,r])))
 let selected=$state<string[]>([])
 let filter=$state<'all'|'model'|'incomplete'|'cache'|'dup'>('all')
 let platformFilter=$state('')
 let query=$state('')
 let message=$state('')
 let outcome=$state<Outcome>()
 let showErrors=$state(false)
 let keepers=$state<Record<string,string>>({})
 $effect(()=>{if(privacy)query=''})

 function reasonLabel(code:string){
   if(code==='access-denied')return t('Access denied')
   if(code==='in-use')return t('File in use')
   if(code==='not-found')return t('Path not found')
   return t('Read error')
 }

 function blockLabel(r:Row){
   if(r.blockReason==='busy')return t('Close {0} to delete',r.platform)
   if(r.blockReason==='cloud')return t('Skipped to prevent download')
   if(r.blockReason==='partial')return t('Incomplete')
   if(r.blockReason==='external-link')return t('External link target · protected')
   if(r.blockReason==='unverified')return t('Could not verify safely')
   if(r.blockReason==='docker')return t('Docker Desktop store · protected')
   if(r.blockReason==='protected')return t('Protected system path')
   if(r.blockReason==='inventory')return t('Read only')
   return r.blocked?t('Read only'):''
 }
 function errorText(code:string,path?:string|null){
   if(code==='fileBusy')return path&&!privacy?t('File in use: {0}. Close the app using it and try again.',path):t('File in use. Close the app using it and try again.')
   if(code==='busy')return t('Close running AI servers, then press Retry.')
   if(code==='protected')return t('Protected system path. Choose another item.')
   if(code==='changed')return t('Files changed since the scan. Rescan and try again.')
   if(code==='keeper')return t('Keep at least one copy in each duplicate group.')
   if(code==='cancelled')return t('Cancelled')
   return t('Operation failed. Close running AI servers and rescan.')
 }

 const canDeleteRow=(r:Row)=>r.canDelete??!r.blocked
 const canQuarantineRow=(r:Row)=>r.canQuarantine??(!r.blocked&&!r.directOnly)

 let platforms=$derived([...new Set((scan?.rows??[]).map(r=>r.platform))])
 let visible=$derived.by(()=>{
   const term=privacy?'':query
   let rows=scan?.rows??[]
   if(platformFilter)rows=rows.filter(r=>r.platform===platformFilter)
   const matches=searchMatcher(term)
   if(term.trim())rows=rows.filter(r=>matches((r.label??r.name)+' '+r.platform+' '+r.format+' '+(r.componentFolder??'')))
   if(filter==='all')return rows
   if(filter==='dup')return rows.filter(r=>!!r.duplicateGroup)
   return rows.filter(r=>r.kind===filter)
 })
 let selectedIds=$derived(new Set(selected))
 let selectedRows=$derived(selectedIds.size?visible.filter(r=>canDeleteRow(r)&&selectedIds.has(r.id)):[])
 let canQuarantineSelected=$derived(selectedRows.length>0&&selectedRows.length===selected.length&&selectedRows.every(canQuarantineRow))
 function clearSelection(){selected=[]}
 function revealCopies(){
   query=''
   platformFilter=''
   filter='all'
 }
 let selectedBytes=$derived.by(()=>{
   const ids=selectedIds
   if(!ids.size)return 0
   const graph=scan?.blobGraph
   if(!graph)return selectedRows.reduce((s,r)=>s+(r.exclusiveBytes??r.uniqueBytes),0)
   let total=selectedRows.reduce((s,r)=>s+(r.exclusiveBytes??0),0)
   for(const node of graph){
     if(node.ext>0||!node.m.length)continue
     if(node.m.every(id=>ids.has(id)))total+=node.b
   }
   return total
 })
 let cacheCount=$derived((scan?.rows??[]).filter(r=>r.kind==='cache').length)

 function keepCopy(row:Row){
   if(!scan||!row.duplicateGroup)return
   revealCopies()
   const siblings=scan.rows.filter(r=>r.duplicateGroup===row.duplicateGroup)
   const otherIds=siblings.filter(r=>r.id!==row.id&&canDeleteRow(r)).map(r=>r.id)
  const next=new Set(selected)
  next.delete(row.id)
  for(const id of otherIds)next.add(id)
  selected=[...next]
  keepers={...keepers,[row.duplicateGroup]:row.id}
 }

 function selectAll(plan=false){
   if(!plan&&selected.length){selected=[];return}
   const candidates=(plan?scan?.rows??[]:visible).filter(r=>canDeleteRow(r)&&(!plan||r.duplicateGroup))
   const next=new Set(candidates.map(r=>r.id))
   const groups=new Map<string,Row[]>()
   for(const row of candidates){
     if(!row.duplicateGroup)continue
     const list=groups.get(row.duplicateGroup)??[]
     list.push(row)
     groups.set(row.duplicateGroup,list)
   }
   for(const [group,rows] of groups){
     const keeper=keepers[group]
     const keep=rows.find(r=>r.id===keeper)??rows[0]
     if(keep){next.delete(keep.id);keepers[group]=keep.id}
   }
   selected=[...next]
 }

 async function run(method:'ai.scan'|'ai.folders.add'|'ai.folders.remove',params:object={}){
   if(busy||disabled)return
   busy='ai';message='';showErrors=false;selected=[];keepers={};scan=undefined;outcome=undefined
   liveRows=[];liveModels=0;liveBytes=0;livePhase='scan';liveStageItem=''
   try{
     graphStart=0;graphOpen=false;auditOpen=false;storePlan=null;scan=await call<Scan>(method,params)
     selected=[]
     if(platformFilter&&!(scan?.rows??[]).some(r=>r.platform===platformFilter))platformFilter=''
   }catch(e){
     message=e===-32800?t('Cancelled'):t('Scan unavailable. Check folder access.')
   }finally{busy='';liveRows=[]}
 }

 const batchLimit=1000
 const overLimit=$derived(selected.length>batchLimit)
 let review=$state<HTMLDialogElement>()
 let reviewing=$state(false)
 let reviewRows=$state<Row[]>([])
 let includeSharers=$state(false)
 let retryable=$state(false)
 let lastAttempt=$state<{direct:boolean,rows:Row[],extra:Row[]}>()

 let reviewIds=$derived(new Set(reviewRows.map(r=>r.id)))
 let sharingRows=$derived.by(()=>{
   if(!scan?.blobGraph||!reviewRows.length)return []
   const ids=reviewIds
   const extra=new Set<string>()
   for(const node of scan.blobGraph){
     if(node.b<=0||!node.m.length||!node.m.some(id=>ids.has(id)))continue
     for(const id of node.m)if(!ids.has(id))extra.add(id)
   }
   return (scan.rows??[]).filter(r=>extra.has(r.id)&&canDeleteRow(r))
 })
 let reviewExclusive=$derived(reviewRows.reduce((s,r)=>s+(r.exclusiveBytes??r.uniqueBytes),0))
 let reviewSharedBytes=$derived.by(()=>{
   const ids=reviewIds
   let shared=0
   for(const node of scan?.blobGraph??[]){
     if(node.b<=0)continue
     if(node.m.some(id=>ids.has(id)))shared+=node.b
   }
   return shared
 })
 let reviewBytes=$derived.by(()=>{
   const ids=new Set(reviewRows.map(r=>r.id))
   if(includeSharers)for(const r of sharingRows)ids.add(r.id)
   const rows=(scan?.rows??[]).filter(r=>ids.has(r.id))
   let total=0
   for(const node of scan?.blobGraph??[]){
     if(node.b<=0||node.ext>0||!node.m.length)continue
     if(node.m.every(id=>ids.has(id)))total+=node.b
   }
   for(const r of rows)if(r.exclusiveBytes===undefined)total+=r.uniqueBytes;else total+=r.exclusiveBytes
   return total
 })

 function reviewDeletion(target?:Row[]){
   const rows=target??selectedRows
   if(!review||!scan||busy||disabled||!rows.length)return
   if(!target&&(overLimit||selectedRows.length!==selected.length))return
   reviewRows=rows
   includeSharers=false
   reviewing=true
   review.returnValue=''
   review.showModal()
   review.querySelector<HTMLButtonElement>('button[value=cancel]')?.focus()
 }

 function finishReview(){
   if(review?.open)return
   reviewing=false
   if(review?.returnValue==='delete'){
     const extra=includeSharers?sharingRows:[]
     void execute(true,reviewRows,extra)
   }
 }

 async function execute(direct:boolean,rows?:Row[],extra:Row[]=[]){
   const targets=rows??selectedRows
   if(busy||disabled||!scan||!targets.length)return
   if(!rows&&overLimit)return
   if(!direct&&(!targets.every(canQuarantineRow)||(!rows&&!canQuarantineSelected)))return
   const ids=[...new Set([...targets.map(r=>r.id),...extra.map(r=>r.id)])]
   busy='ai';message='';retryable=false;outcome=undefined
   lastAttempt={direct,rows:targets,extra}
   try{
     const plan=await call<{planId:string}>('ai.prepare',{scanId:scan.scanId,ids,...(direct?{direct:true}:{})})
     const res=await call<Outcome>('ai.execute',{planId:plan.planId,...(direct?{confirmed:true}:{})})
     if(res.errorCode){
       message=errorText(res.errorCode,res.errorPath)
       retryable=res.errorCode!=='cancelled'
       return
     }
     if(res.declined){
       message=t('Cancelled')
       lastAttempt=undefined
       return
     }
     outcome=res
     lastAttempt=undefined
     selected=[]
     keepers={}
     await badge()
     graphStart=0;graphOpen=false;scan=await call<Scan>('ai.scan')
   }catch(e){
     retryable=false
     if(e===-32800)message=t('Cancelled')
     else message=t('Operation unavailable. Check access and scan again.')
   }finally{busy=''}
 }

 let copy=$state<{done:number,total:number,speed:number,eta:number,verify:boolean}>()
 async function transfer(r:Row){
  if(!scan||busy||privacy)return
  copy=undefined;busy='transfer';message=t('Verifying SHA-256…')
  try{
   const result=await call<{moved:boolean}>('ai.transfer',{scanId:scan.scanId,id:r.id})
   if(result.moved){scan=undefined;selected=[];await badge()}
   message=t('Verified copy')+(result.moved?' · '+t('Quarantine'):'')
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy=''}
 }

 async function relocate(r:Row,junction:boolean){
  if(!scan||busy||privacy)return
  copy=undefined;busy='transfer';message=t('Verifying SHA-256…')
  try{
   const res=await call<{junction:boolean,files:number}>('ai.relocate',{scanId:scan.scanId,id:r.id,junction})
   if(res.junction){scan=undefined;selected=[];await badge();void run('ai.scan')}
   message=res.junction?t('Relocate with junction')+' · '+res.files:t('Verified copy')+' · '+res.files
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy=''}
 }

 async function planStoreMove(store:'ollama'|'hf'){
  if(!scan||busy||privacy)return
  busy='ai';message='';storePlan=null;copiedCmd=false
  try{
   storePlan=await call<StorePlan>('ai.planStore',{scanId:scan.scanId,store})
   auditOpen=true
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy=''}
 }

 async function copyPlanCommand(){
  if(!storePlan?.envCommand)return
  try{await navigator.clipboard.writeText(storePlan.envCommand);copiedCmd=true;setTimeout(()=>copiedCmd=false,1800)}catch{}
 }

 async function rollbackRelocation(id:string){
  if(busy||privacy)return
  copy=undefined;busy='transfer';message=t('Verifying SHA-256…')
  try{
   const res=await call<{status:string}>('ai.rollback',{id})
   if(res.status==='ok'){await badge();void run('ai.scan');message=t('Rollback completed.')}
   else if(res.status==='conflict')message=t('Value or target was modified externally — rollback skipped to protect your changes.')
   else if(res.status==='space')message=t('Not enough free space for rollback.')
   else message=t('Entry was already removed or restored externally. List refreshed.')
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy=''}
 }

 function selectSharedGroup(ids:string[]){
  if(!scan)return
  const eligible=ids.filter(id=>{const row=modelIndex.get(id);return row&&canDeleteRow(row)})
  if(!eligible.length)return
  revealCopies()
  selected=[...new Set([...selected,...eligible])]
 }

 function retryLast(){
   const attempt=lastAttempt
   if(!attempt||busy||disabled)return
   void execute(attempt.direct,attempt.rows,attempt.extra)
 }

 onMount(()=>{
   const onBatch=(e:Event)=>{
     if(busy!=='ai'||scan)return
     const d=(e as CustomEvent).detail as {items?:StreamRow[],totalModels?:number,totalBytes?:number}
     if(!d?.items?.length)return
     liveModels=d.totalModels??liveModels
     liveBytes=d.totalBytes??liveBytes
     const merged=[...liveRows,...d.items].sort((a,b)=>(b.logicalBytes??b.bytes)-(a.logicalBytes??a.bytes))
     liveRows=merged.slice(0,40)
   }
   const onMeter=(e:Event)=>{
     if(busy!=='ai'||scan)return
     const m=(e as CustomEvent).detail as {phase?:string,item?:string}
     if(m?.phase)livePhase=m.phase
     if(typeof m?.item==='string')liveStageItem=m.item
   }
   const onCopy=(e:Event)=>{if(busy==='transfer')copy=(e as CustomEvent).detail}
   events.addEventListener('ai.copy',onCopy)
   events.addEventListener('ai.batch',onBatch)
   events.addEventListener('meter',onMeter)
   if(!deferScan)void run('ai.scan')
   return ()=>{
     events.removeEventListener('ai.copy',onCopy)
     events.removeEventListener('ai.batch',onBatch)
     events.removeEventListener('meter',onMeter)
   }
 })
</script>

<div class="heading">
  <h1><BrainCircuit/>{t('AI Radar')}</h1>
 <div class="actions">
  <button disabled={!!busy||disabled} onclick={()=>run('ai.folders.add')}><FolderPlus/>{t('Add folder')}</button>
  <button class="primary" disabled={!!busy||disabled} onclick={()=>run('ai.scan')}><RefreshCw/>{t('Rescan')}</button>
 </div>
</div>

 {#if busy==='transfer'}
  <div role="status">{#if copy}<progress value={copy.done} max={copy.total}></progress> {copy.verify?t('Verifying SHA-256…'):t('Copy')} · {size(copy.speed)} / {t(' seconds')} · {copy.eta}{t(' seconds')}{/if}
   <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
  </div>
 {/if}
{#if message&&busy!=='transfer'}<p role="status" class="msg">{message}{#if retryable} <button type="button" class="retry-btn" disabled={!!busy||disabled} onclick={retryLast}>{t('Retry')}</button>{/if}</p>{/if}

{#if outcome&&!outcome.declined}
 <article class="result" role="status">
 <p>{outcome.direct?t('Deleted file sizes · change in free space unknown'):t('Quarantined · space is freed after permanent deletion')}</p>
  <ShieldCheck/>
  <div>
   <h2>{(outcome.direct?t('Deleted '):t('Quarantined '))+size(outcome.bytes)}</h2>
   <div>
    {outcome.direct?t('Items deleted'):t('Items moved')}: {outcome.quarantined}
    {#if outcome.preservedSharedBlobs>0}{' · '}{t('Shared layers preserved')}: {outcome.preservedSharedBlobs}{/if}
    {#if outcome.skipped>0}{' · '}{t('Skipped')}: {outcome.skipped}{/if}
   </div>
  </div>
  <button class="dismiss" aria-label={t('Dismiss')} title={t('Dismiss')} onclick={()=>outcome=undefined}><X/></button>
  <div class="result-footer">
   <Share bytes={outcome.bytes} seconds={outcome.seconds} groups={[{group:6,bytes:outcome.bytes}]} mode={outcome.direct?'delete':'quarantine'}/>
  </div>
 </article>
{/if}

{#if scan?.activeProcesses?.length}
 <article class="warn" role="alert">
  <AlertTriangle/>
  <div>
   <b>{t('Active AI processes detected')}: {scan.activeProcesses.join(', ')}</b>
   <div>{t('Close running model servers before deleting or quarantining their models.')}</div>
  </div>
 </article>
{/if}

{#if !scan&&busy==='ai'}
 <article class="live-scan" role="status" aria-live="polite">
  <div class="live-head">
   <div>
    <strong>{livePhase==='hash'?t('Checking duplicate models (SHA-256)'):livePhase==='metadata'?t('Reading model metadata'):livePhase==='inspect'?t('Checking…'):t('Scanning AI folders')}</strong>
    <small>{liveStageItem&&!privacy?liveStageItem:t('Scanning models and caches across local AI runtimes…')}</small>
   </div>
   <div class="live-stats">
    <span><small>{t('AI models')}</small><b>{liveModels}</b></span>
    <span><small>{t('Discovered so far')}</small><b>{size(liveBytes)}</b></span>
   </div>
  </div>
  {#if liveRows.length}
   <div class="live-list">
    {#each liveRows as r (r.id)}
     <div class="live-row">
      <div class="live-meta">
       <strong>{r.label}</strong>
       <span class="pill-badge" style:--tone={platformTone(r.platform)}>{r.platform}</span>
       {#if r.componentFolder}<span class="tag">{r.componentFolder}</span>{/if}
       <span class="tag muted">{r.format}</span>
      </div>
      <b>{size(r.cloudOnly?(r.logicalBytes??r.bytes):r.bytes)}</b>
     </div>
    {/each}
   </div>
  {:else}
   <div class="live-skeletons" aria-hidden="true">
    <div class="skeleton live-sk"></div>
    <div class="skeleton live-sk"></div>
    <div class="skeleton live-sk"></div>
   </div>
  {/if}
 </article>
{:else if !scan&&!busy}
 <article class="live-empty">
  <Illustration kind="ai"/>
  <div>
   <p>{message||t('Scanning models and caches across local AI runtimes…')}</p>
   <button type="button" class="primary" disabled={disabled} onclick={()=>run('ai.scan')}><RefreshCw/>{t('Rescan')}</button>
  </div>
 </article>
{/if}

{#if scan}


 <div class="summary-grid">
  <div><small>{t('AI models')}</small><b>{scan.totalModels}</b></div>
  <div><small>{t('Tool and GPU caches')}</small><b>{cacheCount}</b></div>
  <div><small>{t('Logical size')}</small><b>{size(scan.logicalBytes)}</b></div>
  <div><small>{t('Unique data')}</small><b>{size(scan.totalBytes)}</b></div>
  <div>
   <small>{t('Confirmed independent copies')}</small>
   <b>{size(scan.duplicateBytes)}</b>

  </div>
 </div>

 {#if scan.hardware&&(scan.hardware.ramBytes>0||scan.hardware.vramBytes>0)}
  <div class="hw-bar">
   <div class="hw-specs">
    {#if scan.hardware.vramBytes>0}
     <span class="pill-badge" style:--tone="var(--c-emerald)">{t('VRAM')} · {size(scan.hardware.vramBytes)}{#if !privacy&&scan.hardware.gpuName} · {scan.hardware.gpuName}{/if}</span>
    {/if}
    {#if scan.hardware.ramBytes>0}
     <span class="pill-badge" style:--tone="var(--c-sky)">{t('RAM')} · {size(scan.hardware.ramBytes)}</span>
    {/if}
   </div>
   <div class="hw-controls">
    <div class="ctx-presets" role="group" aria-label={t('Context')}>
     {#each [4,8,32,128] as preset}
      <button type="button" class={{'ctx-chip':true,active:ctxK===preset}} aria-pressed={ctxK===preset} onclick={()=>ctxK=preset}>{preset+'K'}</button>
     {/each}
    </div>
    <label class="hw-ctl"><span>{t('Context')}</span>
     <input type="range" min="1" max="128" step="1" bind:value={ctxK} aria-label={t('Context')} aria-valuetext={ctxK+'K'}/>
     <b>{ctxK+'K'}</b>
    </label>
    <label class="hw-ctl"><span>{t('KV cache')}</span>
     <select aria-label={t('KV cache')} bind:value={cache}>
      {#each [['q4','Q4_0'],['q8','Q8_0'],['fp16','FP16']] as [val,lbl]}<option value={val}>{lbl}</option>{/each}
     </select>
    </label>
   </div>
   <small class="hw-note">{t('Approximate estimate (~10% VRAM and ~20% RAM reserved for OS and display).')}</small>
  </div>
 {/if}

 {#if families.length}
  <details class="blob-card variants">
   <summary>{t('Possible quantization variants')} · {families.length}</summary>
   <p>{t('Matched by name. These are not verified duplicates.')}</p>
   {#each families as family}
    <article>
     {#each family as model}
      {const estimate=$derived(estimateFit(model,scan.hardware))}
      <div class="variant">
       <span class="pill-badge" style:--tone="var(--c-violet)">{model.gguf?.quant}</span>
       <b>{model.name}</b>
       <small>{model.platform} · {size(model.logicalBytes??model.bytes)}{#if model.sharedBlobs||model.linked} · {t('Shared layers')}{/if}</small>
       {#if estimate}<span class="pill-badge" style:--tone={estimate.tone}>{estimate.label} · ~{size(estimate.est)}</span>{/if}
      </div>
     {/each}
    </article>
   {/each}
  </details>
 {/if}
 {#if hasShared}
  <details class="blob-card" bind:open={graphOpen}><summary>{t('Shared layer graph')} · {size(scan.sharedBytes)}{#if (scan.blobSummary?.dedupSavedBytes??0)>0} · {t('Saved by shared layers')}: {size(scan.blobSummary!.dedupSavedBytes)}{/if}</summary>
   {#if graphOpen}
   <div class="blob-head">
    <small>{t('Removing one alias frees 0 B; removing the whole group frees the shared layer.')}</small>
    {#if scan.blobSummary}
     <small>{t('Shared layers')}: {scan.blobSummary.sharedBlobs} / {scan.blobSummary.totalBlobs}</small>
    {/if}
   </div>
   <div class="blob-list">
    {#if sharedNodes.length>graphPage}
     <div class="bar">
      <button aria-label={t('Previous page')} disabled={!graphStart} onclick={()=>graphStart-=graphPage}><ChevronLeft/></button>
      <span role="status">{graphStart+1}–{Math.min(graphStart+graphPage,sharedNodes.length)} / {sharedNodes.length}</span>
      <button aria-label={t('Next page')} disabled={graphStart+graphPage>=sharedNodes.length} onclick={()=>graphStart+=graphPage}><ChevronRight/></button>
     </div>
    {/if}
    {#each sharedNodes.slice(graphStart,graphStart+graphPage) as node}
     <div class="blob-row">
      <div class="blob-models">
       {#each node.m as id}
        {const item=$derived(modelIndex.get(id))}
        {#if item}<span class="pill-badge" style:--tone={platformTone(item.platform)}>{privacy?'••••':(item.label??item.name)}</span>{/if}
       {/each}
      </div>
      <span class="blob-link" aria-hidden="true">━━</span>
      <span class="pill-badge" style:--tone="var(--c-violet)">{t('Shared or linked data')} · {size(node.b)}{#if (node.saved??0)>0} · −{size(node.saved!)}{/if}</span>
      {#if node.ext===0}<button type="button" class="keep-btn" disabled={!!busy} onclick={()=>selectSharedGroup(node.m)}>{t('Select group')}</button>{/if}
     </div>
    {/each}
   </div>
   {/if}
  </details>
 {/if}
 {#if scan.ollamaAudit||(!privacy&&hasHfFound)}
  <details class="reloc-card" bind:open={auditOpen}>
   <summary>{t('Ollama store audit')}{#if scan.ollamaAudit} · {size(scan.ollamaAudit.totalStoreBytes)}{#if scan.ollamaAudit.corruptManifests>0||scan.ollamaAudit.missingBlobRefs>0||scan.ollamaAudit.orphanBlobs>0} · {scan.ollamaAudit.corruptManifests+scan.ollamaAudit.missingBlobRefs+scan.ollamaAudit.orphanBlobs}{/if}{/if}</summary>
   {#if auditOpen}
   <div class="audit-body">
    {#if scan.ollamaAudit}
     <div class="audit-grid">
      <div><small>{t('Valid manifests')}</small><b>{scan.ollamaAudit.validManifests}</b></div>
      <div><small>{t('Corrupt manifests')}</small><b>{scan.ollamaAudit.corruptManifests}</b></div>
      <div><small>{t('Missing blob references')}</small><b>{scan.ollamaAudit.missingBlobRefs}</b></div>
      <div><small>{t('Orphan blobs')}</small><b>{scan.ollamaAudit.orphanBlobs}{#if scan.ollamaAudit.orphanBytes>0} · {size(scan.ollamaAudit.orphanBytes)}{/if}</b></div>
     </div>
     {#if !privacy&&scan.ollamaAudit.corruptNames.length}
      <small class="audit-warn">{t('Corrupt manifests')}: {scan.ollamaAudit.corruptNames.join(', ')}</small>
     {/if}
    {/if}
    {#if !privacy}
     <div class="bar">
      {#if scan.ollamaAudit}<button type="button" class="keep-btn" disabled={!!busy||disabled} onclick={()=>planStoreMove('ollama')}>{t('Plan store move')} · {t('Ollama store')}</button>{/if}
      {#if hasHfFound}<button type="button" class="keep-btn" disabled={!!busy||disabled} onclick={()=>planStoreMove('hf')}>{t('Plan store move')} · {t('Hugging Face cache')}</button>{/if}
     </div>
    {/if}
    {#if storePlan&&!privacy}
     <div class="plan-card" role="region" aria-label={t('Store relocation plan')}>
      <div class="plan-head">
       <strong>{storePlan.platform} · {t('Store relocation plan')}</strong>
       <span class="pill-badge" style:--tone={storePlan.enoughSpace?'var(--c-emerald)':'var(--c-coral)'}>{storePlan.enoughSpace?t('Enough free space'):t('Not enough free space')}</span>
       <span class="pill-badge" style:--tone={storePlan.junctionSupported?'var(--c-sky)':'var(--c-amber)'}>{storePlan.junctionSupported?t('Junction supported'):t('Environment variable recommended')}</span>
       {#if storePlan.busy}<span class="tag warn-tag">{t('In use')}</span>{/if}
      </div>
      <small>{storePlan.sourceRoot} → {storePlan.targetPath}</small>
      <small>{t('Files')}: {storePlan.files} · {size(storePlan.totalBytes)} / {t('Free space')}: {size(storePlan.freeBytes)}</small>
      <div class="plan-cmd">
       <small>{t('Environment variable')}: <code>{storePlan.envCommand}</code></small>
       <button type="button" class="keep-btn" onclick={copyPlanCommand}>{copiedCmd?t('Copied'):t('Copy command')}</button>
      </div>
     </div>
    {/if}
   </div>
   {/if}
  </details>
 {/if}
 {#if !privacy&&(scan.relocations?.length??0)>0}
  <details class="reloc-card" bind:open={relocOpen}>
   <summary>{t('Relocated models')} · {scan.relocations!.length}</summary>
   {#if relocOpen}
   <div class="blob-list">
    {#each scan.relocations! as rel (rel.id)}
     <div class="blob-row">
      <div class="meta">
       <strong>{rel.name}</strong>
       <span class="pill-badge" style:--tone={platformTone(rel.platform)}>{rel.platform}</span>
       <span class="tag muted">{rel.files} · {size(rel.bytes)}</span>
       {#if !rel.intact}<span class="tag warn-tag">{t('Modified externally')}</span>{/if}
       <small>{rel.sourcePath} → {rel.targetPath}</small>
      </div>
      <button type="button" class="keep-btn" disabled={!!busy||disabled||!rel.intact} onclick={()=>rollbackRelocation(rel.id)}>{t('Rollback relocation')}</button>
     </div>
    {/each}
   </div>
   {/if}
  </details>
 {/if}

 <div class="bar toolbar">
  {#if visible.length&&!selected.length}<button disabled={!!busy} onclick={()=>selectAll()}>{t('Select all')}</button>{/if}
  {#if scan.duplicateBytes>0}<button class="active" disabled={!!busy} onclick={()=>{revealCopies();filter='dup';selectAll(true)}}>{t('Safe Reclaim Plan')}</button>{/if}
  {#if selected.length}<b>{t('Selected')} · {size(selectedBytes)}</b>{/if}
  <div class="toolbar-end">
   <Share mode="ai" bytes={scan.logicalBytes} count={scan.totalModels}/>
   <div class="stats-right">
    <small>{t('Skipped')}: {scan.skipped}</small>
    {#if scan.errors>0}
     <button class="err-btn" aria-expanded={showErrors} onclick={()=>showErrors=!showErrors} title={t('Inspect read errors')}>
      {t('Errors')}: {scan.errors}
      {#if showErrors}<ChevronUp/>{:else}<ChevronDown/>{/if}
     </button>
    {:else}
     <small>{t('Errors')}: 0</small>
    {/if}
   </div>
  </div>
 </div>

 {#if showErrors&&scan.errors>0}
  <article class="err-box" role="region" aria-label={t('Read errors')}>
   <b>{t('Unreadable paths during scan')}</b>
   {#if scan.errorDetails?.length}
    <ul>
     {#each scan.errorDetails as err}
      <li>
       <span class="tag muted">{err.platform}</span>
       <span>{reasonLabel(err.reason)}</span>
       {#if err.path}<code>{privacy?'••••':err.path}</code>{/if}
      </li>
     {/each}
    </ul>
   {:else}
    <p>{t('Some system or locked cache files could not be accessed without closing background apps.')}</p>
   {/if}
  </article>
 {/if}

 <div class="bar">
  <div class="segmented">
   {#each [['all',t('All')],['model',t('Models')],['incomplete',t('Incomplete downloads')],['cache',t('ML Caches')],['dup',t('Duplicates')]] as [key,label]}
    <button class={{ active: filter===key }} aria-pressed={filter===key} onclick={()=>{if(filter!==key)clearSelection();filter=key as any}}>{label}</button>
   {/each}
  </div>
  {#if platforms.length>1}
   <select bind:value={platformFilter} onchange={clearSelection} aria-label={t('Type')}>
    <option value="">{t('All')}</option>
    {#each platforms as p}<option value={p}>{p}</option>{/each}
   </select>
  {/if}
  {#if !privacy&&(scan.rows.length>0)}
   <input type="search" aria-label={t('Search')} placeholder={t('Search')} bind:value={query} oninput={clearSelection}/>
  {/if}
 </div>

 <article class="list">
  {#each visible.length?['model','component','cache']:[] as kind}
   {const group=$derived(visible.filter(r=>r.kind===kind||(kind==='model'&&r.kind==='incomplete')))}
   {#if group.length}<h3>{kind==='cache'?t('Tool and GPU caches'):kind==='component'?t('Model components'):t('Local AI models')} · {group.length}</h3>{/if}
   {#each group as r (r.id)}
   {const quant=$derived(privacy&&!r.gguf?.quant?'':detectQuant(r.label??r.name,r.gguf))}
   {const fit=$derived(estimateFit(r,scan.hardware))}
   <div class={['model-row', { busyrow: r.busy }]}>
    <label>
     <input type="checkbox" disabled={!!busy||!canDeleteRow(r)||!!(r.duplicateGroup&&keepers[r.duplicateGroup]===r.id)} bind:group={selected} value={r.id}/>
     <div class="meta">
      <div class="title">
       <strong title={privacy?undefined:r.path}>{r.label??r.name}</strong>
       <span class="pill-badge" style:--tone={platformTone(r.platform)}>{r.platform}</span>
       {#if r.gguf?.arch}<span class="tag muted">{r.gguf.arch}{#if r.gguf.paramsLabel} · {r.gguf.paramsLabel}{/if}</span>{/if}
       {#if r.hasMmproj}<span class="pill-badge" style:--tone="var(--c-cyan)">{t('Multimodal (mmproj)')}</span>{/if}
       {#if quant}<span class="pill-badge" style:--tone="var(--c-violet)">{quant}</span>{/if}
       {#if fit}<span class="pill-badge" style:--tone={fit.tone} title={t('Approximate memory estimate (weights + KV cache + runtime overhead).')}>{fit.label} · ~{size(fit.est)} · {t('KV cache')} {size(fit.kv)}</span>
       {#if r.gguf?.ctx&&ctxK*1024>r.gguf.ctx}<span class="tag warn-tag">{t('Context')} {'>'} {r.gguf.ctx}</span>{/if}{/if}
       {#if r.format==='ollama-orphan'}<span class="tag warn-tag">{t('Orphan blob')}</span>{/if}
       <span class="tag muted">{r.format}</span>
       {#if r.modelfile}
        {#if r.modelfile.numCtx!=null}<span class="tag muted" data-modelfile-ctx>{['num_ctx',r.modelfile.numCtx].join(' ')}{#if r.modelfile.contextComparison!=='unknown'}{' ('+r.modelfile.contextComparison+')'}{/if}</span>{/if}
        {#if r.modelfile.temperature!=null}<span class="tag muted">{['temp',r.modelfile.temperature].join(' ')}</span>{/if}
        {#if r.modelfile.hasSystemPrompt}<span class="tag muted">{t('System prompt')}: {r.modelfile.systemPromptLength}</span>{/if}
       {/if}
       {#if (r.files??0)>1}<span class="tag muted">{t('Files')}: {r.files}</span>{/if}
       {#if r.duplicateGroup}<span class="tag dup">{t('Dup')} #{r.duplicateGroup.slice(0,8)}</span>{/if}
       {#if r.crossEcosystem}<span class="tag">{t('Cross-ecosystem')}</span>{/if}
       {#if r.sharedBlobs>0}<span class="tag muted">{t('Shared layers')}: {r.sharedBlobs}{#if (r.otherModelRefs??0)>0} · {t('refs')}: {r.otherModelRefs}{/if}</span>{/if}
       {#if r.directOnly}<span class="tag dup">{t('Direct delete only')}</span>{/if}
       {#if r.relation==='independent-copy'&&!r.duplicateGroup}<span class="tag dup">{t('Independent copy')}</span>{/if}
       {#if r.partial}<span class="tag warn-tag">{t('Incomplete')}</span>{:else if r.busy}<span class="tag warn-tag">{t('In use')}</span>{/if}
       {#if r.cloudOnly}<small>{t('Cloud-only')} · {size(r.logicalBytes??0)} · {t('On disk')} {size(r.bytes)} · {t('Skipped to prevent download')}</small>{:else if !canDeleteRow(r)}<small class="block-hint">{blockLabel(r)}</small>{/if}
      </div>
      <small class="model-path" title={privacy?'':r.path}>{new Date(r.lastUsed).toLocaleDateString(document.documentElement.lang)}</small>
     </div>
    </label>
    <div class="row-end">
     {#if r.duplicateGroup}
      <button type="button" class="keep-btn" disabled={!!busy||!canDeleteRow(r)} onclick={e=>{e.preventDefault();keepCopy(r)}}>{keepers[r.duplicateGroup]===r.id?'✓ '+t('Keep original'):t('Keep this copy')}</button>
     {/if}
     {#if !privacy&&!r.cloudOnly}<details class="model-more"><summary aria-label={t('Details')}>•••</summary><div><small>{r.path}</small>{#if r.transferable}<button disabled={!!busy||disabled} onclick={()=>transfer(r)}>{t('Copy')}</button>{/if}{#if r.relocatable}<button disabled={!!busy||disabled} onclick={()=>relocate(r,true)}>{t('Relocate with junction')}</button><button disabled={!!busy||disabled} onclick={()=>relocate(r,false)}>{t('Copy')}</button>{/if}<QuickActions id={r.id}/></div></details>{/if}
     <b>{size(r.uniqueBytes)}{#if r.uniqueBytes!==r.bytes}<small class="sub"> / {size(r.bytes)}</small>{/if}</b>
     <div class="row-actions">
      <button type="button" class="row-act" disabled={!!busy||disabled||!canQuarantineRow(r)} title={!canQuarantineRow(r)?blockLabel(r):undefined} onclick={()=>execute(false,[r])}><ShieldCheck/>{t('Quarantine')}</button>
      <button type="button" class="row-act danger" disabled={!!busy||disabled||!canDeleteRow(r)} title={!canDeleteRow(r)?blockLabel(r):undefined} onclick={()=>reviewDeletion([r])}><Trash2/>{t('Delete permanently')}</button>
     </div>
    </div>
   </div>
   {/each}
  {:else}
   {#if scan.rows.length>0&&(query.trim()||platformFilter||filter!=='all')}
    <div class="empty-filter"><Illustration kind="search"/><div><p role="status">{t('No matches')}</p><button type="button" onclick={()=>{clearSelection();revealCopies()}}>{t('Reset')}</button></div></div>
   {:else}
    <div class="empty-filter"><Illustration kind="ai"/><p class="empty">{t('No AI models or ML caches found in scanned locations. Add a custom folder if your models live elsewhere.')}</p></div>
   {/if}
  {/each}
 </article>

 {#if scan.duplicateBytes>0}
  <p class="footnote">{t('Equal sizes are sampled at the start, middle and end (64 KiB each). Copies require a full SHA-256 match.')} {t('Shared links may save no space.')} {t('Apps may download models again.')}</p>
 {/if}

 {#if visible.length}
  {#if overLimit}<p role="alert">{t('Select at most {0} items at a time.',batchLimit)}</p>{/if}
  <dialog {@attach confirmationKeys} bind:this={review} onclose={finishReview} aria-label={t('Delete permanently?')}>
   <form method="dialog">
    <h2>{t('Delete permanently?')}</h2>
    <p>{t('Permanent deletion cannot be undone.')}</p>
    <p>{t('Selected')} · {reviewRows.length} · {t('Exclusive data')}: {size(reviewExclusive)}</p>
    {#if sharingRows.length}
     <div class="shared-choice">
      <p><strong>{t('Shared layers with other models')}: {size(reviewSharedBytes)}</strong></p>
      <small>{t('Removing only this model frees no shared layer bytes; deleting all models using them frees the shared layers.')}</small>
      <label class="share-toggle"><input type="checkbox" bind:checked={includeSharers}/> {t('Also delete {0} sharing model(s)',sharingRows.length)}</label>
      <ul class="sharing-list">
       {#each sharingRows as s (s.id)}
        <li>{privacy?'••••':(s.label??s.name)} · {size(s.bytes)}</li>
       {/each}
      </ul>
     </div>
    {:else if reviewSharedBytes>0}
     <p><small>{t('Shared layers with other models')}: {size(reviewSharedBytes)}</small></p>
    {/if}
    <p><b>{t('Estimated bytes')}: {size(reviewBytes)} · {reviewBytes.toLocaleString(document.documentElement.lang)}</b></p>
    <!-- svelte-ignore a11y_no_noninteractive_tabindex (keyboard scrolling inside the bounded review list) -->
    <ul tabindex="0" aria-label={t('Selected')}>
     {#if reviewing}
      {#each reviewRows as row,index (row.id)}
       <li>{row.platform} · {privacy?t('Selected')+' '+(index+1):row.label??row.name} · {size(row.bytes)}
        {#if (row.files??0)>1}<small>{t('Files')}: {row.files}</small>{/if}
        {#if !privacy}<small>{row.path}</small>{/if}
       </li>
      {/each}
     {/if}
    </ul>
    <footer>
     <button value="cancel">{t('Cancel')}</button>
     <button value="delete" class="danger-cta">{t('Delete permanently')}</button>
    </footer>
   </form>
  </dialog>
  {#if selected.length}<div class="action-dock">
   <div class="dock-start">
    <b>{selected.length} · {size(selectedBytes)}</b>
    <button disabled={!!busy} onclick={()=>selectAll()}>
     {selected.length?t('Clear'):t('Select all')}
    </button>
   </div>
   <div class="dock-center">
    <button class="primary hero" disabled={overLimit||!selected.length||selectedRows.length!==selected.length||!canQuarantineSelected||!!busy} onclick={()=>execute(false)} title={!canQuarantineSelected&&selected.length?t('Direct delete only'):''}>
     <ShieldCheck/>{t('Move to Quarantine')}
    </button>
    <button class="danger-cta" disabled={overLimit||!selected.length||selectedRows.length!==selected.length||!!busy} onclick={()=>reviewDeletion()}>
     <Trash2/>{t('Delete permanently')}
    </button>
   </div>
  </div>{/if}
 {/if}
 <AiLocations rows={scan.locations} {privacy} disabled={!!busy||disabled} remove={index=>run('ai.folders.remove',{index})}/>
{/if}

<style>
 dialog form{overflow-wrap:anywhere}
 dialog h2{margin:0}
 dialog ul{list-style:none;padding:0;max-height:30vh;overflow:auto}
 dialog li{padding:8px 0;border-top:1px solid var(--hairline)}
 dialog small{display:block;overflow-wrap:anywhere}
 dialog footer{display:flex;gap:8px;justify-content:flex-end;flex-wrap:wrap;padding:0}
 dialog button{width:auto;white-space:normal}
 .actions,.bar,.title,.stats-right,.toolbar-end,.row-end{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .toolbar-end{margin-left:auto;gap:12px}
 .list{margin-top:6px;padding:8px 18px}
 .list h3{margin:4px 0;font-size:13px;color:var(--muted)}
 .model-row{display:flex;align-items:center;gap:10px;border-top:1px solid var(--hairline);padding:5px 0;flex-wrap:wrap}
 .model-more{position:relative}
 .model-more summary{cursor:pointer;list-style:none;padding:8px}
 .model-more>div{position:absolute;right:0;top:100%;width:min(300px,50vw);z-index:5;overflow-wrap:anywhere;padding:12px;background:var(--panel);box-shadow:var(--shadow-float);border-radius:12px}
 .model-row:first-of-type{border-top:0}
 .model-row label{flex:1 1 280px;min-width:0;display:flex;align-items:center;gap:12px;padding:2px 0;cursor:pointer}
 .row-end{margin-left:auto;flex:none;gap:10px;max-width:100%;min-width:0}
 @media (max-width:560px){.row-end{flex:1 1 100%;justify-content:flex-end}}
 .row-end b{min-width:86px;text-align:right;font-weight:620;font-size:14.5px}
 .summary-grid{display:flex;align-items:center;gap:8px 20px;flex-wrap:wrap;margin:8px 0}
 .summary-grid div{display:flex;align-items:baseline;gap:6px}
 .summary-grid small{font-size:12px}
 .summary-grid b{font-size:14px;color:var(--ink);white-space:nowrap}
 .variants article{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,240px),1fr));gap:10px;padding:12px;margin:6px 0}
 .variant{display:grid;justify-items:start;gap:6px;min-width:0;overflow-wrap:anywhere}
 .variant b{color:var(--ink);font-size:14px}
 .variant small,.variants p{color:var(--muted);font-size:13px}
 .variants p{margin:4px 0}
 .hw-ctl input[type=range]{width:128px;accent-color:var(--blue)}
 .hw-ctl b{min-width:4ch;font-variant-numeric:tabular-nums}
 .hw-bar{display:flex;align-items:center;gap:8px 14px;flex-wrap:wrap;padding:10px 14px;margin:6px 0 10px;border-radius:14px;background:var(--panel);border:1px solid var(--hairline)}
 .hw-specs,.hw-controls{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .hw-controls{margin-left:auto}
 .hw-ctl{display:inline-flex;align-items:center;gap:6px;font-size:12.5px;color:var(--muted)}
 .hw-ctl select{margin:0;padding:4px 8px;min-height:30px;font-size:12.5px}
 .ctx-presets{display:inline-flex;gap:4px;flex-wrap:wrap}
 .ctx-chip{min-height:28px;padding:3px 9px;font-size:12px;border-radius:999px;border:1px solid var(--hairline);background:var(--surface-recessed);color:var(--ink)}
 .ctx-chip.active{background:var(--tint);border-color:var(--blue);color:var(--blue);font-weight:620}
 .audit-body{display:flex;flex-direction:column;gap:8px;margin-top:8px}
 .audit-grid{display:flex;flex-wrap:wrap;gap:8px 18px}
 .audit-grid div{display:flex;align-items:baseline;gap:6px}
 .audit-grid small{font-size:12px;color:var(--muted)}
 .audit-grid b{font-size:13.5px;font-variant-numeric:tabular-nums}
 .audit-warn{color:var(--c-coral,#d9534f);font-size:12px;overflow-wrap:anywhere}
 .plan-card{display:flex;flex-direction:column;gap:6px;padding:10px 12px;border-radius:10px;background:var(--surface-recessed);border:1px solid var(--hairline)}
 .plan-head{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .plan-cmd{display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap}
 .plan-cmd code{font-size:12px;padding:2px 6px;border-radius:6px;background:var(--panel);overflow-wrap:anywhere}
 .hw-note{flex:1 0 100%;font-size:11.5px;color:var(--muted)}
 .model-path{font-variant-numeric:tabular-nums}
 .keep-btn{padding:7px 12px;font-size:12.5px;border:0;background:var(--surface-recessed);color:var(--ink);white-space:nowrap;min-height:34px}
 .row-actions{display:flex;gap:6px;flex-wrap:wrap;justify-content:flex-end}
 .row-act{display:inline-flex;align-items:center;gap:6px;min-height:36px;padding:7px 12px;font-size:12.5px;font-weight:600;border-radius:10px;border:1px solid var(--hairline);background:var(--surface-recessed);color:var(--ink);white-space:nowrap}
 .row-act:disabled{opacity:.45}
 .row-act.danger{color:var(--c-coral,#d9534f);border-color:color-mix(in srgb,var(--c-coral,#d9534f) 35%,var(--hairline))}
 :global(.row-act svg){width:15px;height:15px}
 .msg{display:flex;align-items:center;gap:10px;flex-wrap:wrap}
 .retry-btn{min-height:34px;padding:6px 14px}
 dialog .shared-choice{margin:10px 0;padding:10px 12px;border-radius:12px;border:1px solid var(--hairline);background:var(--surface-recessed)}
 dialog .shared-choice p{margin:0 0 6px}
 dialog .share-toggle{display:flex;align-items:center;gap:8px;margin-top:8px;font-weight:600;cursor:pointer}
 dialog .sharing-list{max-height:16vh;margin:6px 0 0}
 dialog .sharing-list li{padding:4px 0;font-size:13px}
 .actions,.stats-right{margin-left:auto}
 .bar{margin:5px 0}
 .bar select{margin:0}
 .bar input[type=search]{padding:7px 12px;border:1px solid var(--hairline);border-radius:10px;color:inherit;background:var(--surface-recessed);min-width:140px}
 .footnote{font-size:12.5px;color:var(--muted);margin:6px 4px 10px}
 .warn{display:flex;align-items:center;gap:12px;border-color:var(--blue);background:var(--tint);margin:10px 0}
 .err-btn{padding:5px 10px;font-size:13px;border:0;background:var(--surface-recessed);color:var(--ink)}
 .err-box{margin:8px 0 12px;padding:14px 18px}
 .err-box ul{margin:8px 0 0;padding:0;list-style:none;display:flex;flex-direction:column;gap:6px;max-height:180px;overflow:auto}
 .err-box li{display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:13px;color:var(--muted)}
 .err-box code{font-size:12px;color:var(--ink);overflow-wrap:anywhere}
 .meta{flex:1;min-width:0}
 .meta strong{font-size:15px;font-weight:620;overflow-wrap:anywhere;margin-right:4px}
 .meta small{display:block;overflow-wrap:anywhere;margin:3px 0 0}
 .block-hint{color:#e5a03a;font-weight:560}
 .tag{flex:none;max-width:100%;overflow-wrap:anywhere;font-size:11.5px;line-height:1.45;padding:2px 9px;border-radius:999px;background:var(--tint);color:var(--mint);font-weight:600}
 .tag.muted{background:var(--hover);color:var(--muted)}
 .tag.dup{background:var(--hover);color:var(--blue)}
 .tag.warn-tag{background:var(--hover);color:var(--ink)}
 .busyrow{opacity:.68}
 .empty{padding:18px 0}
 .empty-filter{display:flex;align-items:center;gap:16px;flex-wrap:wrap;padding:18px 6px}
 .blob-card summary,.reloc-card summary{cursor:pointer;color:var(--muted);font-size:13px}
 .blob-card,.reloc-card{margin:4px 0;padding:8px 12px;border-radius:12px;border:1px solid color-mix(in srgb,var(--c-violet) 32%,var(--hairline));background:linear-gradient(120deg,color-mix(in srgb,var(--c-violet) 8%,var(--panel)),var(--panel))}
 .blob-head{display:flex;align-items:baseline;justify-content:space-between;gap:10px;flex-wrap:wrap;margin-bottom:10px}
 .blob-list{display:flex;flex-direction:column;gap:8px}
 .blob-row{display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:8px 10px;border-radius:12px;background:var(--surface-recessed);border:1px solid var(--hairline)}
 .blob-models{display:flex;align-items:center;gap:6px;flex-wrap:wrap}
 .blob-link{color:var(--muted);font-size:12px}
 .sub{display:block;font-weight:400;font-size:11px}
 .live-scan{margin-top:8px;padding:16px 18px;display:flex;flex-direction:column;gap:12px}
 .live-head{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}
 .live-head strong{display:block;font-size:15px}
 .live-head small{color:var(--muted);font-size:12.5px}
 .live-stats{display:flex;align-items:baseline;gap:16px;flex-wrap:wrap}
 .live-stats span{display:inline-flex;align-items:baseline;gap:6px}
 .live-stats b{font-size:14.5px;font-variant-numeric:tabular-nums}
 .live-list{display:flex;flex-direction:column;border-top:1px solid var(--hairline)}
 .live-row{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:7px 0;border-bottom:1px solid var(--hairline);flex-wrap:wrap}
 .live-row:last-child{border-bottom:0}
 .live-meta{display:flex;align-items:center;gap:8px;flex-wrap:wrap;min-width:0;flex:1}
 .live-meta strong{font-size:14px;font-weight:600;overflow-wrap:anywhere}
 .live-row b{font-size:14px;font-variant-numeric:tabular-nums}
 .live-skeletons{display:flex;flex-direction:column;gap:10px;padding:4px 0}
 .live-sk{height:38px;border-radius:10px}
 .live-empty{margin-top:8px;display:flex;align-items:center;gap:16px;flex-wrap:wrap;padding:20px 18px}
 .live-empty p{margin:0 0 10px;color:var(--muted)}
</style>
