import {writeFileSync,mkdirSync} from 'node:fs'
import {brotliCompressSync,constants} from 'node:zlib'
import {catalog} from './catalog.mjs'

const {metadata,en,translations}=catalog()
const out=process.argv[2]
mkdirSync(out,{recursive:true})
for(const [name,data] of Object.entries({metadata,en,...translations})){
 const bytes=brotliCompressSync(JSON.stringify(data),{params:{
  [constants.BROTLI_PARAM_MODE]:constants.BROTLI_MODE_TEXT,
  [constants.BROTLI_PARAM_QUALITY]:11
 }})
 writeFileSync(out+'/'+name+'.br',bytes)
}
