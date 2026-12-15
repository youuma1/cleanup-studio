export function diskProgress<T extends {files:number,top?:unknown[]}>(previous:T,next:T):T{
 return {...next,files:Math.max(previous.files,next.files),top:next.top?.length?next.top:previous.top}
}

export function quantity(n:number,key:string,lang:string,t:(key:string)=>string){
 const form=new Intl.PluralRules(lang).select(n)
 return n+' '+t(key+'.count.'+form)
}
