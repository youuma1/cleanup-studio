import {readFileSync, readdirSync} from 'node:fs'

// Locale files are flat JSON objects. JSON.parse alone silently keeps the last duplicate.
export function parseDictionary(text, name) {
 const dict=JSON.parse(text)
 if(!dict || typeof dict!=='object' || Array.isArray(dict) ||
    Object.values(dict).some(value=>typeof value!=='string'))throw Error('Invalid locale '+name)
 const keys=new Set()
 const folded=new Set()
 for(const match of text.matchAll(/"(?:[^"\\]|\\.)*"(\s*:)?/g)){
  if(!match[1])continue
  const key=JSON.parse(match[0].slice(0,-match[1].length))
  if(keys.has(key))throw Error('Duplicate key in '+name+' / '+key)
  const fold=key.toLowerCase()
  if(folded.has(fold))throw Error('Case-insensitive duplicate key in '+name+' / '+key)
  keys.add(key)
  folded.add(fold)
 }
 return dict
}

export function catalog(){
 const read=name=>parseDictionary(readFileSync(new URL(name+'.json',import.meta.url),'utf8'),name)
 const metadata=read('metadata')
 const en=read('en')
 const keys=Object.keys(en)
 const codes=Object.keys(metadata)
 const files=readdirSync(import.meta.dirname).filter(x=>x.endsWith('.json'))
 if(!codes.includes('en') || files.length!==codes.length+1 ||
    !codes.every(code=>files.includes(code+'.json')))throw Error('Locale inventory mismatch')
 const translations={}
 for(const code of codes){
  if(code==='en')continue
  const dict=read(code)
  if(Object.keys(dict).length!==keys.length || keys.some(k=>!Object.hasOwn(dict,k)))
   throw Error('Locale keys differ from English: '+code)
  translations[code]=keys.map(k=>dict[k]===en[k]?null:dict[k])
 }
 return {metadata,en,translations}
}
