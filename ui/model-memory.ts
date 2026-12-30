const quantPattern=/(?:^|[._\-:\s])(IQ[1-4]_(?:XXS|XS|S|M|NL)|Q[2-8]_(?:K_(?:S|M|L)|[01K])|Q[2-8]|FP16|BF16|FP8|F16|F32|INT[48])(?=$|[._\-:\s])/i
export function detectQuant(name:string,gguf?:{quant:string}|null){
 return gguf?.quant||quantPattern.exec(name)?.[1].toUpperCase()||''
}

export function variants<T extends {name:string,kind:string,cloudOnly?:boolean,partial?:boolean,gguf?:{quant:string,arch:string,paramsLabel:string}|null}>(rows:T[]){
 const groups=new Map<string,T[]>()
 for(const r of rows){
  if(r.kind!=='model'||r.cloudOnly||r.partial||!r.gguf?.quant||!r.gguf.arch)continue
  const stem=r.name.replace(/\.gguf$/i,'').replace(quantPattern,'').trim().toLowerCase()
  if(!stem)continue
  const key=JSON.stringify([stem,r.gguf.arch,r.gguf.paramsLabel])
  const group=groups.get(key)
  if(group)group.push(r)
  else groups.set(key,[r])
 }
 return [...groups.values()].filter(g=>new Set(g.map(r=>r.gguf!.quant)).size>1)
}

// Approximate bytes per 32 values including the FP16 scale.
export function memoryEstimate(weights:number,per1k:number,contextK:number,cache:string){
 const base=per1k>0?per1k:Math.max(32*1024*1024,Math.round(weights/64))
 const kv=Math.round(base*contextK*(cache==='q4'?18:cache==='q8'?34:64)/64)
 return {kv,est:Math.round(weights*1.06)+kv+256*1024*1024}
}
