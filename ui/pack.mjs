// Package the two large UI assets for the desktop executable. The offline demo stays standalone.
import {brotliCompressSync, constants} from 'node:zlib'
import {mkdirSync, readFileSync, writeFileSync} from 'node:fs'
import {join} from 'node:path'

const output = process.argv[2]
mkdirSync(output, {recursive:true})
for (const name of ['main.js', 'index.css']) {
 const input = readFileSync(new URL('./bundle/' + name, import.meta.url))
 if (!input.length || input.length > 2 * 1024 * 1024) throw Error('Unexpected UI asset size for ' + name)
 const compressed = brotliCompressSync(input, {params:{
  [constants.BROTLI_PARAM_MODE]:constants.BROTLI_MODE_TEXT,
  [constants.BROTLI_PARAM_QUALITY]:11
 }})
 // The little-endian prefix lets the WebView2 handler allocate exactly one output buffer.
 const length = Buffer.alloc(4)
 length.writeUInt32LE(input.length)
 writeFileSync(join(output, name + '.pack'), Buffer.concat([length, compressed]))
}
