import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {diskProgress,quantity} from '../ui/progress.ts'
const ru=JSON.parse(readFileSync(new URL('../locales/ru.json',import.meta.url)))
for(const [n,word] of [[1,'игра'],[2,'игры'],[5,'игр'],[11,'игр'],[21,'игра'],[19274,'объекта']]){
 assert.equal(quantity(n,n===19274?'file':'game','ru',key=>ru[key]),n+' '+word)
}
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
