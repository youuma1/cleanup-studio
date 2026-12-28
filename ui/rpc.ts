export const demo=false
interface Host extends EventTarget {
  postMessage(data:unknown):void
  postMessageWithAdditionalObjects(data:unknown,files:File[]):void
}
const host=(window as unknown as {chrome:{webview:Host}}).chrome.webview
let seq=0
const waiting=new Map<number,{method:string,resolve:(value:any)=>void,reject:(code:number)=>void}>()
function abortAll(code:number){
  for(const task of waiting.values())task.reject(code)
  waiting.clear()
}
window.addEventListener('pagehide',()=>abortAll(-32000))
export const events=new EventTarget()
host.addEventListener('message', e=>{
  const msg=(e as MessageEvent).data
  if(msg.jsonrpc!=='2.0')return
  if(msg.method){
    if(msg.operationId&&!waiting.has(msg.operationId))return
    events.dispatchEvent(new CustomEvent(msg.method,{detail:msg.params}))
    return
  }
  if(!Number.isSafeInteger(msg.id))return
  const task=waiting.get(msg.id)
  if(!task)return
  waiting.delete(msg.id)
  if(msg.error){
    task.reject(msg.error.code)
    if(msg.error.code===-32001)setTimeout(()=>events.dispatchEvent(new Event('changedSinceScan')),0)
    if(msg.error.code===-32003)setTimeout(()=>events.dispatchEvent(new Event('unexpectedStreams')),0)
  }
  else task.resolve(msg.result)
})
export function call<T>(method:string,params:object={},files?:File[]):Promise<T>{
  return new Promise((resolve,reject)=>{
    const id=++seq
    if(method==='cancel'){
      const passive=new Set(['cancel','folders.preview','ready','init','preferences','disk.drives','disk.forecast','disk.changes','disk.getNode','disk.getCategories','disk.getLargest','disk.getStale','disk.getGrowth'])
      const operationId=[...waiting].find(([,task])=>!passive.has(task.method))?.[0]
      if(!operationId){resolve(undefined as T);return}
      params={operationId}
    }
    const msg={jsonrpc:'2.0',id,method,params}
    waiting.set(id,{method,resolve,reject})
    try{
      if(files)host.postMessageWithAdditionalObjects(msg,files)
      else host.postMessage(msg)
    }catch(error){waiting.delete(id);reject(error)}
  })
}

export interface PerformResult{
 delta:number|null
 deletedBytes?:number
 deletedFiles?:number
 purged?:number
 entriesDeleted?:number
 locked?:number
 unverified?:number
 failed?:number
 notProcessed?:number
 results?:{id:string,status:string,reason:string,entries:number}[]
}
export async function perform(action:string,ids:string[],keepers?:string[]){
 const plan=await call<{planId:string}>('tools.prepare',{action,ids,keepers})
 return await call<PerformResult>('tools.execute',{planId:plan.planId,...(action.startsWith('purge')?{confirmed:true}:{})})
}
