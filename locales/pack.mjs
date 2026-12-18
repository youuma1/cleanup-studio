import {readFileSync,writeFileSync,mkdirSync,readdirSync} from 'node:fs'
import {brotliCompressSync,constants} from 'node:zlib'
const english=JSON.parse(readFileSync(new URL('en.json',import.meta.url),'utf8'))
const out=process.argv[2]
mkdirSync(out,{recursive:true})
for(const file of readdirSync(import.meta.dirname).filter(x=>x.endsWith('.json'))){
 const dict=JSON.parse(readFileSync(new URL(file,import.meta.url),'utf8'))
 writeFileSync(out+'/'+file.slice(0,-5)+'.br',brotliCompressSync(JSON.stringify(['metadata.json','en.json'].includes(file)?dict:Object.keys(english).map(key=>dict[key]??english[key])),{params:{[constants.BROTLI_PARAM_QUALITY]:11}}))
}
