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
