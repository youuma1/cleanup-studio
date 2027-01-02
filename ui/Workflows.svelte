<script lang="ts">
 import {Sparkles,Play,CheckCircle2,ArrowRight,History,ShieldCheck,X} from '@lucide/svelte'
 import {call} from './rpc'
 import {t} from './locale.svelte'

 type StepResult={
   id:string
   label:string
   detail:string
   bytes:number
   count:number
   status:'ready'|'skipped'|'done'
   route:string
   action?:'cleanup'|'snapshot'|'navigate'
 }

 type WorkflowId='hygiene'|'project'|'audit'

 let {
   privacy,
   disabled,
   size,
   busy=$bindable(),
   onOpenCleanup,
   onNavigate
 }:{
   privacy:boolean
   disabled:boolean
   size:(n:number)=>string
   busy:string
   onOpenCleanup:(profile:number)=>Promise<void>
   onNavigate:(route:string)=>void
 }=$props()

 let open=$state(false)
 let activeId=$state<WorkflowId|null>(null)
 let runningStep=$state('')
 let steps=$state<StepResult[]>([])
 let checked=$state<Record<string,boolean>>({})
 let doneSummary=$state('')
 let error=$state('')

 const catalog=$derived([
   {id:'hygiene' as WorkflowId,title:t('Weekly safe hygiene'),desc:t('Preview safe caches, custom rules, and a fresh startup snapshot.')},
   {id:'project' as WorkflowId,title:t('Project space prep'),desc:t('Preview developer caches, build stores, and local AI models.')},
   {id:'audit' as WorkflowId,title:t('Startup and updates audit'),desc:t('Check startup entries, browser extensions, and pending app updates.')}
 ])

 let totalBytes=$derived(steps.reduce((s,x)=>s+x.bytes,0))

 export function start(id:WorkflowId){
   open=true
   void preview(id)
 }

 async function preview(id:WorkflowId){
   if(busy||disabled)return
   busy='workflow';activeId=id;steps=[];checked={};doneSummary='';error='';runningStep=''
   const collected:StepResult[]=[]
   try{
     if(id==='hygiene'){
       runningStep=t('Cleanup')
       const scan=await call<{rows?:{bytes:number,count:number,selected:boolean}[]}>('cleanup.scan',{profile:0})
       const rows=scan?.rows??[]
       const selBytes=rows.filter(r=>r.selected).reduce((s,r)=>s+r.bytes,0)
       const selCount=rows.filter(r=>r.selected).reduce((s,r)=>s+r.count,0)
       collected.push({id:'clean-basic',label:t('Cleanup')+' · '+t('Basic'),detail:t('Preview only'),bytes:selBytes,count:selCount,status:'ready',route:'cleanup',action:'cleanup'})

       runningStep=t('Custom cleanup rules')
       try{
         const rules=await call<{id:string,name:string,enabled:boolean}[]>('filters.list',{})
         const enabled=(rules??[]).filter(r=>r.enabled).length
         collected.push({id:'rules',label:t('Custom cleanup rules'),detail:t('Enabled rules')+': '+enabled,bytes:0,count:enabled,status:enabled>0?'ready':'skipped',route:'cleanup',action:'navigate'})
       }catch{
         collected.push({id:'rules',label:t('Custom cleanup rules'),detail:t('Unavailable'),bytes:0,count:0,status:'skipped',route:'cleanup',action:'navigate'})
       }

       runningStep=t('Startup snapshots')
       collected.push({id:'snap',label:t('Startup snapshots'),detail:t('Save baseline snapshot on confirmation'),bytes:0,count:1,status:'ready',route:'startup',action:'snapshot'})
     }else if(id==='project'){
       runningStep=t('Cleanup')+' · '+t('Developer')
       const scan=await call<{rows?:{bytes:number,count:number,selected:boolean}[]}>('cleanup.scan',{profile:2})
       const rows=scan?.rows??[]
       const selBytes=rows.filter(r=>r.selected).reduce((s,r)=>s+r.bytes,0)
       const selCount=rows.filter(r=>r.selected).reduce((s,r)=>s+r.count,0)
       collected.push({id:'clean-dev',label:t('Cleanup')+' · '+t('Developer'),detail:t('Preview only'),bytes:selBytes,count:selCount,status:'ready',route:'cleanup',action:'cleanup'})

       runningStep=t('Dev Space')
       try{
         const dev=await call<{caches?:{bytes:number}[],docker?:{reclaimableBytes?:number}[]}>('dev.inspect')
         const cacheBytes=(dev?.caches??[]).reduce((s,c)=>s+(c.bytes??0),0)
         const dockerBytes=(dev?.docker??[]).reduce((s,d)=>s+(d.reclaimableBytes??0),0)
         collected.push({id:'dev-store',label:t('Dev Space'),detail:t('Read only'),bytes:cacheBytes+dockerBytes,count:(dev?.caches?.length??0)+(dev?.docker?.length??0),status:'ready',route:'dev',action:'navigate'})
       }catch{
         collected.push({id:'dev-store',label:t('Dev Space'),detail:t('Read only'),bytes:0,count:0,status:'skipped',route:'dev',action:'navigate'})
       }

       runningStep=t('AI Radar')
       try{
         const ai=await call<{totalModels?:number,duplicateBytes?:number,totalBytes?:number}>('ai.scan')
         collected.push({id:'ai-models',label:t('AI Radar'),detail:t('Confirmed independent copies'),bytes:ai?.duplicateBytes??0,count:ai?.totalModels??0,status:'ready',route:'ai',action:'navigate'})
       }catch{
         collected.push({id:'ai-models',label:t('AI Radar'),detail:t('Unavailable'),bytes:0,count:0,status:'skipped',route:'ai',action:'navigate'})
       }
     }else{
       runningStep=t('Startup')
       try{
         const st=await call<unknown[]>('hub.list',{tab:'startup',unknown:false})
         collected.push({id:'startup-audit',label:t('Startup'),detail:t('Review startup items and browser extensions'),bytes:0,count:Array.isArray(st)?st.length:0,status:'ready',route:'startup',action:'navigate'})
       }catch{
         collected.push({id:'startup-audit',label:t('Startup'),detail:t('Unavailable'),bytes:0,count:0,status:'skipped',route:'startup',action:'navigate'})
       }

       runningStep=t('Updates')
       try{
         const up=await call<{rows?:unknown[]}|unknown[]>('hub.list',{tab:'winget',unknown:false})
         const pending=Array.isArray(up)?up.length:(up?.rows?.length??0)
         collected.push({id:'updates-audit',label:t('Updates'),detail:t('Review pending app updates'),bytes:0,count:pending,status:'ready',route:'apps',action:'navigate'})
       }catch{
         collected.push({id:'updates-audit',label:t('Updates'),detail:t('Unavailable'),bytes:0,count:0,status:'skipped',route:'apps',action:'navigate'})
       }

       collected.push({id:'snap',label:t('Startup snapshots'),detail:t('Save baseline snapshot on confirmation'),bytes:0,count:1,status:'ready',route:'startup',action:'snapshot'})
     }

     steps=collected
     const init:Record<string,boolean>={}
     for(const s of collected)init[s.id]=s.status==='ready'
     checked=init
   }catch(e){
     error=e===-32800?t('Cancelled'):t('Operation unavailable. Check access and scan again.')
   }finally{busy='';runningStep=''}
 }

 async function applyStep(step:StepResult){
   if(busy||disabled)return
   if(step.action==='snapshot'&&!privacy){
     busy='workflow';error=''
     try{
       await call('boot.save',{})
       steps=steps.map(s=>s.id===step.id?{...s,status:'done'}:s)
       doneSummary=t('Startup snapshot saved. Nothing else was modified.')
     }catch{error=t('Operation unavailable or failed')}
     finally{busy=''}
     return
   }
   if(step.action==='cleanup'){
     const profile=activeId==='project'?2:0
     await onOpenCleanup(profile)
     return
   }
   onNavigate(step.route)
 }
</script>

<details class="wf-card" bind:open={open}>
 <summary><Sparkles/><span>{t('Maintenance workflows')}</span><small>{t('Preview first · confirm every step')}</small></summary>
 {#if open}
  <div class="wf-grid">
   {#each catalog as wf (wf.id)}
    <article class={['wf-item', { active: activeId===wf.id }]}>
     <div>
      <strong>{wf.title}</strong>
      <small>{wf.desc}</small>
     </div>
     <button type="button" class="primary" disabled={!!busy||disabled} onclick={()=>preview(wf.id)}>
      <Play/>{t('Preview')}
     </button>
    </article>
   {/each}
  </div>

  {#if busy==='workflow'}
   <div class="wf-status" role="status">
    <progress aria-label={t('Progress')}></progress>
    <span>{t('Scanning')} · {runningStep}</span>
    <button type="button" onclick={()=>call('cancel')}>{t('Cancel')}</button>
   </div>
  {/if}

  {#if error}<p role="alert" class="wf-err">{error}</p>{/if}

  {#if doneSummary}
   <div class="wf-done" role="status">
    <CheckCircle2/><span>{doneSummary}</span>
    <button type="button" class="dismiss" aria-label={t('Dismiss')} onclick={()=>doneSummary=''}><X/></button>
   </div>
  {/if}

  {#if steps.length}
   <div class="wf-review" role="region" aria-label={t('Unified preview')}>
    <div class="wf-review-head">
     <strong>{t('Unified preview')}</strong>
     {#if totalBytes>0}<span class="pill-badge" style:--tone="var(--c-emerald)">{t('Estimated bytes')}: {size(totalBytes)}</span>{/if}
     <div class="wf-links">
      <button type="button" disabled={!!busy||disabled} onclick={()=>onNavigate('vault')}><ShieldCheck/>{t('Quarantine')}</button>
      <button type="button" disabled={!!busy||disabled} onclick={()=>onNavigate('undo')}><History/>{t('Undo Center')}</button>
     </div>
    </div>
    {#each steps as step (step.id)}
     <div class="wf-step">
      <label>
       <input type="checkbox" bind:checked={checked[step.id]} disabled={step.status==='skipped'||step.status==='done'}/>
       <div>
        <strong>{step.label}</strong>
        <small>{step.detail}{#if step.count>0} · {step.count}{/if}{#if step.bytes>0} · {size(step.bytes)}{/if}</small>
       </div>
      </label>
      {#if step.status==='done'}
       <span class="pill-badge" style:--tone="var(--c-emerald)">{t('Done')}</span>
      {:else if checked[step.id]}
       <button type="button" disabled={!!busy||disabled||(step.action==='snapshot'&&privacy)} onclick={()=>applyStep(step)}>
        {step.action==='snapshot'?t('Save'):t('Review')}<ArrowRight/>
       </button>
      {/if}
     </div>
    {/each}
   </div>
  {/if}
 {/if}
</details>

<style>
 .wf-card{margin:10px 0;padding:10px 14px;border-radius:14px;border:1px solid var(--hairline);background:var(--panel)}
 .wf-card summary{display:flex;align-items:center;gap:8px;cursor:pointer;font-weight:620;flex-wrap:wrap}
 .wf-card summary small{margin-left:auto;font-weight:400;color:var(--muted);font-size:12.5px}
 .wf-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,220px),1fr));gap:10px;margin-top:12px}
 .wf-item{display:flex;flex-direction:column;justify-content:space-between;gap:10px;padding:12px 14px;border-radius:12px;background:var(--surface-recessed);border:1px solid var(--hairline);margin:0}
 .wf-item.active{border-color:var(--blue);background:var(--tint)}
 .wf-item strong{display:block;font-size:14px;margin-bottom:4px}
 .wf-item small{color:var(--muted);font-size:12.5px;display:block;line-height:1.4}
 .wf-item button{align-self:flex-start}
 .wf-status,.wf-done{display:flex;align-items:center;gap:10px;flex-wrap:wrap;margin-top:10px;padding:8px 12px;border-radius:10px;background:var(--surface-recessed)}
 .wf-err{color:var(--c-coral,#d9534f);margin:8px 0 0}
 .wf-review{margin-top:12px;padding:12px;border-radius:12px;background:var(--surface-recessed);border:1px solid var(--hairline);display:flex;flex-direction:column;gap:8px}
 .wf-review-head{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .wf-links{margin-left:auto;display:flex;gap:6px;flex-wrap:wrap}
 .wf-step{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;padding:8px 10px;border-radius:10px;background:var(--panel);border:1px solid var(--hairline)}
 .wf-step label{display:flex;align-items:center;gap:10px;flex:1 1 220px;min-width:0;cursor:pointer}
 .wf-step strong{display:block;font-size:13.5px}
 .wf-step small{display:block;color:var(--muted);font-size:12px}
</style>
