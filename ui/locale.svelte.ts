let strings=$state.raw<Record<string,string>>({})
export function install(dict:Record<string,string>){strings=dict}
export function t(key:string,...args:unknown[]){
 const value=strings[key]??key
 return args.length?value.replace(/\{(\d+)\}/g,(_,n)=>String(args[n])):value
}
