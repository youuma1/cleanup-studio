import {tweakIds} from '../labels'

const advanced='Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced'
const policy='Software\\Policies\\Microsoft\\Windows\\'
const names='HideFileExt Hidden LaunchTo DisableSearchBoxSuggestions TaskbarEndTask TaskbarAl LastActiveClick DisallowShaking MouseSpeed,MouseThreshold1,MouseThreshold2 Flags HideRecommendedSection HideRecommendedPersonalizedSites DisableThirdPartySuggestions DisableTailoredExperiencesWithDiagnosticData DisableAIDataAnalysis DisableClickToDo TurnOffWindowsCopilot'.split(' ')
const catalog=tweakIds.map((id,i)=>{
 const ai=i>=14
 const key=i===4?advanced+'\\TaskbarDeveloperSettings':i===8?'Control Panel\\Mouse':i===9?'Control Panel\\Accessibility\\StickyKeys':
  i===3||i>=10?policy+(i===16?'WindowsCopilot':ai?'WindowsAI':i>=12?'CloudContent':'Explorer'):advanced
 const diff=names[i].split(',').map((name,j)=>({
  path:'HKCU\\'+key+'\\'+name,kind:i===8||i===9?'REG_SZ':'REG_DWORD',
  now:i===8?['"1"','"6"','"10"'][j]:i===9?'"510"':i===0||i===5?'1':i===1?'2':i===2?'0':i===3||i>=10?'missingKey':'missingValue',
  next:i===8?'"0"':i===9?'"506"':i===0||i===5?'0':'1'
 }))
 return {id,diff,scope:ai?'ReadOnlyDiagnostic':'Hkcu',revision:1,compatible:true,privacy:i>=10,
  category:i<4?'Explorer':i<8?'Taskbar':i<10?'Input':'Privacy',
  refresh:ai?'Policy only':i<7&&i!==3?'ExplorerRefresh':'SignOut'}
})
let ubr=1
const history=new Map<string,{values:string[],ubr:number}>()
function list(privacy:boolean,undo=false){
 return catalog.map(x=>{
  const saved=history.get(x.id),ai=x.scope!=='Hkcu'
  const on=!ai&&x.diff.every(d=>d.now===d.next)
  const before=!!saved&&x.diff.every((d,i)=>d.now===saved.values[i])
  const conflict=!!saved&&!on&&!before
  const diff=privacy?null:x.diff.map((d,i)=>{
   const original=saved?.values[i]??d.now
   return {...d,next:undo?original:d.next,before:original}
  })
  return {...x,diff,on,saved:!!saved,stage:saved?'applied':null,blocked:ai||conflict||on,
   osBuild:26100,ubr,buildChanged:!!saved&&saved.ubr!==ubr,before,after:on,desired:on,
   drift:!!saved&&!on,conflict,reason:ai?'Policy only':null,
   user:ai&&!privacy?'missingValue':null,machine:ai&&!privacy?(x.id==='ai.recall'?'1':'missingKey'):null}
 })
}
function validate(ids:string[]){
 if(!Array.isArray(ids)||!ids.length||ids.length>64||ids.length!==new Set(ids).size||
  ids.some(id=>!catalog.some(x=>x.id===id&&x.scope==='Hkcu')))throw Error()
 return ids
}
let plan:{planId:string,undo:boolean,ids:string[],snapshot:string,expires:number}|undefined
export function simulate(method:string,p:any,privacy:boolean){
 const rows=list(privacy)
 switch(method){
  case 'tweaks.list':case 'tweaks.recheck':return rows
  case 'tweaks.refresh':return true
  case 'tweaks.simulate':{
   ubr++
   const active=catalog.filter(x=>history.has(x.id)&&x.diff.every(d=>d.now===d.next))
   active.slice(0,2).forEach((x,i)=>x.diff.forEach((d,j)=>{
    d.now=i?(d.kind==='REG_SZ'?'"9"':'9'):history.get(x.id)!.values[j]
   }))
   return list(privacy)
  }
  case 'tweaks.export':return {profile:JSON.stringify({schema:1,catalog:1,ids:validate(p.ids)})}
  case 'tweaks.import':{
   if(new TextEncoder().encode(p.profile).length>32768)throw Error()
   const data=JSON.parse(p.profile)
   if(data.schema!==1||data.catalog!==1||Object.keys(data).length!==3||(p.profile.match(/:/g)||[]).length!==3)throw Error()
   return {ids:validate(data.ids)}
  }
  case 'tweaks.prepare':{
   const undo=p.action==='undo',ids=validate(p.ids)
   const selected=list(privacy,undo).filter(x=>ids.includes(x.id))
   if(selected.some(x=>undo?!x.saved:x.blocked))throw Error()
   const planId=crypto.randomUUID()
   plan={planId,undo,ids,snapshot:JSON.stringify(rows),expires:Date.now()+60000}
   return {planId,rows:selected,ids,osBuild:26100,ubr,privacyMode:privacy,ttl:60}
  }
  case 'tweaks.execute':{
   const current=plan
   plan=undefined
   if(!current||!p.confirmed||current.planId!==p.planId||Date.now()>=current.expires||current.snapshot!==JSON.stringify(rows))throw Error()
   const results=current.ids.map(id=>{
    const row=rows.find(x=>x.id===id)!
    if(row.conflict)return {id,status:'conflict'}
    const x=catalog.find(x=>x.id===id)!
    if(!history.has(id))history.set(id,{values:x.diff.map(d=>d.now),ubr})
    x.diff.forEach((d,i)=>d.now=current.undo?history.get(id)!.values[i]:d.next)
    if(current.undo)history.delete(id)
    return {id,status:current.undo&&row.before?'unchanged':'ok'}
   })
   return {done:results.filter(x=>x.status!=='conflict').length,results}
  }
  default:throw Error()
 }
}
