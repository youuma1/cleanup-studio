interface Host extends EventTarget {
  postMessage(data:unknown):void
  postMessageWithAdditionalObjects(data:unknown,files:File[]):void
}
const host=(window as unknown as {chrome:{webview:Host}}).chrome.webview
let seq=0
const waiting=new Map<number,{resolve:(value:any)=>void,reject:(code:number)=>void}>()
export const events=new EventTarget()
host.addEventListener('message', e=>{
  const msg=(e as MessageEvent).data
  if(msg.jsonrpc!=='2.0')return
  if(msg.method){
    events.dispatchEvent(new CustomEvent(msg.method,{detail:msg.params}))
    return
  }
  const task=waiting.get(msg.id)
  if(!task)return
  waiting.delete(msg.id)
  if(msg.error)task.reject(msg.error.code)
  else task.resolve(msg.result)
})
export function call<T>(method:string,params:object={},files?:File[]):Promise<T>{
  return new Promise((resolve,reject)=>{
    const id=++seq
    const msg={jsonrpc:'2.0',id,method,params}
    waiting.set(id,{resolve,reject})
    try{
      if(files)host.postMessageWithAdditionalObjects(msg,files)
      else host.postMessage(msg)
    }catch(error){waiting.delete(id);reject(error)}
  })
}

export async function perform(action:string,ids:string[],keepers?:string[]){
 const plan=await call<{planId:string}>('tools.prepare',{action,ids,keepers})
 await call('tools.execute',{planId:plan.planId})
}
