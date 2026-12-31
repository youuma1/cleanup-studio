import assert from 'node:assert/strict'
import {catalog,parseDictionary} from '../locales/catalog.mjs'
assert.throws(()=>parseDictionary(String.raw`{"x":"a","\u0078":"b"}`,'test'),/Duplicate key/)
assert.throws(()=>parseDictionary('{"key":null}','test'),/Invalid locale/)
const {en,translations}=catalog()
for(const [code,values] of Object.entries(translations)){
 const decoded=Object.fromEntries(Object.entries(en).map(([key,text],i)=>[key,values[i]??text]))
 assert.deepEqual(decoded,JSON.parse(readFileSync(new URL('../locales/'+code+'.json',import.meta.url))))
}
import {readFileSync} from 'node:fs'
import {memoryEstimate,variants} from '../ui/model-memory.ts'
assert.deepEqual(['fp16','q8','q4'].map(q=>memoryEstimate(1024,64,2,q).kv),[128,68,36])
const variant=(quant,arch='llama')=>({kind:'model',name:'Atlas-7B-'+quant+'.gguf',gguf:{quant,arch,paramsLabel:'7B'}})
assert.equal(variants([variant('Q4_K_M'),variant('Q5_K_M'),variant('Q8_0','other'),{...variant('Q6_K'),partial:true}])[0].length,2)
assert.equal(variants([variant('Q4_K_M'),variant('Q4_K_M')]).length,0)
import {searchMatcher} from '../ui/command-search.ts'
assert(searchMatcher('MANUEL parametres')('Paramètres manuel.pdf'))
assert(searchMatcher('  ')('設定'))
assert(searchMatcher('設定 2026')('2026 設定.txt'))
assert(searchMatcher('item-3.zip')('item-3.zip'))
assert(!searchMatcher('item-3.zip')('item-13.zip'))
assert(!searchMatcher('resume missing')('Résumé.pdf'))
import {diskProgress,quantity} from '../ui/progress.ts'
const ru=JSON.parse(readFileSync(new URL('../locales/ru.json',import.meta.url)))
for(const [n,word] of [[1,'игра'],[2,'игры'],[5,'игр'],[11,'игр'],[21,'игра'],[19274,'объекта']]){
 assert.equal(quantity(n,n===19274?'file':'game','ru',key=>ru[key]),n.toLocaleString('ru')+' '+word)
}
import {formatSize,quarantineSize} from '../ui/format.ts'
for(const [n,word] of [[11,'объектов'],[12,'объектов'],[13,'объектов'],[14,'объектов'],[51811,'объектов'],[21,'объект'],[22,'объекта']]){
 assert.equal(quantity(n,'file','ru',key=>ru[key]),n.toLocaleString('ru')+' '+word)
}
assert.deepEqual([0,1000,474990000,1250000000,1e12].map(n=>formatSize(n,'ru',key=>ru[key])),['0 Б','1,00 КБ','474,99 МБ','1,25 ГБ','1,00 ТБ'])
assert.equal(formatSize(1250000000,'en',key=>key),'1.25 GB')
assert.equal(formatSize(1250000000,'de',key=>key),'1,25 GB')
assert.equal(formatSize(15,'de',key=>key),'15 B')
assert.equal(formatSize(1250000000,'en',key=>key),'1.25 GB')
assert.equal(formatSize(Number.NaN,'en',key=>key),'0 B')
assert.equal(formatSize(Number.POSITIVE_INFINITY,'ru',key=>ru[key]),'0 Б')
assert.equal(quarantineSize(0,3,'ru',key=>ru[key]),'< 1 КБ')
assert.equal(quarantineSize(6,3,'ru',key=>ru[key]),'< 1 КБ')
assert.equal(quarantineSize(1000,1,'ru',key=>ru[key]),'1,00 КБ')
assert.equal(quarantineSize(0,0,'ru',key=>ru[key]),'0 Б')
const top=[{name:'a'},{name:'b'},{name:'c'}]
let meter={files:10,top}
for(const next of [{files:8},{files:12,top:[]},{files:11}]){
 const merged=diskProgress(meter,next)
 assert.ok(merged.files>=meter.files)
 assert.deepEqual(merged.top,top)
 meter=merged
}
assert.equal(meter.files,12)
assert.deepEqual(diskProgress(meter,{files:15,top:[top[1]]}).top,[top[1]])
assert.equal(diskProgress({files:0},{files:1}).top,undefined)

import {canAutoPickByDate,chooseDuplicateKeeper,selectDuplicatesByStrategy} from '../ui/duplicate-selection.ts'
{
 // Newest alphabetically LAST (path order != chronological order)
 const groupLastNewer={hash:'h1',rows:[
  {id:'a',name:'C:\\Alpha\\clip.mp4',bytes:100,keep:true,blocked:false,lastWriteUtc:'2024-01-10T00:00:00.000Z',hasDate:true},
  {id:'z',name:'C:\\Zeta\\clip.mp4',bytes:100,keep:false,blocked:false,lastWriteUtc:'2026-06-15T12:00:00.000Z',hasDate:true}
 ]}
 assert.equal(canAutoPickByDate([groupLastNewer]),true)
 assert.equal(chooseDuplicateKeeper(groupLastNewer.rows,'newest')?.id,'z')
 assert.equal(chooseDuplicateKeeper(groupLastNewer.rows,'oldest')?.id,'a')
 assert.deepEqual(selectDuplicatesByStrategy([groupLastNewer],'newest').ids,['a'])
 assert.deepEqual(selectDuplicatesByStrategy([groupLastNewer],'oldest').ids,['z'])

 // Newest alphabetically FIRST
 const groupFirstNewer={hash:'h2',rows:[
  {id:'a',name:'C:\\Alpha\\long-dir\\clip.mp4',bytes:100,keep:false,blocked:false,lastWriteUtc:'2026-07-01T00:00:00.000Z',hasDate:true},
  {id:'z',name:'C:\\Z\\clip.mp4',bytes:100,keep:true,blocked:false,lastWriteUtc:'2023-02-01T00:00:00.000Z',hasDate:true}
 ]}
 assert.equal(chooseDuplicateKeeper(groupFirstNewer.rows,'newest')?.id,'a')
 assert.equal(chooseDuplicateKeeper(groupFirstNewer.rows,'oldest')?.id,'z')
 assert.equal(chooseDuplicateKeeper(groupFirstNewer.rows,'shortest')?.id,'z')

 // Equal timestamps break ties deterministically by path regardless of array order
 const equalForward=[
  {id:'a',name:'C:\\A\\x.bin',bytes:100,keep:false,blocked:false,lastWriteUtc:'2026-05-05T00:00:00.000Z',hasDate:true},
  {id:'b',name:'C:\\B\\x.bin',bytes:100,keep:false,blocked:false,lastWriteUtc:'2026-05-05T00:00:00.000Z',hasDate:true}
 ]
 const equalReversed=[equalForward[1],equalForward[0]]
 assert.equal(chooseDuplicateKeeper(equalForward,'newest')?.id,'a')
 assert.equal(chooseDuplicateKeeper(equalReversed,'newest')?.id,'a')
 assert.equal(chooseDuplicateKeeper(equalForward,'oldest')?.id,'a')
 assert.equal(chooseDuplicateKeeper(equalReversed,'oldest')?.id,'a')

 // Missing or unreadable date MUST refuse date strategies instead of falling back to list position
 const missingDate={hash:'h3',rows:[
  {id:'a',name:'C:\\A\\x.bin',bytes:100,keep:true,blocked:false,lastWriteUtc:'2026-05-05T00:00:00.000Z',hasDate:true},
  {id:'b',name:'C:\\B\\x.bin',bytes:100,keep:false,blocked:false,lastWriteUtc:null,hasDate:false}
 ]}
 assert.equal(canAutoPickByDate([missingDate]),false)
 assert.equal(chooseDuplicateKeeper(missingDate.rows,'newest'),null)
 assert.equal(chooseDuplicateKeeper(missingDate.rows,'oldest'),null)
 assert.equal(selectDuplicatesByStrategy([missingDate],'newest').incompleteDates,true)
 assert.deepEqual(selectDuplicatesByStrategy([missingDate],'newest').ids,[])
 assert.equal(chooseDuplicateKeeper(missingDate.rows,'shortest')?.id,'a')
}

import {buildSunburstSlices,sunburstArcPath} from '../ui/sunburst-math.ts'
{
 for(const count of [1, 8, 12, 13]){
  const items=Array.from({length:count},(_,i)=>({id:'n'+i,name:'Dir '+i,bytes:(count-i)*100}))
  const total=items.reduce((s,x)=>s+x.bytes,0)
  const {slices,denominator}=buildSunburstSlices(items,total,'Other',8)
  assert.equal(denominator,total)
  assert.ok(slices.length<=8,`expected <= 8 slices for ${count}, got ${slices.length}`)
  const fracSum=slices.reduce((s,x)=>s+x.frac,0)
  const angleSum=slices.reduce((s,x)=>s+(x.end-x.start),0)
  assert.ok(Math.abs(fracSum-1)<1e-9,`frac sum for ${count}: ${fracSum}`)
  assert.ok(Math.abs(angleSum-Math.PI*2)<1e-9,`angle sum for ${count}: ${angleSum}`)
  for(const s of slices){
   assert.ok(Math.abs((s.end-s.start)/(Math.PI*2)-s.frac)<1e-9,`angle/frac mismatch on ${s.item.id}`)
  }
  if(count===1){
   const d=sunburstArcPath(130,130,68,114,slices[0].start,slices[0].end,true)
   assert.equal((d.match(/A/g)??[]).length,4,'single full ring uses two outer + two inner 180-deg arcs')
  }
  if(count>8){
   const other=slices.find(s=>s.item.id==='other')
   assert.ok(other,'tail > 8 collapsed into explicit Other slice')
   const expectedTail=items.slice(7).reduce((s,x)=>s+x.bytes,0)
   assert.equal(other.item.bytes,expectedTail)
  }
 }
 // Residual when total > sum(items) also becomes explicit Other slice with unified denominator
 const partial=buildSunburstSlices([{id:'a',name:'A',bytes:300}],1000,'Other',8)
 assert.equal(partial.denominator,1000)
 assert.equal(partial.slices.length,2)
 assert.ok(Math.abs(partial.slices[0].frac-0.3)<1e-9)
 assert.ok(Math.abs(partial.slices[1].frac-0.7)<1e-9)
}

import {shortcut} from '../ui/shortcuts.ts'
{
 const key=(opts)=>({defaultPrevented:false,metaKey:false,isComposing:false,ctrlKey:false,altKey:false,shiftKey:false,target:null,key:'',code:'',...opts})
 assert.equal(shortcut(key({key:'/',code:'Slash'})),'find')
 assert.equal(shortcut(key({ctrlKey:true,key:'f',code:'KeyF'})),'find')
 assert.equal(shortcut(key({ctrlKey:true,key:'k',code:'KeyK'})),'palette')
 assert.equal(shortcut(key({key:'F5',code:'F5'})),'refresh')
 assert.equal(shortcut(key({key:'?',shiftKey:true,code:'Slash'})),'help')
 // Simulate editable element check
 const prevHtml=globalThis.HTMLElement
 class FakeEl{isContentEditable=false;closest(sel){return sel.includes('input')?this:null}}
 globalThis.HTMLElement=FakeEl
 try{
  const input=new FakeEl()
  assert.equal(shortcut(key({target:input,key:'/',code:'Slash'})),undefined)
  assert.equal(shortcut(key({target:input,key:'?',shiftKey:true,code:'Slash'})),undefined)
  assert.equal(shortcut(key({target:input,altKey:true,key:'ArrowLeft',code:'ArrowLeft'})),undefined)
  assert.equal(shortcut(key({target:input,ctrlKey:true,key:'k',code:'KeyK'})),'palette')
  assert.equal(shortcut(key({target:input,ctrlKey:true,key:'f',code:'KeyF'})),'find')
  assert.equal(shortcut(key({target:input,key:'F5',code:'F5'})),'refresh')
 }finally{
  if(prevHtml===undefined)delete globalThis.HTMLElement
  else globalThis.HTMLElement=prevHtml
 }
}

{
 const preferred = String.raw`C:\Проекты и тесты`
 let seed = 0x4c3a102e
 for (let i=0;i<64;i++) {
  seed = (Math.imul(seed,1664525)+1013904223)>>>0
  const rows = Array.from({length:2+seed%9},(_,j)=>({
   id:String(j),name:`${preferred}${j===0?'':'-older'}\\file${j}.bin`,bytes:10,
   keep:false,blocked:false,lastWriteUtc:new Date(j*1000).toISOString()
  }))
  const group = {hash:String(i),rows}
  for(const strategy of ['shortest','newest','oldest','folder']){
   const plan=selectDuplicatesByStrategy([group],strategy,preferred.toUpperCase())
   assert.equal(plan.ids.length,rows.length-1)
   assert.ok(!plan.ids.includes(plan.keepers.get(group.hash)))
   if(strategy==='folder')assert.equal(plan.keepers.get(group.hash),'0')
   const protectedGroup={...group,rows:[{...rows[0],links:2},...rows.slice(1)]}
   assert.deepEqual(selectDuplicatesByStrategy([protectedGroup],strategy,preferred).ids,[])
  }
  assert.deepEqual(selectDuplicatesByStrategy([group],'folder',preferred+'-missing').ids,[])
 }
}
